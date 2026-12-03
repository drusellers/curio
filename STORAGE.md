# How data is stored

Curio builds storage from small layers. A typed value is not a file, a slot ID is not an offset, and changing an in-memory page does not persist it automatically.

![Typed values become a versioned record inside a slot, a page, and primary.dat.](/assets/storage-flow.svg)

[Open the SVG at full size](/assets/storage-flow.svg).

## Follow one row

For the ordered values `[null, int64:42, text:hi]`:

1. **Values:** `CurioRecord` holds three immutable `CurioValue` variants. This standalone record has no schema; table APIs additionally validate its values against declared columns.
2. **Record bytes:** `CurioRecordCodec.Encode` produces **22 bytes**: a 7-byte record header, a 1-byte null, a 9-byte integer field, and a 5-byte text field.
3. **Slot:** inserting these bytes into a new page returns slot `0`. Its 4-byte directory entry stores absolute page offset **4074** and length **22**.
4. **Page:** the 4096-byte page now has free space `[24, 4074)`, or **4050 bytes**. Its page header and slot metadata are separate from the typed record header.
5. **File:** `connection.Write(page)` writes the page to `primary.dat` at `page number × 4096`. `connection.Flush()` flushes it; this is not yet a power-loss durability guarantee.

The record encoding, in groups, is:

```text
43 52 52 30 | 01 | 00 03 | 00 | 01 00 00 00 00 00 00 00 2a | 02 00 02 68 69
   CRR0    | v1 | 3 fields|null|       int64:42              | text:hi
```

All lengths and integers are big-endian. The typed record is version **1**; the surrounding page is version **2**. These versions describe different layers.

## Try it

Use a fresh directory so the first page and slot are both zero:

```sh
mise cli ./data/storage-tour page append
mise cli ./data/storage-tour record insert 0 null int64:42 text:hi
mise cli ./data/storage-tour slot read 0 0
mise cli ./data/storage-tour page inspect 0
mise cli ./data/storage-tour page dump 0
```

`record read` decodes typed values; `slot read` shows their raw bytes; `page dump` includes the headers, directory, free space, and record bytes. The CLI automatically writes and flushes mutations.

## The important boundaries

- Raw records can share a page with typed records. The page treats both as opaque bytes.
- Raw records are addressed by page number and slot ID in `primary.dat`. Table rows use `CurioRecordId(TableId, Page, Slot)` in their separate heaps; see [Tables and the system catalog](TABLES.md).
- Slot IDs stay stable across updates and deletion of other slots. Byte offsets may change during compaction.
- Deleted directory entries remain as tombstones and are not reused.
- Table APIs use the same record/page format in separate numeric-ID heap files, validate schemas, and automatically write/flush. A shared [buffer pool](BUFFER.md) caches pages; optional [indexes](INDEXES.md) locate rows without a full table scan. There is no write-ahead log or transaction support.

Continue with [Filesystem layout](FILESYSTEM.md), [Page anatomy](PAGES.md), [Supported types](TYPES.md), or the [exact binary format](FORMAT.md).
