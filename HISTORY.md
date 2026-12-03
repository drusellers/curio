# History

This file records what was learned and demonstrated, not just what files changed.

## 2026-08-21 — Project established

### Goal

Begin a guided exercise to build a small relational database in .NET from low-level storage primitives upward.

### Baseline

- The solution contains a .NET 10 class library at `src/ACM.Curio`.
- The solution contains an NUnit test project at `src/ACM.Curio.Tests`.
- The library and tests are scaffolded; no database behavior exists yet.
- The solution file is `Curio.slnx`.

### Working decisions

- The learner writes all C# implementation and test code.
- The assistant maintains the lesson plan, explains concepts, reviews work, and keeps this history.
- The curriculum proceeds from physical storage toward relational features rather than starting with SQL.
- The implementation should expose file, byte, page, record, and recovery behavior instead of hiding it behind an ORM or database package.
- Every lesson needs an observable proof, normally focused tests, before it is considered complete.

### Evidence

The repository was inspected and only the solution scaffolding and placeholder source/test files were present. No database lesson has been completed yet.

### Current lesson

Define the physical storage contract and build the first fixed-page file abstraction. The detailed exercise is in `NEXT_STEP.md`.

### Test outline added

`src/ACM.Curio.Tests/LessonOneTests.cs` now contains one intentionally failing NUnit test for each Lesson 1 evidence item. These are contracts and prompts for the learner, not completed behavior. The existing implementation remains untouched.

### Clarifications recorded

- The page size is locked at 4096 bytes for the first on-disk format. This is a deliberate, provisional choice suited to small records and a learning-focused implementation.
- Page numbers are zero-based, page `0` begins at byte `0`, and page `n` begins at byte offset `n × 4096`. The first lesson has no file header before page 0.
- Newly appended pages are explicitly materialized as 4096 zero bytes. This makes the initial empty-page state deterministic and avoids relying on implicit filesystem behavior.
- All later multi-byte metadata will use big-endian encoding. This creates a canonical, portable on-disk representation and makes raw bytes easier to inspect while debugging.
- A read succeeds only after exactly 4096 bytes have been transferred into memory; partial async reads must be continued, while early end-of-file or errors fail the read.
- Negative, missing, and otherwise invalid page requests should be rejected with an exception rather than extending the file silently.
- The first lesson will use asynchronous file operations. Calling an async write starts the operation; a write succeeds only after it is awaited successfully and the full 4096-byte page is accepted. A page is considered flushed only after a separate flush operation is also awaited successfully. Neither boundary promises survival after power loss; stronger durability belongs to the later WAL and recovery phase.
- The initial BCL toolbox is `FileStream`, `Memory<byte>`, `ReadOnlyMemory<byte>`, `Span<byte>`, `CancellationToken`, async disposal, and later `BinaryPrimitives`. `RandomAccess`, `SafeFileHandle`, and `ArrayPool<byte>` are deliberately deferred; high-level whole-file and binary reader/writer helpers are avoided.

## 2026-09-05 — Lesson 1 completed

### Goal

Build the first fixed-page storage boundary: a local database file addressed by zero-based page number.

### Completed work

- `CurioFile` creates or opens a file and reports its page count and length.
- Pages are fixed at 4096 bytes and page `n` begins at byte offset `n × 4096`.
- Pages can be appended, read, overwritten, flushed, and reopened with their contents preserved.
- Invalid page numbers, invalid page sizes, and malformed file lengths are rejected.
- File ownership is explicit through `IDisposable`; repeated disposal is safe and exclusive access is released.
- Synchronous and asynchronous page operations accept cancellation tokens and await asynchronous writes, reads, and flushes.
- Test files use unique names and are removed during teardown.
- The storage tests were renamed to `src/ACM.Curio.Tests/CurioFileTests.cs`, and offset tests were separated into `CurioPageTests.cs`.

### Decisions and trade-offs

- `ReadExactlyAsync` is used instead of a hand-written partial-read loop after understanding that it continues reading until the buffer is full and throws on premature end-of-file.
- `Flush` and `FlushAsync` remain explicit operations; disposal also flushes before closing.
- `OpenAsync` is currently an async-shaped convenience API while `FileStream` opening itself remains synchronous. The page I/O methods use actual asynchronous stream operations.
- The first version does not promise survival after power loss; stronger durability belongs to the later logging and recovery lessons.

### Evidence

`dotnet test --no-restore` passes with 18 tests. The suite covers empty files, append behavior, zero-filled pages, offsets, persistence, exact page sizes, invalid page requests, malformed lengths, disposal, and synchronous/asynchronous page operations.

### Open questions and next step

The next lesson will add a deterministic page header and explicit big-endian metadata encoding without introducing records.

## 2026-09-05 — Lesson 2 completed

### Goal

Add deterministic page metadata and explicit big-endian encoding without introducing records.

### Completed work

- Each 4096-byte page now begins with a 12-byte header.
- The header contains the `CUR0` magic, format version, page kind, reserved byte, and page number.
- Multi-byte fields use explicit big-endian encoding through `BinaryPrimitives`.
- Header parsing validates length, magic, version, page kind, reserved byte, and the requested page number.
- Page memory exposes a read-only view while payload mutation happens through an explicit helper.
- Reads validate headers before returning pages, and payload contents survive synchronous and asynchronous round trips.
- Corrupted headers are rejected without changing file length.

### Decisions and trade-offs

- The header is 12 bytes: four magic bytes, a two-byte version, one kind byte, one reserved byte, and a four-byte page number.
- Lesson 1's all-zero-page expectation was revised to require a valid header followed by a zero-filled payload.
- `ReadExactlyAsync` remains the read primitive; the partial-read behavior was understood but the framework helper is intentionally retained.
- The serializer writes into a caller-provided span, while a byte-array convenience method remains available for tests and simple page creation.

### Evidence

`dotnet test --no-restore` passes with 27 tests. The suite covers the raw header layout, payload round trips, synchronous/asynchronous format consistency, and rejection of corrupted header fields.

### Open questions and next step

The next lesson will use the page payload to store variable-length records with a slotted-page directory. Updates, deletes, compaction, and records spanning multiple pages remain out of scope.

## Harness-led implementation and directory connections

### Goal

Switch from learner-only implementation to harness-led coding, and make the database connection address a directory rather than a standalone file.

### Completed work and decisions

- Updated `AGENT.md`, `README.md`, and `PLAN.md` for harness-owned implementation and tests, with Dru retaining scope and design direction. Earlier learner-only agreements above are historical and superseded.
- Added `CurioConnection` as the database entry point using `Data Source=<directory>` and BCL connection-string parsing, including quoted paths.
- The first database-owned file is `primary.dat`, as requested by Dru. Missing directories and the primary file are created on open; existing data is not truncated or automatically migrated.
- Kept `CurioFile` as the low-level page-file primitive. Existing page bytes, headers, and encoding are unchanged.
- Connections expose page operations and own disposal of the primary file. Existing exclusive file access prevents a second connection; operations on one connection remain serialized by the caller.
- Rejected blank/malformed connection strings, unknown options, existing file paths used as directories, and malformed primary-file lengths.
- Added synchronous and async connection entry points. Async open checks cancellation before filesystem side effects; actual directory creation and file opening remain synchronous. Async page I/O delegates to the existing storage implementation.
- No manifest, WAL, or separate catalog file was introduced.

