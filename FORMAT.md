# Curio page format

Database page files are `primary.dat`, lazy catalogs (`catalog.dat`, `indexes.dat`), numeric-ID table heaps (`table-<8 hex digits>.dat`), and B+ trees (`index-<8 hex digits>.dat`). Each has its own page numbering. Pages are 4096 bytes; page `n` starts at byte `n * 4096` in that file. There is no separate file header. All multi-byte page metadata numbers are unsigned and big-endian. Typed record integers are signed, as documented below. Ranges below are half-open.

For a visual introduction, see [How data is stored](STORAGE.md), [Filesystem layout](FILESYSTEM.md), and [Page anatomy](PAGES.md). Those guides illustrate the same byte layout; this page remains the exact reference.

## Page header

| Bytes | Field | Value |
| --- | --- | --- |
| `0..4` | Magic | ASCII `CUR0` |
| `4..6` | Format version | `2` (`MutableSlots`) |
| `6` | Page kind | `0` (existing enum name `Empty`) |
| `7` | Reserved | `0` |
| `8..12` | Page number | Zero-based uint32 matching the requested page |

The existing page-kind marker is retained for this incremental format; it does not mean the page contains no records. No additional page kinds are supported yet.

## Slotted-page metadata

| Bytes | Field | New page |
| --- | --- | --- |
| `12..14` | Slot count, uint16 | `0` |
| `14..16` | Free-space start, uint16 absolute offset | `20` |
| `16..18` | Free-space end, uint16 absolute offset | `4096` |
| `18..20` | Reserved, uint16 | `0` |

The directory starts at byte `20`, growing forward. Slot `s` occupies `[20 + 4*s, 24 + 4*s)`:

| Entry bytes | Field |
| --- | --- |
| `0..2` | Record start, uint16 absolute page offset |
| `2..4` | Record length, uint16 |

The entry `(record start=0, record length=0)` is a deleted-slot tombstone. `CurioSlotEntry.IsDeleted` identifies it. Offset zero with a non-zero length is invalid. A live empty record has length zero and a valid packed offset at or above free-space start, so it is never mistaken for a tombstone.

Live record bytes grow backward from byte `4096`, packed in slot order without gaps, skipping tombstones. The free region is `[free-space start, free-space end)`, and free-space start must equal `20 + 4 * slot count`. Slot count includes tombstones. Every live record is outside that free region and the directory; live records never overlap. The last live record starts at free-space end. A page with no live records has free-space end `4096`.

Updates and deletes repack live records immediately, leaving one contiguous free region and zeroing reclaimed bytes in the new buffer. Free space excludes all directory entries, including tombstones. There is no separate fragmented/reclaimable space or explicit compaction operation.

## Insert/read contract

- `WriteSlot(byte[])` copies the bytes and returns an immutable slot entry with a stable, zero-based `Index`.
- Each insertion needs record length plus 4 bytes. The largest record on an empty page is 4072 bytes.
- Empty records are valid, consume 4 directory bytes, and may start at offset 4096. A page holds at most 1019 empty records.
- Capacity, null-input, and cancellation failures leave the entire page unchanged. This is an in-memory operation guarantee, not crash atomicity.
- `ReadSlot(ushort)` rejects identifiers greater than or equal to slot count and deleted slots. Returned memory is a read-only view backed by the page's current buffer; retaining the view keeps that buffer alive. Inserts do not move or overwrite previous records. Updates/deletes replace the buffer, so previously returned views retain their old record bytes rather than tracking changes. Call `ReadSlot` again to observe the current record, or `ToArray()` for an independent copy.
- A page copies its constructor buffer. `SlotMeta` is an immutable snapshot reconstructed from bytes, not a separately mutable directory.
- Page construction and disk reads validate metadata and all record ranges before returning a page. Corruption is rejected with `CurioException`, not repaired or normalized into an empty page.
- Slot operations do no I/O. Persist changes with `connection.Write(page)` followed by `connection.Flush()`, or the async equivalents. Async slot wrappers complete synchronously and check cancellation before acting.
- Raw payload mutation helpers have been removed. `Payload()` still provides a read-only view of bytes `12..4096`, including slot metadata.

## Update/delete contract

