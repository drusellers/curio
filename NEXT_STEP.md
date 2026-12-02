# Next step: variable-length records in a slotted page

## Lesson 3

Implementation and test bodies now belong to the coding harness. Directory connections are implemented via `CurioConnection.Open("Data Source=<directory>")` with `primary.dat` as the initial page file. Use this entry point for database-level round trips; direct `CurioFile` tests remain appropriate for the low-level file contract. The directory change does not complete the remaining slotted-page work below.

Use the payload area of a Curio page to store variable-length records through a slotted-page layout. This lesson introduces the relationship between a logical slot, a record's bytes, free space, and the physical offsets inside one page.

Do not add tables, schemas, indexes, SQL, a buffer pool, record updates, deletes, compaction, or records spanning multiple pages yet.

### Learning goal

By the end of this lesson, you should be able to explain:

- why a record's logical slot number is different from its byte offset;
- why a slotted page keeps a directory separate from record bytes;
- how variable-length records can be inserted without moving existing records;
- how the page knows whether a new record fits;
- how a failed insertion leaves the page unchanged.

## Page layout decision

Keep the existing 4096-byte page and 12-byte `CurioPageHeader` from Lesson 2. The slotted-page metadata begins at byte offset `12`:

| Byte range | Field | Encoding/value |
| --- | --- | --- |
| `12..14` | Slot count | unsigned 16-bit integer, big-endian |
| `14..16` | Free-space start | unsigned 16-bit absolute page offset, big-endian |
| `16..18` | Free-space end | unsigned 16-bit absolute page offset, big-endian |
| `18..20` | Reserved | unsigned 16-bit zero, big-endian |

For a new page:

- slot count is `0`;
- free-space start is `20`;
- free-space end is `4096`;
- the reserved field is zero.

The slot directory grows forward from offset `20`. Each slot entry is 4 bytes:

| Slot entry bytes | Field | Encoding |
| --- | --- | --- |
| `0..2` | Record start offset | unsigned 16-bit big-endian absolute page offset |
| `2..4` | Record length | unsigned 16-bit big-endian byte count |

Record bytes grow backward from the end of the page. The free region is the half-open range `[free-space start, free-space end)`. A record insertion needs both its record bytes and one new 4-byte slot entry to fit in that region.

For example, inserting a record of length `L` into an empty page should:

1. place the record at `4096 - L` through `4096`;
2. write slot `0` at offsets `20..24`;
3. store the record start and length in that slot;
4. advance free-space start to `24`;
5. move free-space end to `4096 - L`;
6. increase slot count to `1`.

The exact order of physical writes is an implementation detail, but a successful operation must leave all metadata consistent. A failed operation must not partially change the page.

## Small public contract

Choose the smallest page-level API that can:

1. initialize an empty slotted page;
2. insert a byte sequence and return a zero-based slot identifier;
3. read a record by slot identifier;
4. report or otherwise expose enough metadata to test slot count and free space;
5. reject invalid slots and records that do not fit.

A record read may return a read-only view or an independent copy, but make the lifetime and mutation behavior explicit. An inserted record must not expose caller-owned mutable storage as the page's storage.

Use the existing page header and page-sized storage. Keep all slot offsets and lengths inside the 4096-byte page. Use the established big-endian encoding for the new numeric metadata.

## Required invariants

- Slot identifiers start at zero and increase by one for each successful insertion.
- A slot identifier is valid only when it is less than the slot count.
- Every slot's record range lies within the page and does not overlap the slot directory or another record.
- The free-space range is valid: `free-space start <= free-space end`.
- The slot directory grows forward; record bytes grow backward.
- A successful insert changes the slot count, the slot directory, the free-space metadata, and the record area consistently.
- An unsuccessful insert leaves every page byte unchanged.
- Reading a record returns exactly the bytes inserted for that slot.
- The page's Lesson 2 header remains valid after record insertion.

## Tests and evidence

Implement the stubs in `src/ACM.Curio.Tests/Lesson3Tests.cs`. Add focused tests for:

- a new page starts with zero slots and the documented free-space boundaries;
- the first inserted record receives slot `0`;
- inserted bytes can be read back unchanged;
- records of different lengths can coexist and remain independently readable;
- slot entries contain the expected big-endian offsets and lengths;
- record ranges and the slot directory do not overlap;
- invalid slot identifiers are rejected;
- a record that does not fit is rejected;
- a failed insertion leaves the complete page unchanged;
- the page header remains valid after inserting records;
- a page with records survives write, flush, close, reopen, and read.

Prefer recognizable byte patterns and compare complete record contents. Inspect raw metadata at the format boundary, not only convenient in-memory properties.

## Out of scope

Do not implement these yet:

- updating an existing record;
- deleting a record or reusing deleted slots;
- compacting records;
- tombstones or forwarding pointers;
- records larger than one page;
- table or record identifiers that span pages;
- transactions or a buffer pool.

## Completion checklist

This lesson is complete when:

- the slotted-page layout is documented and implemented without ambiguity;
- variable-length records can be inserted and read by slot identifier;
- raw slot metadata and free-space boundaries are tested;
- failed inserts are atomic from the page's point of view;
- records survive a file round trip;
- `HISTORY.md` records the decisions and evidence.

The following lesson will introduce record update and deletion behavior after the basic slotted-page invariants are stable.