### Evidence

- Before changes: `dotnet test --no-restore` reported 30 passing tests and 8 failing Lesson 3 `Assert.Fail` stubs.
- `dotnet test --no-restore --filter FullyQualifiedName~CurioConnectionTests`: all 20 new cases pass.
- Full suite after changes: 50 passing tests and the same 8 unfinished Lesson 3 stubs failing; no additional failures. An existing unread-parameter warning remains in `CurioSlotEntry.cs`.
- New tests cover directory creation, `primary.dat`, relative and quoted paths, full-page sync/async persistence, exclusivity and disposal, malformed inputs/files, preservation of unrelated files, and cancelled open without directory creation.

### Next step

Return to the unfinished slotted-page implementation and replace its remaining stubs with evidence of the invariants in `NEXT_STEP.md`.

## Directory layout abstraction

### Goal and decisions

Introduce `CurioDirectory` before adding more database-owned files.

- Added `CurioDirectory.Open(directoryPath)` to validate and resolve a path and create the directory without opening files.
- Added `OpenPrimaryFile()` as the single owner of the `primary.dat` naming/layout decision. It returns an exclusive `CurioFile` owned and disposed by the caller.
- A directory object holds no file handles and needs no disposal; directory construction alone does not acquire a database lock.
- Refactored `CurioConnection` to parse connection options and delegate directory/file access to `CurioDirectory`, while retaining ownership of the primary file and its existing public API.
- Kept format, create/reopen semantics, and connection strings unchanged. No generic filename access or speculative file types were added.

### Evidence

- Added 11 directory test cases covering lazy file creation, absolute/relative paths, persistence, caller ownership and exclusivity, preserved files, invalid paths, and malformed primary files.
- Targeted directory/connection tests: 31 passing.
- Full `dotnet test --no-restore`: 61 passing and the same 8 unfinished Lesson 3 stub failures. Existing unread-parameter warning in `CurioSlotEntry.cs` remains.

### Next step

Resume slotted-page invariants and tests in `NEXT_STEP.md`.

## Lesson 3 completed — insert/read slotted pages

### Goal

Store variable-length records within a fixed-size page and reconstruct their slot directory from persisted bytes.

### Completed work and decisions

- New pages explicitly encode the 8-byte metadata header after the existing 12-byte page header: zero slots, free-space start 20, free-space end 4096, reserved zero.
- Slot entries grow forward in 4-byte increments; record bytes pack backward. Slot offsets, lengths, and metadata use big-endian encoding.
- Fixed `CurioSlotEntry.CopyTo`, which previously overwrote the offset with the length instead of encoding both fields.
- `WriteSlot` checks capacity including the slot entry before mutating anything, copies caller data, writes the directory entry, and updates the metadata bytes immediately.
- Empty records are valid and consume directory space. The maximum empty-page record is 4072 bytes; at most 1019 empty slots fit.
- `SlotMeta` is an immutable snapshot parsed from page bytes. Removed its independently mutable entry list and `AddSlot` mutation path.
- Page construction validates metadata, directory size, reserved fields, free-space bounds, and every packed record range before returning a page. Zero metadata is not silently interpreted as a new page.
- Pages own a copy of their constructor buffer. Record reads return documented read-only page-backed views that remain stable across inserts.
- Removed raw payload write helpers, which could overwrite metadata. Existing file/header/directory/connection persistence tests now use slot insertion; `Payload()` remains a read-only view including metadata.
- Async slot APIs are synchronous in-memory wrappers with cancellation checks, not simulated async work.
- Removed the unused `CurioSlotData` placeholder and its compiler warning.
- Added `FORMAT.md` as the persistent on-disk contract. The original 12-byte header and version 1 marker remain, but older zero/raw-payload pages and incomplete slot metadata are not compatible and are rejected on read; no migration was added.

### Evidence

`dotnet test --no-restore` passes all 89 tests with no failures, skipped tests, or build warnings. All 8 former Lesson 3 failure stubs have been replaced.

Tests cover raw byte encoding, exact-fit and oversized records, empty records through maximum slot count, atomic rejection on a populated page, invalid slots, null/cancelled operations, independent buffer ownership, stable views/snapshots, seeded variable-length page filling/reloading, malformed and overlapping ranges, disk corruption rejection, and sync/async directory-based close/reopen round trips.

### Next step

`NEXT_STEP.md` now defines Lesson 4: settle update/deletion format and view-lifetime decisions, then implement page-local mutation with stable slot identifiers. No updates, deletes, compaction, tables, or transactions were implemented in this increment.

## Lesson 4 completed — stable-slot updates and deletion

### Goal

Add page-local update/delete while preserving slot identifiers and the existing storage invariants.

### Completed work and decisions

- Added `UpdateSlot` and `DeleteSlot`, with async wrappers that check cancellation before synchronous in-memory work.
- Updates support empty, same-size, shrinking, growing, and exact-capacity replacements. Capacity includes the old record's bytes; no extra directory entry is required.
- A tombstone is exactly `(offset=0, length=0)`, exposed by `CurioSlotEntry.IsDeleted`. Valid empty records retain a valid packed offset and remain distinguishable from deleted records.
- Slot count includes tombstones. Deleted slots are never renumbered or reused, and repeated deletion is rejected just like read/update of a deleted slot.
- Every update/delete builds a new 4096-byte candidate, repacks live records in slot order, clears reclaimed space in that new buffer, validates the candidate, and only then swaps page storage. Rejected operations leave the original page byte-for-byte unchanged.
- Compaction is immediate, not a separate operation. Deletion reclaims payload bytes but keeps its 4-byte directory entry; free space is always contiguous.
- The metadata validator skips tombstones but continues to require exact directory size, valid bounds, reserved zero, gap-free packed live ranges, and a matching free-space end.
- Previously returned record views retain their old backing buffer across update/delete and remain readable, including views of deleted records. Entries and metadata remain immutable snapshots; clients use slot IDs, not stale offsets, for current access. Deletion is not secure erasure.
- Bumped the format marker to version 2 (`MutableSlots`). Header length, other header bytes, slot-entry width, metadata fields, and byte order are unchanged. Version-1 pages are explicitly rejected on read without modification; no automatic migration or reinterpretation was introduced.
- Updated `FORMAT.md`, README, agent baseline, and roadmap. No tables, codecs, buffer pool, or transaction behavior was added.

### Evidence

- `dotnet test --no-restore`: 117 passing tests, zero failures/skips/build warnings.
- `dotnet test --no-restore -c Release`: the same 117 tests pass without warnings.
- Added 28 cases covering update lengths, exact-fit/oversized growth, first/middle/last deletion, empty versus deleted records, immediate space reuse, retained directory capacity, invalid/deleted/null/cancelled failures, stable views/snapshots, header preservation, sync/async mutation and two reopens, malformed tombstones and ranges, and version-1 rejection both in memory and on disk.
- A seeded independent record model checks 250 mixed insert/update/delete operations, reconstructing and validating page bytes after each step.

### Next step

`NEXT_STEP.md` now defines Lesson 5: design and implement deterministic encoding for a deliberately small scalar/row model before introducing tables and the catalog.

## Low-level CLI and mise wrapper

