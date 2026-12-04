# Persisted-page LSN and no-steal WAL contract

Roadmap status: advanced durability work is **paused and preserved** in [DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md). [FEATURES.md](FEATURES.md) is the active SQL/user-facing track. The contracts and implementation boundaries below remain unchanged.

## Status and scope

This is the next-format/in-place integration contract, with an **internal executable candidate envelope codec** (`CurioWalPageCodec`) and format/refusal tests. It is not an enabled database format, migration command, WAL authority provider or buffer-pool writeback implementation. Current connections, SQL, diagnostics, cache and transaction workspaces continue to read/write **page version 2**. Current transaction authority remains [CURTXN02/CURCKP01](WAL.md).

Do not claim persisted live page LSNs or in-place WAL merely because the candidate codec round-trips bytes. No existing file is upgraded implicitly, and no production reader/writer calls this codec.

## Candidate v3 envelope

Physical pages remain exactly 4096 bytes. All integers are big-endian; GUID bytes use canonical network order, not the default mixed-endian Guid.ToByteArray layout.

| Bytes, inclusive | Field | Rule |
| --- | --- | --- |
| 0..3 | Magic | CUR0 |
| 4..5 | Version | uint16 = 3 |
| 6 | Kind | 0 in this candidate; other kinds rejected |
| 7 | Flags | 0 |
| 8..11 | Page number | uint32, checked against the requested page |
| 12..27 | File-incarnation identity | nonempty 128-bit GUID, checked against trusted namespace metadata |
| 28..35 | Page LSN | nonnegative int64; zero is private/unpublished only |
| 36..39 | Logical payload length | int32 in 0..4016 |
| 40..47 | Reserved | all zero |
| 48..79 | Checksum | SHA-256 of bytes 0..47 concatenated with bytes 80..4095 |
| 80..4095 | Payload and padding | exact logical bytes followed by zero padding |

Checksums bind identity, page number, LSN, lengths, flags and the entire payload/padding. Excluding the checksum field avoids self-reference. Identity/framing/range/padding checks are independent of checksum validity: recomputing a checksum does not legalize an unsupported format, wrong page, negative LSN or hidden nonzero padding. Decoding returns a detached snapshot. Checksums detect accidental corruption, not hostile local re-signing.

The codec accepts LSN zero to represent private construction. **Successful decoding never grants live write permission.** A visible managed page must have a positive LSN bound to an eligible committed record, not a caller-invented integer or a checksum alone.

## Migration refusal is a requirement, not a missing memcpy

The envelope grows from 12 to 80 bytes, consuming **68 bytes** of existing capacity. A future slotted v3 payload would put its 8-byte metadata at offset 80 and its directory at offset 88; entries continue to contain absolute physical offsets and stable slot numbers. This slotted codec is not implemented yet.

A single maximum raw v2 record is **4072 bytes**, whereas the analogous v3 single-slot maximum would be **4004 bytes**. A v2 page can contain **1019** empty-slot directory entries; the v3 layout permits at most **1002**, even with no record payloads. Tombstones still consume directory space. Growing the header can therefore break a page with small/no records as well as a page with a large record.

A lossless per-page conversion requires at least 68 bytes of existing free space, valid compacted metadata, and a checked relocation of metadata/directory without changing table/page/slot IDs or retained record bytes. Migration must preflight **every** managed heap/catalog/index page, schema/record limits and index node capacity before making a decision. An overfull page must be refused with file/page/required-capacity evidence. Do not move rows, renumber slots, silently drop tombstones, shorten values, increase page size or change key limits to make migration pass. Logical export/re-ID would be a separate explicit operation, not this migration.

A current live reader rejects v3 on page access. The candidate reader rejects v2; neither retries with another layout after a decode failure. File Open alone is not proof that every page was inspected. Candidate tests confirm refusal preserves file bytes.

## File identity, feature gate and metadata bootstrap

Before adopting v3, implement a checksummed, bounded namespace/incarnation registry tied to database identity and checkpoint authority. [WAL-REGISTRY.md](WAL-REGISTRY.md) now defines tested CURREG01/CURTXN03/CURCKP02 metadata codecs and transition eligibility. They are not called by live recovery, persist no registry, and do not activate adoption; their future physical persistence/ownership remains to be implemented.

- File identity is not derived from a path, table ID or index ID. Tables/indexes can share numeric IDs, names can be reused, and rebuild/replacement creates a new physical incarnation. Preserve an incarnation through ordinary page updates; allocate a new nonempty identity for create/replacement. Never infer ownership from a random GUID on disk.
- The namespace decision must bind canonical name, role, expected prior incarnation, resulting incarnation/length and authorized create/delete/replace operation. The cache key and operational handles must distinguish incarnations even when paths match.
- Bootstrap/control records need independent bounded checksums and checkpoint binding; do not create an infinite dependency in which the registry must read its own not-yet-known page identity. Private copies may retain source identities; they are not authorized live files merely because identities match.
- A future adopting journal needs a new incompatible authority version, and the permanent checkpoint needs a new incompatible version binding namespace/format metadata. Force the adopting decision before the first live v3/registry mutation. Force permanent incompatible checkpoint authority before removing that decision. This closes the downgrade gap: existing readers reject the unknown journal/checkpoint **before catalog access**, even if some pages are still v2. A new ignored filename alone is not a safe feature gate.
- Pre-decision abort leaves v2 data and existing LSN/checkpoint authority unchanged. Post-decision recovery completes migration; no downgrade or metadata deletion is allowed. Resume only under validated decision/namespace authority; never guess from a mixture of file versions.