- `UpdateSlot(ushort, byte[])` replaces a live record without changing its slot ID. Empty, same-size, shrinking, and growing replacements are supported. Replacement bytes are copied; growth may use current free space plus the old record's length, without allocating another slot entry.
- `DeleteSlot(ushort)` replaces a live entry with a tombstone and reclaims its record bytes. It does not reclaim its 4-byte directory entry. Slots are never renumbered or reused; the next insertion receives the next slot count even if all previous slots are deleted.
- Read, update, and delete of a missing or deleted slot throw `CurioException`. Repeated deletion is an error, not a no-op. Null replacement data throws `ArgumentNullException`; insufficient capacity throws `CurioException`.
- Each update/delete builds and validates a complete candidate page before swapping the backing buffer. All rejected operations leave every original page byte unchanged. The 12-byte page header is preserved exactly.
- `UpdateSlotAsync` and `DeleteSlotAsync` check cancellation before acting and complete synchronously; mutations do no disk I/O. Persist with `Write` and `Flush` as for insertions.
- Slot entries and metadata are snapshots, not live handles. Offsets may change after mutation; use the stable slot ID to access current data.
- Old read-only record, payload, and full-page views keep their old backing buffer after an update/delete. Full-page/payload views are not general snapshots across inserts, which still modify the current buffer in place. Retained views can keep deleted bytes alive, so deletion is not secure erasure.

## Catalog and table payloads

The system catalog uses this same page version 2 and the typed record version 1 below. `catalog.dat` page 0 slot 0 contains `[text:curio.catalog, int64:1]` as the catalog bootstrap identity/version. Each following slot contains a table definition:

```text
[int64:table_id, text:table_name, int64:column_count,
 text:column_name, int64:type_code, int64:nullable, ...]
```

The column triple repeats in declaration order. IDs are positive uint32 values stored as int64. Type codes are `1` int64, `2` text, `3` datetime, `4` datetimez, and `5` duration; nullable is exactly `0` or `1`. Names/counts and uniqueness are validated; the whole definition must fit one 4072-byte slot record. No catalog page/slot tombstones are supported. Additional pages hold further definitions with the same layout. Before DROP retirement, the root identity is upgraded/flushed from catalog version 1 to 2. Version 2 uses a negative first int64 field for a retired definition: its absolute value is the consumed uint32 ID, with the complete schema unchanged. Zero/out-of-range IDs and duplicate absolute IDs remain invalid; version 1 rejects negatives. Live names alone must be unique. Allocation uses the maximum absolute ID over all live/retired records, never reusing retired IDs, even in an empty live catalog. Negation preserves record length and slot identity. Older binaries reject the version-2 root. See [DROP TABLE](SQL-DROP-TABLE.md) for ordering, handle/cache invalidation, and partial-failure boundaries. Page version 2 and record version 1 are unchanged.

Each table's heap file contains only typed row records in ordinary slots, with no table-specific page header or reserved root slot. Page 0 slot 0 is available for the first row. File identity comes from the numeric filename and catalog ID; the file does not independently detect a heap swapped with another same-schema table's file. Row IDs combine table ID, page, and slot. See [Tables and the system catalog](TABLES.md) for schema rules, file ownership, scan/update behavior, bootstrap, and crash limitations.

## Candidate page version 3 (not enabled)

An internal candidate envelope codec is tested in isolation: fixed 4096-byte pages, an 80-byte identity/LSN/checksum header and 4016-byte payload capacity. It does not change CurioPageHeader, live page version 2, slotted codecs, file readers or transaction behavior. Live readers reject it on page access; no implicit conversion exists. The extra 68 header bytes make some valid existing pages impossible to migrate while preserving IDs/records. See [the exact candidate format, refusal and no-steal contract](WAL-PAGES.md). Do not use candidate bytes as a supported database file.

## Candidate registry/adoption metadata (not activated)

Isolated internal codecs implement CURREG01 namespace/incarnation snapshots, CURTXN03 adopting metadata decisions and 160-byte CURCKP02 feature checkpoints, with bounded parsing, checksums, immutable snapshots and pure transition/digest eligibility checks. No current connection creates or consumes them for live adoption. Current recovery refuses their incompatible authority frames before catalog access; an ignored registry filename alone is not a downgrade gate. See [exact metadata layouts and compatibility evidence](WAL-REGISTRY.md).

## Incremental trees and transaction journal versions

Incremental B+ tree maintenance publishes descriptor version 2, retaining existing node/entry layouts but allowing append-generated child/leaf pointers in arbitrary physical page order. Readers use pointer bounds, unique children, level checks and visited-node cycle rejection; version-1 spatial-order constraints still apply to legacy bulk-built descriptors. See [index layout/maintenance](INDEXES.md). Heap/page version 2 and record version 1 do not change.

Legacy explicit transaction journals use CURTXN01, bounded big-endian names/counts/image lengths, SHA-256 payload digest and COMMIT01 footer. A separate 97-byte CURINT01 ownership claim/intent (49-byte ASCII workspace, SHA-256, OWNED001 footer) is forced and published before workspace creation; it authorizes aborting known torn preparations without guessing. New writers use CURTXN02 page-delta records (changed bytes or retained digests) with global record/commit LSNs and a 137-byte CURCKP01 checkpoint. Legacy CURTXN01 recovery remains supported before checkpoint adoption; legacy redo mixed with newer checkpoint state fails closed. No page-header encoding changes: persisted per-page LSNs are still future work. See [exact WAL/checkpoint formats](WAL.md). Exact control-state/cleanup ordering and remaining platform directory-force requirements are in [DURABILITY.md](DURABILITY.md). The exact format, forced-write/rename decision order and remaining directory-fsync/power-loss limits are in [TRANSACTIONS.md](TRANSACTIONS.md).