### Goal

Expose existing low-level storage actions through a small executable and `mise cli ...`, before continuing record encoding.

### Completed work and decisions

- Added the .NET 10 console project `src/ACM.Curio.Cli` and included it in `Curio.slnx`. It uses the existing connection/page APIs without changing the format or implementing typed records.
- CLI shape: `mise cli <directory> <command>`. Commands: `init`, `info`, `page append`, `page inspect`, `page dump`, and `slot insert/read/update/delete`.
- Text payloads encode UTF-8; hex payloads preserve arbitrary bytes. Slot output always includes hex plus text if valid UTF-8. Empty payload arguments are supported.
- Inspect exposes page/header fields, free-space bounds, and slot entries including tombstones. Dump exposes every byte in offset-labelled hex lines.
- The CLI safely builds connection strings for paths containing spaces/semicolons. Every invocation opens/creates then closes the directory connection; mutations write and flush before success output.
- Syntax, numeric IDs, and payload encoding are validated before filesystem changes. Errors use stderr without stack traces; exit codes distinguish usage (2) from operation/storage errors (1).
- Added `mise.toml` with an argument-forwarding `cli` task. `mise cli help` reaches application help; `mise cli --help` is mise's own task help. No tool installation or global configuration change was required.
- Documented commands, output, create-on-open behavior, limits, trust setup, and direct dotnet execution in README. Ignored the example `/data/` directory.

### Evidence

- Added 23 CLI test cases, exercising separate invocations, JSON output, hex dumps, Unicode/binary/empty records, mutation persistence, tombstone inspection, malformed arguments, capacity/storage errors, and exclusive access.
- `dotnet test` (including the new project restore): 140 tests pass in Debug with no warnings.
- `dotnet test --no-restore -c Release`: all 140 tests pass with no warnings.
- `mise tasks validate`: the CLI task validates successfully.
- Real subprocess smoke tests through `mise cli` passed init, append, insert/read/update/delete, inspect/dump, binary/empty payloads, spaces/semicolons/quotes/newlines/shell metacharacters, and exit codes 1/2. Smoke testing used temporary database directories and a process-local trust override, not a persistent trust change.

### Next step

Resume deterministic record encoding in `NEXT_STEP.md`. The CLI remains a thin interface to the existing raw-byte page contract.

## Lesson 5 completed — initial typed records

### Goal

Encode a deliberately small scalar/row model into existing slots, document supported types in `TYPES.md`, and expose the codec through the CLI. Dru intends to add further types after this initial increment.

### Completed work and decisions

- Added immutable `CurioRecord` rows and explicit `CurioValue.Null`, `CurioValue.Int64`, and `CurioValue.Text` variants. CLR null arguments/field references are rejected; rows snapshot their value arrays.
- Added `CurioRecordCodec.GetEncodedSize`, `Encode`, and `Decode`. Encoding owns its output bytes; decoded values have no dependency on the source buffer.
- Record format version 1: `CRR0` magic, one-byte version, uint16 big-endian field count, then tagged fields. Tags 0/1/2 mean null, signed eight-byte two's-complement big-endian int64, and uint16-length-prefixed strict UTF-8 text.
- Required exact input consumption and rejected unknown tags/versions, invalid UTF-8/Unicode, impossible/truncated lengths/counts, trailing data, and records exceeding 4072 bytes. Size calculation uses the same limits as encoding.
- Empty rows, null fields, empty text, raw empty slots, and deleted slots are distinct. Text preserves Unicode without normalization; null has no SQL semantics yet.
- Added `record insert/read/update/delete` CLI commands, using explicit `null`, `int64:<decimal>`, and `text:<text>` arguments. Typed input validation runs before opening storage. JSON includes explicit tags and decimal-string integer values to preserve precision.
- Raw slot commands still work and can coexist with typed records; slots remain opaque and unmarked. Typed read validates the requested bytes; typed update replaces the row in the existing slot.
- Added `TYPES.md` as the current supported-type reference with ranges, layout, limits, API/CLI examples, unsupported types, and a checklist for extensions. Updated `FORMAT.md` with exact record bytes.
- Page format remains version 2. No schema, tables, automatic row detection, implicit coercions, extra scalar types, or page migration was added.

### Evidence

- Added 30 codec/model cases covering exact bytes, integer extremes, Unicode/null/empty distinctions, owned storage, exact-fit capacity, malformed/truncated inputs, size limits, seeded rows, and sync/async update/delete persistence across two reopens.
- Added 14 CLI cases covering tagged output, int64 precision, Unicode, typed update/delete, empty rows, malformed/unsupported/out-of-range input, raw-record decode rejection, and failure without storage mutation.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 184 tests pass without failures/skips/build warnings.
- Real subprocess calls through `mise cli` passed typed insert/read/update/delete, Unicode, null/empty text/empty rows, both int64 boundaries, invalid-type/input exit codes, and confirmation that the page version remains 2. Temporary databases and a process-local trust override were used.

### Next step

Review Dru's next type additions using `TYPES.md` as the supported baseline. Do not guess or implement further types until their requirements are given; tables/catalog remain later roadmap work.

## Bundled documentation server

### Goal

Make documentation browsable through `curio docs --serve` and `mise cli docs --serve`, instead of requiring readers to navigate raw Markdown files.

### Completed work and decisions

- Added a database-independent `docs --serve` command, with optional `--port` (default 7070), local URL output, Ctrl+C shutdown, and usage/port-conflict errors.
- Added a small ASP.NET Core/Kestrel HTTP host that explicitly listens only on IPv4 loopback. It does not open a database, map arbitrary filesystem paths, or expose mutation APIs.
- Embedded the existing README, types, format, roadmap, next-step, and history sources plus CSS into the CLI assembly. Markdown remains the editable source of truth; published builds do not need the repository or current working directory to serve docs. Content changes require rebuilding/restarting.
- Added navigation, responsive light/dark styling, rendered tables/code blocks, heading anchors, a skip link, content types, HEAD responses, source-name redirects, and internal Markdown link rewriting.
- Added Markdig for documentation rendering only; raw HTML is disabled and a restrictive CSP prevents script execution. The storage engine has no new dependencies or format changes.
- The console executable is now named `curio`. No global tool/PATH installation was performed. The framework-dependent CLI now references the ASP.NET Core shared framework, included in the development SDK.
- README starts with server instructions and explains the loopback binding, embedded content, restart requirement, direct invocation, and runtime prerequisite.

### Evidence

- Added 19 documentation tests covering six rendered pages, Markdown tables/code/navigation, CSS, HEAD, aliases, read-only endpoints, arbitrary-file rejection, security headers, loopback binding, busy ports, invalid options, help, and cancellation.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 203 tests pass, without failures/skips/build warnings, including the existing database CLI and engine tests.
- Real subprocess smoke tests passed through both `mise cli docs --serve` and a Release-published `curio docs --serve`: all six pages and CSS, unknown-route rejection, explicit ports, and Ctrl+C shutdown.
- Published serving worked offline from an empty unrelated working directory with no database/files created there. Explicit loopback binding also worked with inherited `ASPNETCORE_URLS` set to a wildcard address. Temporary smoke servers and publish directories were stopped/removed afterward.

### Next step