No new registry/control name or feature marker is created by the present candidate page or metadata codecs.

## No-steal buffer/writeback invariant

Choose **no-steal** before attempting in-place integration: uncommitted pages may exist in private snapshots/spill storage, but never in live page files. WAL force of an uncommitted record is **not** permission to evict it. Do not add undo implicitly.

An eligible live writeback must bind all of:

1. trusted database/file incarnation and page number;
2. the exact immutable 4096-byte after-image, including its page LSN/checksum;
3. the corresponding committed record and transaction authority;
4. the current frame/snapshot version, distinct from LSN;
5. successful WAL file **and namespace** synchronization through that record under the selected platform profile.

A scalar durable-LSN high-water, a public boolean, an allocated LSN or an unrelated forced record cannot mint this authority. The future log owner must issue an opaque, snapshot-bound authorization only after commit/force success. Raw page mutators must not be able to forge it. Reuse after file replacement, frame replacement or differing bytes/LSN is rejected.

Eviction, Flush, FlushFile and Dispose must all use the same gate. Keep the existing read-ahead/candidate-load behavior: failed admission/writeback does not evict the victim. A failed/cancelled WAL force writes **zero live page bytes**. Failed page write/force leaves the dirty snapshot and authoritative redo retryable and fences the live connection after commit. Clear dirty state only after successful page forcing **for that captured frame version**; a newer version cannot be cleared by an older completion. No concurrent operations on a connection are enabled by this contract.

With bounded no-steal memory, eviction pressure must either reject before mutating or spill to identified **private** storage. Keeping today's workspace isolation is the initial safe choice. Do not switch to live dirty pages until private-spill/abort/isolation ownership has an implemented, tested equivalent.

### Current bypasses that must be closed before activation

`CurioBufferPool.WriteBack` currently calls source WriteAsync/FlushAsync with no WAL proof, and the source flush is not the native transaction synchronization barrier. `CurioBufferedFile.Append`/`CurioFile.Append` materialize pages outside dirty-cache publication. Catalog bootstrap, heap growth, index build/replacement and DROP also perform namespace/length operations. Current commit publication writes directly through its journal protocol. A hook on MarkDirty or WriteBack alone would miss these paths and would not implement in-place WAL.

A v3-managed file must reject ordinary unlogged DML/DDL/raw writes unless a separately approved autocommit protocol is implemented. Do not silently turn current non-transactional routes into implicit transactions. Raw primary storage is outside the existing table-transaction contract; its role/compatibility must stay explicit.

## Replay and checkpoint rules

First validate decision/checkpoint/namespace eligibility globally, then decide per page. Never use untrusted LSN bytes from a checksum-invalid page.

| Destination | Required behavior under eligible full after-image authority |
| --- | --- |
| Missing/new page | Create only under explicit namespace/length authority |
| Corrupt/torn page | Repair only the exact authorized logged page using its complete after-image; no guessing retained bytes |
| Valid, wrong file incarnation/page identity | Fail closed unless explicit namespace replacement authorizes retiring that incarnation |
| Valid, lower page LSN | Install the authorized newer image |
| Valid, equal page LSN | Require exact image agreement; equal number with different bytes is a conflict |
| Valid, higher page LSN | Skip only if validated committed/checkpoint history proves that exact later version is eligible; a higher integer alone is insufficient |

Retained-page digest records do not mutate page LSNs. Page LSN means last physical after-image, not the latest checkpoint/scan/retained-record sequence. A checkpoint does not stamp its end LSN on every page.

Force all required live page contents and namespace/incarnation metadata before forcing a checkpoint that proves their publication. Retain redo until that authority and the final removal barriers succeed. Segment removal may occur only when no recovery, page, namespace, private-spill or compatible-reader obligation still requires its records. The current one-decision whole-journal removal rule must not be generalized into an unproven multi-segment truncation algorithm.

Read-only diagnostics may validate bounded headers/checksums/identity/LSN relationships; they never force WAL, promote a checkpoint, allocate identities, migrate pages or clear corruption.

## Acceptance before enabling v3/in-place behavior

Required future integration evidence includes failed/retried namespace adoption, overfull/tombstone-heavy migration refusal with unchanged IDs/bytes, actual legacy-reader downgrade refusal, fake/stale proof rejection, no-steal pressure, cancelled/failed WAL force before page I/O, captured-version writeback failure/retry, page corruption and conflicting LSNs, and real process exits throughout commit/page/namespace/checkpoint/log removal. Preserve existing v1/v2 journal recovery and v2 database behavior. Rerun Debug/Release and supported native-platform checks.

This contract and its codec tests do not supply hardware/controller power-cut evidence, Windows namespace synchronization, production concurrency, undo/savepoints/MVCC or media-corruption repair. See [Durability](DURABILITY.md) for actual supported profiles and limits.