## Typed record encoding (record version 1)

Typed records are optional opaque slot payloads, not a new page kind. Supported values and their public API/CLI are documented in `TYPES.md`. No page-format bump is required; pages remain version 2 and can contain both raw and typed slots.

| Record-relative bytes | Field | Encoding/value |
| --- | --- | --- |
| `0..4` | Record magic | ASCII `CRR0` |
| `4` | Record version | unsigned byte `1` |
| `5..7` | Field count | unsigned 16-bit big-endian |
| `7..` | Fields | Consecutive tagged values, in row order |

Each field starts with a one-byte tag:

| Tag | Value bytes after tag |
| --- | --- |
| `0x00` | None: explicit null |
| `0x01` | 8-byte signed two's-complement big-endian integer |
| `0x02` | 2-byte unsigned big-endian UTF-8 byte count, then exactly that many UTF-8 bytes |
| `0x03` | 8-byte signed big-endian wall-clock ticks, .NET year-1 epoch, Kind.Unspecified |
| `0x04` | 8-byte signed big-endian UTC ticks, then 2-byte signed big-endian offset minutes (-840..840) |
| `0x05` | 8-byte signed big-endian elapsed ticks, full int64 range |

Temporal ticks have 100-nanosecond precision. Datetime and both local/UTC datetimez representations must be within years 1..9999; invalid tick/offset combinations are rejected. Duration is elapsed time, not a calendar interval. See [Supported types](TYPES.md) for the API and parsing contracts.

No padding, terminator, implicit type conversion, or trailing bytes are allowed. UTF-8 is strict; invalid encodings and unpaired UTF-16 surrogates on encode are rejected. No Unicode normalization occurs.

The complete record, including its 7-byte header, is limited to 4072 bytes. The field-count and text-length widths do not override this total budget. The decoder checks size, magic/version, count against available tag bytes, each tag/length/value, and exact input consumption. It rejects unknown tags/versions, truncated data, invalid UTF-8, and trailing bytes with `CurioException`; it does not modify input or return partial records.

Examples (hex):

- Empty row: `43525230 01 0000`.
- One null: `43525230 01 0001 00`.
- One integer `42`: `43525230 01 0001 01 000000000000002a`.
- One empty text: `43525230 01 0001 02 0000`.
- One text `é`: `43525230 01 0001 02 0002 c3a9`.

Codec operations allocate independent output values/bytes. Slot ownership, view lifetime, mutation, and explicit write/flush rules remain unchanged. Raw zero-byte slots are valid at the page layer but not valid typed records. A raw slot that happens to contain a fully valid typed encoding can be explicitly decoded; slots carry no separate type marker.

## Index file payloads and publication

`indexes.dat` starts with `[text:curio.indexes, int64:1]`; later records are `[index_id, text:name, table_id, column_ordinal]`, with numeric fields encoded as int64. Tree files use a descriptor on page 0 and ordinary slotted node pages. The exact descriptor, node header, leaf/branch layouts, pointer rules, key cap, and comparison rules are documented in [Persistent indexes](INDEXES.md).

Builds use temporary `index-build-<guid>.tmp` files, then publish complete replacements after invalidating clean old cache frames. `table-<id>.index-dirty` flags incomplete index maintenance; it is a plain text presence marker, not a WAL or transactional commit record. There is no power-loss ordering guarantee.

The [buffer pool](BUFFER.md) adds no on-disk fields or files. Resident page copies are keyed by canonical file path plus page number.

## Compatibility and limits

Version `2` makes tombstones and mutation semantics explicit. Page size, header length, byte order, and field positions are unchanged; the version number is not. Only version `2` is accepted by the reader. Version `1` pages, including valid earlier insert-only pages, are rejected on read without rewriting them. Older zero/raw-payload pages and incomplete metadata are also rejected. There is no automatic migration or fallback; opening a page file validates length, while reading a page validates its version and layout.

Temporal tags/column codes 3..5 are additive within record/catalog version 1; older encodings are unchanged, and older binaries reject unknown new tags/codes. char/varchar declarations remain deferred. Slot reuse, spanning records and automatic/general recovery for ordinary low-level writes are not implemented; explicit bounded transactions have their separately documented redo/checkpoint protocol. Connection operations must be serialized. In-memory buffer replacement is not a crash-atomic disk write; flushing does not yet promise survival after power loss.