Resume Dru-directed type additions. Documentation is now browsable through the CLI; no additional database features were introduced.

## Illustrated storage documentation

### Goal

Add SVG graphics explaining how data is stored, the database filesystem, and the construction of a page.

### Completed work and decisions

- Added three browsable guides: `/storage` (values to record/slot/page/file), `/filesystem` (database directory and primary-file page offsets), and `/pages` (page initialization and two insertions).
- Added hand-authored, self-contained SVGs: `storage-flow.svg`, `filesystem.svg`, and `page-layout.svg`. Diagrams use exact byte counts and offsets and explicitly distinguish schematic scale, raw versus typed records, and record versus page versions.
- Worked examples show `[null, int64:42, text:hi]` as a 22-byte record in slot 0 at offset 4074, and raw `hello`/`cat` insertions leaving free space `[28, 4088)`.
- Filesystem documentation describes current `primary.dat` ownership, exclusive access, page boundaries, and files that do not exist yet. Repository docs/assets are not database-owned files.
- Embedded the guides and SVGs into the CLI. Only explicitly allowlisted SVG routes under `/assets/` are served, with `image/svg+xml`, GET/HEAD, and existing security headers. No arbitrary directory serving was added.
- Added responsive image styling, SVG titles/descriptions, alternative text, and full-size links. Navigation and internal Markdown links include the new guides.
- Updated README and linked the visual guides from the format/type references. No database code or binary layout changed.

### Evidence

- Added seven cases for the three guide routes, three valid/accessibly labelled SVG assets and HEAD requests, missing-asset rejection, and worked-example arithmetic checked against actual encoded records and pages.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 210 tests pass without failures/skips/build warnings.
- A Release-published CLI served all three guides and embedded SVGs from an unrelated empty working directory. HTTP checks confirmed SVG MIME types, HEAD, missing-asset 404, no database creation, and clean Ctrl+C shutdown. Temporary smoke artifacts were removed.
- Rendered all three SVGs to thumbnails and visually inspected them for clipping, legibility, and diagram layout.

### Next step

Resume Dru-directed scalar type additions. The documentation site now provides a visual introduction to the existing storage model.

## Tables and the system catalog

### Goal and priorities

Persist named table schemas and heap rows, expose them through the CLI, and keep additional scalar types deferred. Dru requested datetime/datetimez/duration and candidate char/varchar fields further down the roadmap; their semantics remain undecided and none was implemented.

### Completed work and decisions

- Added immutable table schemas with 1..64 ordered int64/text columns and explicit nullability. Names are 1..64 ASCII identifiers, case-insensitive for identity, preserving display spelling. Duplicate names, count/type mismatches, and non-nullable nulls are rejected without coercion.
- Added a lazy persistent `CurioCatalog`: first table creation initializes `catalog.dat` page 0 slot 0 with `[text:curio.catalog, int64:1]`. Following typed records describe table IDs/names and column name/type/nullability triples. Definitions can occupy multiple catalog pages but each definition must fit one record.
- Catalog readers validate bootstrap identity/version, shapes, names, type codes, nullability, and duplicate IDs/names. Existing empty/malformed catalogs are rejected, not silently reinitialized.
- Table IDs increase from 1; each table owns `table-<8 lowercase hexadecimal digits>.dat`. CurioDirectory owns filename generation. User table names never become paths. A table heap starts empty and grows with initialized pages on insertion.
- Added schema-validated insert/read/scan/update/delete and `CurioRecordId(TableId, Page, Slot)`. Insert chooses an existing page with room or appends; scans materialize live rows in physical page/slot order. IDs from another table are rejected.
- Updates preserve IDs and must fit the original page; no row relocation or forwarding was introduced. Deletes retain tombstones; later inserts can reuse freed record space but not deleted slots. Persisted rows are decoded and schema-validated on access.
- Table/catalog operations are synchronous and open/close their own files per operation under the connection's exclusive primary-file ownership. Table handles reject use after connection disposal. Mutations write and flush before returning. File disposal now closes its stream in a finally block even if flushing throws.
- Preserved existing primary.dat low-level behavior and page version 2/record version 1. The catalog has its own version 1 bootstrap; no page/record format bump or raw-file migration was needed.
- Missing table files are not recreated. Missing catalog plus existing heap files is an error. Orphan filename collisions are never truncated or automatically registered. Validation failures leave catalog/heaps unchanged; I/O/crash failures are not transactional and can leave incomplete/orphaned state. There is no rollback, WAL, recovery, or automatic orphan reconciliation.
- CLI additions: `catalog`, `table list/create/describe/insert/read/scan/update/delete/inspect`. Columns use `name:int64` or `name:text`, with optional `?` for nullable; row values retain the explicit typed-value syntax and lossless int64 JSON representation.
- Added the served `/tables` guide and exact catalog layout. Updated filesystem docs/SVG and storage/type/format references for the new files and table layer. Raw CLI page/slot/record operations and `info` remain scoped to primary.dat.
- Removed the completed table/catalog increment from the forward-looking roadmap. Buffer management is the next engine task; requested additional types follow it before indexes.

### Evidence

- Added 32 table/catalog/CLI cases plus one served-documentation case. Coverage includes lazy bootstrap, exact catalog payloads, schema ownership/validation, reopen persistence, multi-page heaps and catalogs, table isolation, stable IDs, grow-failure atomicity, corrupt catalog/row rejection, missing/orphan files, handle lifetime, and CLI commands/error codes.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 243 tests pass without failures/skips/build warnings.
- Real `mise cli` subprocess smoke tests passed schema persistence, case-insensitive lookup, Unicode/int64 precision, multi-page insertion, scan/read/update/delete, table isolation, rejection without file changes, lazy catalog creation, expected filenames, and unchanged primary-file info. Temporary databases and process-local trust overrides were used.

- A Release-published CLI served `/tables`, the updated filesystem SVG, and the forward-looking roadmap from an unrelated empty working directory without opening a database; Ctrl+C shutdown succeeded.

### Limits and next step

No schema alteration, table rename/drop, primary keys, uniqueness, SQL, async table API, buffer cache, indexes, extra scalar types, transactions, or general database integrity/recovery tool was added. Buffer-cache identity must include file identity as well as page number; `NEXT_STEP.md` now defines that task.

## Buffer management, temporal types, and persistent indexes

### Scope decisions

Dru explicitly selected all three increments, not just buffer management. A follow-up choice established datetime as wall-clock time, datetimez as an instant retaining its numeric offset, and duration as signed elapsed time, all at 100-nanosecond precision. Char/varchar were explicitly deferred. The first index is single-column/non-unique with equality and ranges, maintained by correctness-first bulk rebuilds rather than incremental split/merge.

### Buffer management

- Added a connection-owned bounded LRU cache, default 64 frames, keyed by canonical file identity and page number. Primary/catalog/table/index metadata and published tree reads share it; bulk index builds write fresh temporary files directly.
- Added snapshot leases, pins, explicit MarkDirty publication, stale-writer version rejection, and safe retained views after unpin/eviction. Capacity bounds resident frames, not caller snapshots/all allocations.
- Dirty eviction and flush write/flush before clearing dirty state. Read/writeback/flush failure preserves retryable cached data. Close rejects outstanding pins; failed close/flush can be retried.
- Integrated short-lived owned-file I/O without losing cached clean pages; the primary ownership handle remains open. Async misses/writeback use async I/O with context-independent continuations.
- Added capacity configuration, counters, primary-page PinPage, clean-only Clear/InvalidateFile, and CLI cache stats/demo. External raw writes bypass cache coherence; fault-injection tests explicitly clear clean cached copies before rereading corruption.

### Temporal values

- Added datetime/dateTimeValue (Unspecified kind), datetimez/DateTimeZ (UTC ticks plus retained signed offset minutes), and duration/TimeSpan variants with record tags and catalog column codes 3, 4, and 5.
- Kept page version 2 and record/catalog version 1. Old bytes/tags are unchanged; new codes are additive, and older readers reject unknown new codes.
- Added strict invariant parsing/formatting, full tick precision/range checks, retained fractional-hour offsets, and explicit rejection of implicit zones, invalid dates/offsets, overprecision, and calendar-period duration syntax.
- Extended table schema validation and CLI typed JSON/column declarations. DateTimeZ value representation equality includes offset; index key comparison uses the UTC instant.

### Persistent indexes

- Added lazy indexes.dat definitions and numeric-ID B+ tree page files. Trees contain an identity/version descriptor, typed node headers, sorted leaf entries with row IDs, child-minimum branches, and forward leaf links. Bulk-built leaves have equal depth; branches require at least two children.
- Added equality and inclusive bounded/unbounded ranges, duplicates, null omission, type-aware temporal ordering, and ordinal UTF-16 text ordering. Keys are capped at 512 encoded bytes (502 UTF-8 bytes for text).
- Index queries descend through branch pages and visit relevant linked leaves, fetch rows by stable IDs, and validate visited structure/row references. Full unbounded scans check the descriptor's entry count. This is not a checksum/global integrity guarantee.
- Table mutations preflight keys, mark indexes dirty, write/flush heap changes, rebuild registered trees into temporary files, invalidate clean old cache frames, publish replacements, and clear the marker only after all succeed.
- A post-heap rebuild error may mean the row already changed. Indexed queries and further mutations fail closed while dirty; explicit index rebuild repairs registered trees. Markers/renames do not provide WAL, force ordering, rollback, or power-loss transactions. Unregistered orphan files/catalog damage still require manual inspection.
- Exposed index list/create/inspect/find/range/rebuild and cache counters/node visits through the CLI.

### Documentation and roadmap

Added served buffer/index guides; revised types, binary format, filesystem SVG, table contracts, examples, and failure limits. Removed shipped cache/temporal/index work from the forward-looking roadmap. Relational execution is next; char/varchar, incremental index maintenance, SQL, and transactions remain future work.

### Evidence

- Added 46 cases across buffer, temporal, index, CLI, and served-doc tests.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 289 tests pass without warnings/failures/skips.
- Buffer tests cover file identity, LRU/clean/dirty eviction, pin/close rejection, stale leases, retained data, cancellation, injected read/write/flush failures, retry, shared multi-file persistence, and bounded capacity.
- Temporal tests cover exact tags/bytes, min/max values, sub-microsecond precision, malformed ticks/offsets/text, strict parsing, offset retention, and schema/CLI persistence.
- Index tests cover duplicate/range/null behavior, 65-row unary-tail redistribution and a 500-row three-level tree, sublinear point-node visits, a one-frame cache across multiple index rebuilds, persisted lookup, corrupt/cyclic nodes, key limits, empty trees, temporal ordering, CLI commands, missing-file repair, and a deliberately failed post-heap rebuild that remains fail-closed until repaired.
- Real mise subprocess checks passed cache hits, all temporal types and tick precision, offset-equivalent key lookup, range ordering, persistent index maintenance, null omission, dirty-marker blocking/rebuild, missing-tree repair, and rejection of deferred char/varchar declarations without file changes.
- A Release-published executable served the bundled buffer/type/index/format/roadmap guides from an unrelated working directory without opening a database, shut down cleanly, and then created a temporal table/index and performed a persisted instant lookup. Temporary test/publish files were removed.

## Initial relational execution — scans, predicates, projections, and limits

### Goal and scope

Implement the next focused executor increment independent of SQL text: pull-based table/explicit-index scans, typed predicates, projections, limits, plans, and a CLI demonstration. Ordering, joins, aggregation, automatic planning, and SQL parsing remain future work.

### Completed work and decisions

- Added immutable bound CurioQuery pipelines with TableScan/IndexScan, Where, Select/SelectColumns, Limit, Explain, and lazy Execute. Plans show the exact operator order and source database/table/index identities; no optimizer or hidden reordering was introduced.
- Added public scalar column/literal ASTs and predicate comparison/null-test/And/Or/Not/constant-truth ASTs. Binding validates names, compatible scalar types, operators, aliases, and literals before reading data, even on empty inputs, zero limits, or unreachable logical branches.
- Chose explicit three-valued predicate semantics: null comparisons yield Unknown; filters retain True only; IsNull/IsNotNull are explicit; And/Or/Not use documented truth tables and runtime short-circuiting after full binding. This adds no persisted boolean scalar or SQL parser.
- Non-null comparisons reuse index ordering, including datetimez equality by UTC instant despite retained-offset representation differences. No implicit coercions were added.
- Projections preserve order, support aliases/constants, retain source row IDs as diagnostic lineage, and expose immutable result metadata. Always-null expressions have no declared scalar type. Later API operators bind against projected aliases. Pipelines are capped at 24 operators, predicate depth at 32, and projection count at 64.
- Added actual lazy table EnumerateRows and index EnumerateRange sources, including streaming B+ tree traversal and on-demand heap fetches. Existing Scan/Range compatibility APIs still materialize. Limit does not pull an extra row; zero does not open the source cursor.
- Added managed read scopes spanning source iteration: mutations/catalog/index changes, primary writable leases, and connection close reject active readers. Explicit page leases must be released before starting read cursors. Pins are released before yielding; early break, limits, and errors release read scopes. Multiple serialized read cursors can coexist; this is not thread safety, MVCC, or transaction isolation.
- Query plans/metadata remain inspectable after close, but execution checks connection lifetime. Repeated executions observe current data rather than caching rows. Index binding rejects cross-table/database paths, validates bounds, and runtime pulls recheck dirty state.
- Added CLI query options for repeated AND filters, explicit index bounds, ordered projections/aliases/literals, limits, and explain. CLI binds first and materializes before emitting data JSON, preventing partial output on read errors. Syntax/payload errors remain code 2; binding/operation errors are code 1.
- Added served /queries documentation and updated table/index/cache/type references and README. No page, record, catalog, or index encoding changed. Removed shipped executor pieces from the forward-looking roadmap; ordering is now the single next task, followed by joins.

### Evidence

- Added 39 query/API/CLI cases plus one served-documentation case, using a one-frame cache to exercise snapshot/resource ownership under eviction.
- Tests cover all comparison operators, three-valued truth tables, ordinal/temporal/column comparisons, null tests, binding failures, aliases/constants/lineage, plan structure, operator order, zero/early limits, no N+1 reads, unvisited corruption, lazy indexed heap fetches, duplicate-preserving table/index equivalence, identity/dirty-state checks, cursor lifetime, mutation/close rejection, error cleanup, bounded recursion, CLI error codes, and unchanged stored bytes.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 329 tests pass without warnings/failures/skips.
- Real mise subprocess checks passed filters, null/unknown behavior, temporal equality, aliases/constants, zero/positive limits, indexed equivalence, explain output, source IDs, quoted data, error codes, and byte-for-byte unchanged database files.
- A Release-published executable served the bundled query guide and forward-looking ordering roadmap from an unrelated empty working directory without creating a database, shut down cleanly, and then executed typed projected queries/explain/binding-error cases without changing stored bytes. Temporary smoke artifacts were removed.

### Next step

Implement explicit bounded ordering, including null placement, deterministic ties, blocking-operator ownership, and CLI plans; keep joins/SQL/aggregation and other deferred work separate.

## Ordering and nested-loop joins

### Scope

Dru explicitly requested ordering and joins together, extending the previous scan/filter/project/limit executor rather than adding SQL syntax. The increment supports stable multi-key ordering and inner/left joins; no optimizer, hash/index-assisted join, aggregation, right/full join, external spilling, or SQL parser was added.

### Contracts and implementation

- Added OrderBy with 1..64 bound keys, independent asc/desc and first/last null policies, and stable input-ordinal ties. Defaults are ascending/nulls last for either direction. Comparisons reuse scalar/index semantics, including ordinal text and datetimez UTC instants.
- Sort buffers all input before yielding. There is no hidden sort/limit rewrite: a limit above sort cannot avoid its full input read, while zero limit never pulls the operator.
- Added Join with arbitrary bound predicates, distinct aliases, same-live-database inputs, and explicit inner/left kinds. It pulls the first left row, buffers the right once, and probes it in input order for every left row. Empty left does not pull right; empty right lets inner join stop early. Duplicate matches survive; only True ON conditions match; unmatched left rows get one null-padded right side.
- Join output qualifies every current input name; nested joins retain full dot-separated paths. All right columns become nullable for left joins. Persistent identifier/schema rules did not change. Join output is capped at 256 columns; the existing 24-operator budget counts both branches and repeated subquery occurrences.
- Added immutable flat ordered SourceIds lineage, preserving real contributors and self-join duplicates without fabricated unmatched-right IDs. Projection/order/limit preserve it. SourceId remains the first contributor for single-source callers; records retain their two-value deconstruction API. Lineage does not authorize projected/joined writes or provide an alias-to-row map.
- Added per-buffer row and accounted-byte budgets, default 10,000 rows and 16 MiB. Positive configuration binds before execution; exact boundaries succeed and overflow throws without spilling. Accounting includes row/lineage/value costs, single-value encoded sizes, and text UTF-16 units; it is not an exact CLR heap/global query-memory cap. Wide in-memory rows are supported without weakening persistence limits.
- Sort/join own read scopes through buffered output after child EOF, preventing mutation/close even with no source pins held. Scope disposal covers EOF, early limits/breaks, budget errors, and corrupt input. Queries work with a one-frame page cache; buffered rows are separate from cache frames.
- Added CLI --order-by, one --join inner|left equality join, and --buffer-rows/--buffer-bytes. Pipeline order is scan/join/filter/project/sort/limit. Qualified filters and projections are supported; sorting binds projection aliases. Plans expose blocking work, keys/policies, both join inputs, ON/kind, and budgets. Data JSON includes sourceIds; read/budget failures emit no partial JSON.
- Updated the bundled query guide with examples and an accessible row-flow SVG whose worked output is checked against execution. SVG uses presentation attributes compatible with the strict CSP. Roadmap entries for shipped ordering/joins were removed; SQL tokenization is the single next task. Binary formats and persisted database filenames are unchanged.

### Evidence

- Added 42 relational/API/CLI/diagram cases and one served-SVG case. They cover directions/null placement, stable/multiple/alias keys, temporal/ordinal comparisons, exact/overflow row and byte budgets, empty/zero-limit behavior, blocking reads, wide rows, duplicate/null/nested/indexed joins, metadata/lineage, identity/type/alias/column/operator bounds, error/early-disposal cleanup, CLI codes, and unchanged stored bytes.
- dotnet test --no-restore and dotnet test --no-restore -c Release: all 372 tests pass without warnings/failures/skips. git diff --check is clean.
- Real mise subprocess checks passed multi-key/null ordering, stable ties, inner/left duplicates, qualified aliases, padded-null filters, multi-source lineage, plans, zero-limit short circuit, budget/binding/usage failures, shell-metacharacter quoting, and byte-for-byte unchanged database files.
- A Release-published executable served the bundled query guide, CSP-compatible SVG, and forward-looking SQL roadmap from an unrelated empty directory without opening a database; clean shutdown succeeded. Published queries reproduced the exact diagram output/lineage, exposed plans, rejected budget overflow without partial JSON, and left stored bytes unchanged. Temporary artifacts were removed.

## Independent PEG/packrat parsing library

### Direction and scope

Dru selected a PEG/packrat approach for SQL and explicitly requested its own class library with extensive independent testing. This redirects the planned standalone SQL-tokenizer task: establish reusable parsing machinery first, then compose SQL lexical/grammar rules and ASTs on top. No DuckDB engine/parser dependency, SQL grammar, SQL binder, or SQL execution command was added.

### Completed work and decisions

- Added the .NET 10 ACM.Curio.Parsing class library and separate ACM.Curio.Parsing.Tests NUnit project to the solution. The library has no package, engine, CLI, or test-framework dependencies; an architecture test and external DLL consumer verify the separation. Existing engine and CLI projects do not acquire a parser runtime dependency.
- Added immutable typed grammar nodes for literals (optional ordinal ignore-case), character predicates, empty/failing rules, EOF, ordered choice, sequences, semantic maps, optional values, bounded/possessive repetition, positive/negative lookahead, exact captures/spans, labels, and recursive definitions.
- Full-input parsing is the default; prefix parsing is explicit. Choice is ordered/local, not longest-match, and later failures do not reopen a successful choice. Failed whole alternatives retry from their original offset. Nullable successful repetition is rejected even with a finite positive maximum; zero maximum never invokes its child.
- Every node caches successes and failures by object identity/input offset within a fresh invocation. In-progress entries diagnose reachable direct/indirect left recursion; seed-growing left recursion is not implemented. Expression examples use precedence layers and left folds. Statistics expose requests, actual evaluations, memo hits, and entries.
- Syntax mismatches return typed results; invalid arguments, grammar faults, limits, cancellation, and semantic callback failures remain distinct. Optional values distinguish absent/default/null; failure has no readable Value. Inputs, spans, offsets, and columns use UTF-16 units; CRLF counts as one newline.
- Diagnostics compose furthest failed alternatives with sorted/deduplicated immutable expectation lists, while discarding recovered/speculative failures and optional/repetition termination probes. This is not global failure history, error recovery, or a cut system.
- Added per-invocation inclusive limits for input length, memo entries, evaluation requests (including hits), and active uncached node depth. Defaults are 65,536 / 100,000 / 1,000,000 / 128, with a hard configurable depth ceiling of 256. Cancellation checks run before/between node evaluations. These limits are not a heap cap, timeout, callback sandbox, or general linear-complexity guarantee.
- Grammar structure is reusable across independent parallel sessions; callbacks must be pure/thread-safe and semantic values treated as immutable. Speculative callbacks may run before a containing branch fails, and memoized actions do not repeat. No parse table survives in a result or grammar node after the invocation.
- Added PARSING.md and the bundled /parsing guide, updated README/project guidance, and changed the one next task to a syntax-only SQL SELECT grammar/AST. The forward roadmap keeps SQL binding/execution and later statements deferred. No database bytes, identifiers, persisted types, or file formats changed.

### Evidence

- Added 75 independent parser cases and one served-guide case. Tests cover ordered choice/backtracking, repetition/zero progress, lookahead, optional null/default values, immutable outputs, exact spans, ordinal/culture/Unicode behavior, error positions/labels, direct/indirect recursion, memoized successes/failures, invocation isolation, exact resource boundaries, work on cache hits, cancellation, exceptions, shared concurrent grammars, and bounded work for a shared recursive-failure example.
- Included arithmetic precedence/associativity and quoted-string grammar examples, plus 6,000 seeded generated grammar/input scenarios compared with an independent non-memoized recognizer.
- dotnet test --no-restore and dotnet test --no-restore -c Release: 75 parser tests plus 373 database/CLI/docs tests pass (448 total), with no warnings/failures/skips. git diff --check is clean.
- An unrelated console project referenced only the standalone Release DLL and successfully produced a consumer-defined typed AST with exact spans and verified memo reuse.
- A Release-published CLI served /parsing and the updated next-step guide from an unrelated empty directory without creating a database, included no PEG runtime DLL, and shut down cleanly. Temporary consumer/publish artifacts were removed.

## Basic SQL CRUD and table-DDL grammar

### Direction and scope

Dru first requested SQL grammar, then explicitly expanded the scope before going to bed to include basic INSERT/UPDATE/DELETE/SELECT and CREATE/DROP syntax. Implemented all six statement families as syntax-only parsing and AST inspection, preserving the separation from binding/execution. No SQL command mutates storage, and deferred char/varchar semantics were not introduced.

### Completed work and decisions

- Added the independent .NET 10 ACM.Curio.Sql class library and its own NUnit project. It references PEG and BCL only, not the engine. SQL grammar uses shared packrat nodes and lexical PEG rules rather than a separate tokenizer.
- Added immutable record ASTs with ImmutableArray collections and exact UTF-16 spans for statements, expressions, predicates, identifiers, parameters, clauses, assignments, VALUES rows, and column definitions. Spans exclude surrounding trivia; statements include an optional semicolon. Integer spellings preserve sign/zeros/precision for future binding instead of parsing into CLR numeric values.
- SELECT supports required FROM, scalar/wildcard/qualified-wildcard items, explicit/bare aliases, inner/left joins with ON, typed-syntax-neutral comparisons and IS [NOT] NULL, grouped predicates, NOT/AND/OR precedence, column-based ORDER BY directions/null placement, and unsigned-integer/named-parameter LIMIT.
- INSERT supports optional explicit column lists and multiple non-empty VALUES rows. UPDATE supports scalar assignments and optional WHERE; DELETE supports optional WHERE. Duplicate names, inconsistent row widths, missing objects, type errors, and out-of-range numbers are binding concerns, not syntax execution.
- CREATE TABLE supports IF NOT EXISTS, ordered column declarations, explicit/unspecified nullability, BIGINT/INT64/INTEGER signed-64-bit spellings, TEXT, DATETIME, DATETIMEZ, and DURATION. DROP TABLE supports IF EXISTS. No primary/foreign/unique/default/check constraints, index/database DDL, alteration, char/varchar, or cascading semantics were added.
- Keywords compare ordinally ignoring case; ASCII names retain casing and use the persistent 64-character naming shape. Added named @parameters, doubled single-quote escaping, newline/Unicode string content, line/non-nested block comments, token boundaries, and exactly one optional trailing semicolon. Strings reject NUL/unpaired surrogate units. Quoted identifiers, functions/arithmetic, temporal literal/cast syntax, batches, and broad SQL compatibility remain unsupported.
- Added generic PEG predictive ManyWhile and committed-post-separator SeparatedBy primitives, plus a public present-option constructor. These keep malformed introduced clauses/lists as real failures instead of swallowing them as absent. Existing ordinary Many semantics are unchanged. Added focused tests for bounds, consumption, progress, and immutable results.
- Added lexical/list/operator/join caps and inherited configurable PEG budgets. SQL defaults are 65,536 input units, 200,000 memo entries, 2,000,000 requests, and 256 active uncached nodes. An iterative post-parse walk additionally caps ASTs at 4,096 occurrences and depth 64. Limits/cancellation remain distinct from ordinary syntax failure; these are not heap/time guarantees.
- Added directory-free mise cli sql parse inspection with polymorphic JSON, exact spans, string-valued enums, precision-preserving numeric text, and parser statistics. Invalid syntax/limits/usage return 2 without partial JSON; cancellation returns 1. The route is handled before database request parsing/opening. Existing executable table/query commands are unchanged.
- Added the bundled /sql guide with examples, grammar outline, dialect boundaries, resource rules, and parse-only warnings; updated parser/type/index/query references and README. Removed completed syntax work from the roadmap; SQL SELECT binding/execution is the one next task. Binary formats, storage ownership, and persisted scalar types did not change.

### Evidence

- Added 117 SQL cases, eight PEG cases, fourteen CLI cases, and one served-guide case (140 new). Coverage includes all six families, golden ASTs/spans, malformed/unsupported corpus, precedence/aliases/parameters, integer precision, nullability, Unicode/comments/culture, introduced-clause EOF diagnostics, list/join limits, resource/cancellation/deep-tree behavior, parallel sessions, immutable outputs, engine independence, generated statements and thousands of truncated prefixes, and JSON inspection.
- dotnet test --no-restore and dotnet test --no-restore -c Release: 83 PEG + 117 SQL + 388 database/CLI/docs tests pass (588 total), without warnings/failures/skips. git diff --check is clean.
- CLI tests parse mutations/DDL while a real database remains exclusively open and verify unchanged heap/catalog bytes, primary length, filenames, and existing rows; syntax inspection never acquires a database connection.
- Real mise subprocess checks passed all six AST kinds, joins/precedence/parameters, exact UTF-16 spans, numeric precision, Unicode/shell-metacharacter quoting, nullability, and code-2 syntax errors without partial JSON.
- An unrelated console referenced only SQL/PEG Release DLLs and parsed all six families with preserved integer precision and no engine dependency. A published CLI parsed all families from an empty unrelated directory without creating files, left an existing database byte-for-byte unchanged, served bundled SQL/next-step guides, and shut down cleanly. Temporary artifacts were removed.

## SQL docs playground and statement reference pages

### Direction and scope

Dru interrupted the next binding task to request a SQL playground inside the docs and one reference page per statement, aiming toward PostgreSQL-like documentation quality. Implemented syntax inspection and a command-reference structure, not PostgreSQL compatibility or SQL execution. SELECT binding/execution remains the one next engine task.

### Completed work and decisions

- Added /sql/playground with an embedded, dependency-free browser editor, six statement examples plus an invalid example, explicit parse button/keyboard shortcut, syntax feedback, UTF-16 error location/focus, AST JSON, and packrat counters. No fake tables/results or database selector were added; acceptance is clearly labeled syntax-only/unbound.
- Example IDs can be linked from reference pages without placing SQL in URLs. Edited input invalidates prior results, aborts pending work, and increments a generation token so late responses cannot replace newer results. Transport/offline failures recover; source and diagnostics use textContent rather than HTML injection. No local storage, SQL history, external service, or application persistence was introduced.
- Added the loopback POST /api/sql/parse endpoint backed directly by SqlParser. It validates the actual listener Host/port, same-origin Origin, fetch-site metadata, and UTF-8 text/plain; no CORS is enabled. It has 256 KiB byte/65,536-unit input bounds, two concurrent body-read/parse slots with no queue, a cooperative two-second deadline, and inherited PEG/AST budgets. Syntax, encoding, transport, saturation, and resource failures remain distinct structured responses. There is no connection/execution/filesystem API.
- Kept the default CSP restrictive, allowing self-only scripts/connections only on the playground page (including canonical routing variants); no unsafe-inline/eval or remote assets. Assets remain build-time embedded. Added no-cache docs/assets and no-store parser responses, referrer restrictions, bounded connections, and no source-body logging. Static reference pages need no JavaScript; a CLI/no-script fallback is provided.
- Reorganized SQL.md into a reference index with shared lexical/grammar/API/resource rules. Added SQL-SELECT.md, SQL-INSERT.md, SQL-UPDATE.md, SQL-DELETE.md, SQL-CREATE-TABLE.md, and SQL-DROP-TABLE.md, served at their /sql/<statement> routes. Each uses Synopsis, Description, Parameters, Outputs, Examples, Diagnostics, Compatibility, and See also, with clear syntax-only status and command-specific constraints.
- Added SQL reference navigation/current-page markers, local section links, links into the matching playground example, canonical Markdown redirects, and responsive light/dark editor/output layouts. Documented semantic/binding boundaries, nullable/type defaults, unfiltered mutations, dialect differences, unsupported clauses, and the lack of transaction/command effects instead of implying PostgreSQL feature parity.
- Added source-guide links and updated README/agent context without changing the forward engine roadmap or any SQL/storage behavior. No parser grammar, binary encoding, catalog, data, or index format changed.

### Evidence

- Added 33 cases: six served statement pages and 27 playground/API/reference tests. They cover every statement family, exact UTF-16/CRLF diagnostics, structured errors, invalid encoding/media, byte/unit/chunked bounds, origin/Host/fetch-site rejection, methods/file isolation, parser limits, saturation/cancel cleanup, the real read deadline, CSP/assets/no-script structure, immutable/open-database isolation, every playground example, every statement-page SQL code block, and internal links/anchors.
- dotnet test --no-restore and dotnet test --no-restore -c Release: all 621 tests pass (83 PEG, 117 SQL, 421 database/CLI/docs), without warnings/failures/skips. git diff --check and node --check pass.
- A saturation test initially raced server admission under Release scheduling. It now synchronizes on HTTP 100 Continue (sent at the handler's first body read after slot admission), rather than assuming sent headers imply active readers; five repeated Release probes passed.
- Real headless Chrome checks passed seven examples, AST/stats rendering, keyboard parse, EOF focus, malicious literal text without DOM execution, edit invalidation, a deliberately delayed stale-response race, offline recovery, mobile overflow/layout, example deep links, and no-JavaScript references/fallback. Desktop/mobile screenshots were inspected.
- A Release-published CLI served all six references and embedded assets from an unrelated empty directory; real example/API calls and foreign-origin rejection passed. The same browser workflow passed against the published build, no database/files were created, and Ctrl+C shutdown succeeded. Temporary smoke artifacts were removed.

## Engine source organization and namespace quality pass

### Scope and audit

Dru requested a quality pass through src/ACM.Curio: dedicated files per class, a column-type folder/namespace, and an index folder/namespace. The audit found 27 engine source files, seven of which bundled multiple top-level types, plus nested variants/operators/implementation helpers. This interrupted feature work only for organization; SQL SELECT binding/execution remains next. PEG and SQL syntax libraries were not reorganized.

### Completed changes

- Split engine classes, records, structs, interfaces, and enums into dedicated named files. There are now 82 distinct declared types across 83 source files; CurioQuery retains its existing two method-group partial files. Nested variants/helpers have their own Outer.Inner.cs files, with partial ancestor containers preserving qualified API names, visibility, constructors, and private implementation access rather than promoting helpers to public types.
- Added Types/ with namespace ACM.Curio.Types: CurioColumnType, CurioColumn, CurioValue and its six nested variants, CurioTemporal, and shared CurioValueComparer (11 files). Record/codecs, table schema/IDs/rows, and query models remain in the root engine namespace.
- Added Indexes/ with namespace ACM.Curio.Indexes: CurioIndexCatalog, CurioIndex, CurioIndexDefinition, CurioIndexInfo, and internal CurioBPlusTree with its three helper records (eight files). Index metadata is no longer bundled into scalar comparison code.
- Extracted buffer source/stats/leases/frame, table models, expression/predicate/bound models, query operators/budgets/options, page-header enums, file constraints, and read-scope helpers. Renamed the remaining CurioExpressions implementation file to CurioExpressionBinder.cs. This is a source layout/namespace change, not a rewrite of these mechanisms.
- Updated engine, CLI, and test consumers with explicit Types/Indexes imports. Public namespace moves intentionally require C# callers to update imports/rebuild; no obsolete root aliases or test-only global imports hide the change. Nested spellings such as CurioValue.Int64, CurioPredicate.Compare, and CurioPageHeader.CurioFormatVersion remain intact.
- Added four Roslyn-based source-organization guards: one implemented type per named file (allowing partial scoping ancestors), folder/namespace alignment, exclusive Types/Indexes ownership, and retained nested API/storage codes. Compiler references come from the required .NET SDK in the test project only; production assemblies acquire no Roslyn dependency.
- Updated README, type/index/table/query examples, namespace migration notes, and contributor rules. Forward feature plans were left unchanged. No scalar tags, type codes, filenames, page/record/catalog/index versions, storage formats, or intended runtime behavior changed.

### Evidence

- A syntax-token audit before/after confirmed all 385 explicit method, constructor, property, field, and enum-member token sequences and declaring-type paths (excluding the intentional namespace relocation) are identical.
- dotnet test --no-restore and dotnet test --no-restore -c Release: all 625 tests pass (83 PEG, 117 SQL, 425 database/CLI/docs), with no warnings/failures/skips. git diff --check is clean.
- Built a pre-refactor CLI from the committed source in a canonical-path temporary checkout. Its persisted nullable/text/int64/temporal tables and duplicate-key/instant indexes were read by the refactored CLI with identical catalog/table/query/index JSON and unchanged read-only database hashes. The pre-refactor reader also accepted new table writes and rebuilt indexes from the refactored binary.
- An unrelated C# consumer referenced only the refactored engine DLL, imported the new Types/Indexes namespaces, and exercised nested scalar construction, table creation/insertion, index metadata/lookup, and temporal parsing. Temporary source/smoke artifacts were removed.

## Entry template

Future entries should capture:

- date and lesson;
- learning goal;
- completed work;
- decisions and trade-offs;
- tests or demonstrations;
- open questions;
- the next lesson.
