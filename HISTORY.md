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

## Single-table SQL SELECT binding and execution

### Direction and contract

Dru selected the first SELECT vertical slice: one table, projection, and WHERE. Implemented an explicit execution surface without reinterpreting `sql parse` or changing the syntax-only playground. Joins, ORDER BY, LIMIT (even zero), parameters, and SQL mutations/DDL remain unexecutable; unsupported clauses are rejected rather than silently omitted.

### Completed work and decisions

- Added `ACM.Curio.Sql.Execution`, referencing the engine and independent SQL syntax library. Neither the engine nor the parser acquires a dependency on the other. `SqlSelectBinder.Bind(connection, statement)` returns the existing immutable `CurioQuery` pipeline, not another executor or connection-owning wrapper.
- Bound catalog/table/column names with ordinal case-insensitive comparison, qualified/unqualified columns, table aliases that hide the original qualifier, and schema-ordered wildcard expansion. Output column names default to canonical schema names; literal projections require explicit aliases. Duplicate output names are rejected ignoring case, including wildcard overlap, matching the executor's named-projection contract. Expansion is capped at 64 columns.
- Added exact signed-int64 conversion, Unicode text/NULL projections, all existing comparison/null predicates, NOT/AND/OR, groups, and predicate constants. No coercion or predicate rewrites were introduced. Every branch binds before execution; output aliases are invisible in WHERE. Temporal columns retain their types and compare through existing engine semantics.
- Added `SqlBindingException` with half-open UTF-16 source spans for unknown names, unsupported features, output collisions, range/type errors, and resource limits. Binding reads metadata but never scans rows; corrupt catalog/storage failures remain storage errors. The binder has node/depth budgets and preserves the engine's stricter predicate-depth budget.
- Added `<directory> sql execute "<SELECT>" [--explain]` with typed rows, result schema, source lineage, bound plans, and cache statistics. Syntax/usage/non-SELECT rejection happens before opening storage (exit 2); binding/read/storage errors return 1. Results materialize before JSON output to avoid partial output on late read failure. Existing connection opening can still create a missing directory/primary file; SELECT itself makes no logical writes and adds no read-only-open claim.
- Reused executor lifetime contracts: caller-owned connection, disposable lazy enumerators, reusable plans that see current rows rather than snapshots, managed mutation/close blocked while cursors are active, and no page pins held between yielded rows. No blocking operators, index selection, persisted formats, or transactional behavior were added.
- Updated README, SQL references, query guide, and agent context. Removed the completed slice from the forward roadmap and narrowed `NEXT_STEP.md` to typed SELECT parameters; ORDER BY/LIMIT and join binding remain subsequent work.

### Evidence

- Added 53 end-to-end/binding/CLI cases covering projections, duplicate rows, schema/nullability/lineage, all comparisons and three-valued predicate combinations, alias/wildcard scope, literal integer boundaries and Unicode, exact diagnostic spans, pre-row errors on empty tables/unreachable branches, temporal comparisons, expansion/depth bounds, and ordinal names under Turkish culture.
- One-frame-cache tests verify repeatable/current-row plans, early disposal, no yielded pins, mutation/close exclusion, post-disposal failure, binding/explain over corrupt heap rows without reading them, late read-error cleanup, and no partial CLI JSON. CLI tests verify byte-for-byte database stability and syntax/non-SELECT rejection before directory creation. Existing parser/playground isolation suites remain green.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 678 tests pass (83 PEG, 117 SQL, 478 database/CLI/docs), without warnings/failures/skips. `git diff --check` is clean.
- A real Release CLI subprocess smoke from an unrelated temporary directory passed projection/WHERE/null/Unicode results, explain, unsupported LIMIT and DELETE execution rejection, syntax-only DELETE inspection, and unchanged database SHA-256 hashes. The database path included spaces and a semicolon; no stray files were created. Temporary smoke data was removed.

## Demo-schema EXPLAIN in the docs playground

### Direction and scope

Dru requested the same Explain capability on the docs site and selected a built-in demo schema rather than opening a user-selected database. This interrupts typed-parameter work only for docs tooling; `NEXT_STEP.md` remains typed SELECT parameters.

### Completed work and decisions

- Added an Explain SELECT button beside Parse SQL, a prominent indented bound operator tree, result names/types/nullability, expandable CLI-shaped `{ plan, columns }` JSON, and a collapsible fixed-schema panel. A new default example is explainable; existing broader syntax examples/deep links remain available. Explain collapses the AST while Parse opens it.
- Added bounded `POST /api/sql/explain`, using the same `SqlSelectBinder` and executor `Explain()` as CLI `--explain`, never `Execute()`. Fixed empty people/items/events schemas are instantiated in an isolated per-request temporary catalog because the current binder resolves a real catalog. Connections are disposed and directories removed in finally scopes, including binding failure/cancellation; crashes or filesystem cleanup failures remain honest limitations. No SQL text or user rows are written, no user database/path is accepted, and temporary paths are replaced with `<demo>` in returned plans.
- Exposed only fixed schema metadata at `/assets/sql-demo-schema.json`, generated from the same definitions used for binding. Normal browsing, schema retrieval, and Parse create no demo catalog. Unsupported JOIN/order/limit/parameter and non-SELECT explanations return real binding errors, not fabricated plans.
- Parse and Explain share the existing two-slot/no-queue admission, body/input/parser bounds, two-second cooperative deadline, Origin/Host/fetch-site checks, no-CORS/no-store policies, and restrictive CSP. Filesystem I/O is synchronous and cancellation is checked between stages, not a hard real-time guarantee. Catalog I/O failures return a sanitized 503 rather than host paths.
- Added binding-error UTF-16 spans and CR/LF/CRLF line/column locations with editor span selection. Mode changes/edits clear old plans, abort pending requests, and retain the generation guard against late responses. All source/plan/schema content renders via textContent. Updated current documentation and UI promises from “no database” to “no user database/query execution”; historical syntax-only decisions were retained above.

### Evidence

- Added 21 API/UI-structure cases covering exact recursive plan/column parity with the real CLI, schema definitions, temporary-catalog cleanup on success/binding failure, unsupported features/mutations, exact Unicode/CRLF binding diagnostics, syntax-versus-binding/resource errors, same-origin/media/encoding/method restrictions, and isolation from an exclusively open user database with unchanged bytes. Existing saturation coverage now proves Explain and Parse share admission slots.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 699 tests pass (83 PEG, 117 SQL, 499 database/CLI/docs), without warnings/failures/skips. `node --check` and `git diff --check` pass.
- Real headless Chrome checks passed default example/schema loading, real plan/columns/JSON, binding-span focus, syntax-only Parse after a binding failure, unsupported LIMIT feedback, safe malicious-literal rendering, edit invalidation and a deliberately delayed stale response, and mobile-width overflow checks. A desktop screenshot was inspected. The Release CLI served from an unrelated temporary directory; smoke browser profiles/catalogs were removed.

## Typed SQL SELECT parameters

### Direction and contract

Dru selected the next engine task: named typed parameters for single-table SELECT. Kept parsing independent of storage and left the docs playground's request format SQL-text-only. ORDER BY/LIMIT, joins, and mutations remain deferred.

### Completed work and decisions

- Added `SqlSelectBinder.Bind(connection, statement, parameters)` accepting an enumerable of bare-name/CurioValue pairs, including dictionaries. Preserved the original two-argument overload. Parameter collections are enumerated once into a bounded per-bind snapshot; immutable scalar values become existing literal expressions in the executor, so later caller collection changes do not affect a bound plan.
- Names follow the 1..64 ASCII identifier shape, without `@`, with ordinal-ignore-case comparison independent of caller dictionary comparer/current culture. Reserved-word names are allowed. Repeated references share one binding. Missing references, duplicate supplied names, and unused supplied bindings fail before row execution. At most 64 supplied entries are accepted; enumeration stops/disposes at overflow rather than materializing an unbounded enumerable.
- Supported null/int64/text/datetime/datetimez/duration values with existing one-value record-size/Unicode validation, including validation of unused values. No coercion, text interpolation, or contextual type inference was introduced. `CurioValue.Null` stays untyped with nullable projection metadata and three-valued comparison semantics; CLR null is rejected. Temporal comparisons preserve wall-clock/UTC-instant/duration semantics and offset-preserving output.
- Missing bindings report parameter source spans; mismatched types report comparison spans. Invalid/duplicate/unused supplied bindings and count overflow use the statement span because external bindings have no SQL source location. Both sides and all predicate branches still bind on empty tables and unreachable runtime branches. Parameter projections require output aliases, like literals.
- Added repeatable CLI `--param name typed-value` flags, in any order with `--explain`, reusing existing exact scalar encoding/parsing. Malformed options, invalid names/values, duplicate names, and overflow are usage errors before database opening (code 2); missing/unused/type errors are binding failures (code 1), including explain mode. Parameterized execution makes no logical writes and retains the existing lazy cursor/read-scope ownership contracts.
- Bound plans inline captured values rather than promising runtime rebinding or secret-safe Explain output. Documented this explicitly alongside C# and CLI examples. Docs Parse still accepts parameters as syntax, while demo Explain reports missing bindings because browser parameter inputs are not part of this increment; updated its help text accordingly.
- Removed completed parameter work from PLAN.md and narrowed NEXT_STEP.md to single-table SQL ORDER BY/LIMIT binding. No scalar tags, grammar, persisted formats, cache/index behavior, or transactional guarantees changed.

### Evidence

- Added 53 focused cases covering every scalar type, signed numeric/temporal extremes, null metadata/three-valued predicates, repeated/case-insensitive/reserved parameter names, duplicate matches, Unicode/NUL/injection-as-data, exact source spans, invalid bindings, no coercion on empty/unreachable branches, temporal instant equality with retained offsets, aliases, inclusive count limits and overflow-enumerator disposal, one-shot immutable snapshots, and Turkish-culture independence.
- One-frame-cache tests verify current-row/reusable plans, no yielded pins, mutation/close exclusion, post-connection-disposal rejection, corrupt-row binding/explain without row reads, and execution-error cleanup. CLI cases verify lossless scalar JSON, parameterized explain, no partial output on binding errors, unchanged storage bytes, and usage failures before directory creation. Existing parser/playground isolation suites remain green; demo Explain now correctly reports missing parameter bindings rather than unsupported-parameter syntax.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 752 tests pass (83 PEG, 117 SQL, 552 database/CLI/docs), without warnings/failures/skips. `git diff --check` is clean.
- Real Release CLI subprocesses from an unrelated temporary directory and a real `mise cli` invocation passed exact int64 boundaries, Unicode/injection-as-data, offset-preserving datetimez, signed duration, SQL null, explain, missing/unused/type/overflow failures, parse-only isolation, and unchanged database SHA-256 hashes. Temporary smoke data was removed.

## SQL ORDER BY and LIMIT binding

### Direction and contract

Dru selected SQL ordering and limits as the next engine increment. Bound them for single-table SELECT without extending grammar, enabling joins, choosing indexes, introducing a top-N rewrite, or changing query execution ownership.

### Completed work and decisions

- Bound unqualified ORDER BY references to output names first, falling back to input columns. Qualified references always resolve against the input and respect table-alias hiding. Non-projected keys work even with a full 64-column output; no hidden projection fields consume output slots. Literal/NULL/parameter output aliases bind to their actual scalar expressions, including constant keys, rather than silently dropping sorts.
- Added `CurioSortExpressionKey` and `CurioQuery.OrderByExpressions` as a small extension to the existing executor. The original column-name OrderBy API delegates to this binding path, with the same SortOperator, stable tie breaker, comparer, scope, and budget implementation. No second sorting engine or public compatibility alias was introduced.
- SQL plans now compose scan → optional filter → optional sort → projection → optional limit. Sorting before projection keeps input keys available and charges full filtered input rows, including unselected values. Defaults are ASC and NULLS LAST independently, including DESC; explicit placement overrides them. Temporal/text/null comparison semantics remain shared with the engine.
- LIMIT accepts unsigned literals or captured non-null int64 parameters in 0..int.MaxValue, with exact range checks and source-spanned errors. A limit parameter counts as used and can also appear in projection/predicates. All names/types/aliases/parameters/budgets bind even for empty inputs and LIMIT zero. Zero skips source/sort/projection execution; positive limits do not prefetch output, but sorting still consumes all filtered input before yielding.
- Preserved two-/three-argument binder APIs and added a four-argument overload with optional sort budget. CLI now accepts --buffer-rows/--buffer-bytes in any order with parameters/explain; both are positive/inclusive and require ORDER BY. Defaults remain 10,000 rows / 16 MiB accounted bytes, not a CLR heap/output-materialization cap. Invalid CLI options fail before opening storage; overflow/read failures make no logical writes or partial JSON.
- Demo Explain uses the same binding and default-budget semantics without executing any query. Its default example now demonstrates filtering, alias-based ordering, and a literal limit; browser parameter inputs remain deferred. Updated SELECT/SQL/query guides, CLI help, README, and agent context. Removed ordering/limits from the forward roadmap and narrowed NEXT_STEP.md to SQL inner/left join binding.

### Evidence

- Added 60 SQL/engine/CLI cases covering stable multi-key order, all direction/null-placement combinations, alias/input collisions and qualified scope, non-projected/full-width outputs, literal/parameter constant keys, identical projected duplicates with distinct lineage, temporal and ordinal order, exact literal/typed LIMIT bounds, null/type/missing/range failures, and source spans even under empty/zero-limit execution.
- One-frame-cache tests prove zero-limit no-read behavior over corrupt rows, no extra unordered-limit prefetch, full ordered-limit input consumption/corruption failure, exact row/accounted-byte budgets charged on full filtered inputs, early-disposal/error cleanup, mutation/close exclusion after buffering, reusable/current-row plans, and post-connection-disposal rejection. CLI tests verify explicit budgets, plan metadata, no partial JSON on overflow, unchanged database bytes, and usage failures before directory creation.
- Updated demo API tests recursively compare ORDER BY/LIMIT plans and columns with the real CLI, verify meaningful name/range diagnostics rather than former unsupported-feature errors, and check the explainable default example. Existing parser/security/isolation and legacy engine sorting suites remain green.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 812 tests pass (83 PEG, 117 SQL, 612 database/CLI/docs), without warnings/failures/skips. `node --check` and `git diff --check` pass.
- Real Release CLI and mise subprocess checks passed qualified/non-projected keys, alias ordering/ties, typed LIMIT, budgets/zero/errors, Explain, semicolon/space paths, and unchanged database SHA-256 hashes. Headless Chrome passed the new default plan, qualified hidden keys, constant aliases, LIMIT zero, exact ORDER BY/range diagnostic focus, parse-only acceptance, missing LIMIT parameters, and mobile overflow checks; a desktop screenshot was inspected. Temporary smoke data/profiles were removed.

## SQL inner/left join binding

### Direction and contract

Dru selected SQL joins as the next engine increment. Bound INNER/JOIN and LEFT/LEFT OUTER forms, including self joins and multiple joins, to the existing executor. No grammar, join algorithm, persistence, optimizer, or mutation behavior was added.

### Completed work and decisions

- Added an explicit `SqlInputColumn` mapping from SQL source name/qualifier/type to executor column paths. Each join prefixes existing paths with left and the new source with right, while SQL aliases remain flat. ON predicates bind to their individual stage before later path changes; no intermediate projections or hidden output slots are needed, and engine join implementation/ownership remains unchanged.
- Source qualifiers are the explicit alias or unaliased table name, with ordinal-ignore-case uniqueness across the statement. Aliases hide original table qualifiers; self joins need distinct aliases. Qualified columns resolve to one source, and bare columns must be unique in the current scope. ON sees only prior sources plus its current right input; WHERE sees all joined sources; neither sees SELECT aliases. ORDER BY retains output-name precedence over otherwise unambiguous inputs.
- Wildcards expand sources in FROM/join order and fields in schema order, retaining canonical bare output names. Duplicate output names—including wildcard overlaps and self-join fields—require explicit distinct projection aliases. Full joined inputs remain capped at 256 columns, independently of the final 64-column projection cap; unused columns are not pruned. The eight-join cap plus all other SELECT operators fits within 21 occurrences under the existing 24-operator engine limit.
- Preserved true-only ON matching, duplicate matches, left-join null padding/nullable metadata, source-ordered contributing lineage (no ID for padded sides), and the distinction between ON and post-join WHERE. No predicates move across left joins, no join reordering occurs, and temporal/null comparisons keep shared engine semantics. Later joins can match via earlier non-padded sources even when another prior source is padded.
- Preserved two-/three-/four-argument Bind APIs and added a five-argument overload for separate sort/per-join-right budgets. A supplied join budget requires JOIN and applies independently to every right buffer. CLI --buffer-rows/--buffer-bytes now require JOIN or ORDER BY and apply independently to every created buffer, not to aggregate memory or output cardinality. Existing default budgets, buffered read ownership, zero-limit no-pull behavior, and no-extra-output prefetch contracts remain intact.
- Added an explainable left-join example/deep link to the docs playground. Demo Explain uses the same binder, shows actual nested-loop plans/right nullability, and never executes SQL or accesses user databases. Updated scope/budget/lineage documentation, README, CLI help, and agent context. Removed joins from the forward roadmap and narrowed NEXT_STEP.md to SQL INSERT binding/execution with honest non-transactional contracts.

### Evidence

- Added 42 focused SQL join cases covering all supported spellings, self joins, mixed/multiple joins, duplicate/null keys, ON-versus-WHERE semantics, null-padded then subsequently matched sources, flat SQL aliases, wildcard expansion/collisions, ambiguous names, duplicate/hidden/forward aliases, exact diagnostic spans under empty/zero-limit execution, typed ON parameters, temporal instant equality, ordering/limits, and full-width/eight-join/pipeline bounds.
- An independent seeded nested-loop reference model matches SQL results and lineage counts across eight two-join inner/left combinations, including parameterized ON filtering and matches through padded versus original sources.
- One-frame-cache tests prove exact inclusive row/accounted-byte right-buffer budgets, independent sort/join budgets, zero-limit no reads over corrupt inputs, empty-left skipping corrupt right, empty-right semantics, read-error/early-disposal cleanup, mutation/close exclusion with no yielded pins, reusable/current-row plans, post-connection-disposal rejection, and unordered LIMIT avoiding later corrupt left rows. CLI tests verify join-only budgets, parameters/order/limit/Explain, no partial JSON on overflow, and byte-for-byte unchanged storage.
- Extended demo API coverage by one example case and changed existing parity coverage to a joined query; recursive plans and result metadata match the real CLI. Previous unsupported-JOIN checks now assert meaningful ambiguity/ON-scope errors instead. Existing parser/security/isolation suites remain green.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 855 tests pass (83 PEG, 117 SQL, 655 database/CLI/docs), without warnings/failures/skips. `node --check` and `git diff --check` pass.
- Real Release CLI and mise subprocess checks passed multi-source padding/lineage, self joins, parameters/order/limit, per-buffer budgets, zero/errors, Explain, semicolon/space paths, and unchanged database SHA-256 hashes. Headless Chrome passed the joined-example deep link, real left nested-loop plans/right-nullable metadata, multi-join zero-limit plans, ambiguity focus, syntax-only Parse, forward ON-scope errors, wildcard/alias collisions, edit cleanup, and mobile overflow checks; a desktop screenshot was inspected. Temporary smoke catalogs/profiles were removed.

## SQL INSERT VALUES binding and execution

### Direction and contract

Dru selected INSERT as the next engine increment. Added an explicit SQL write surface while retaining SELECT-only `sql execute`, syntax-only `sql parse`, and non-executing docs tools. Defined prevalidation, lifetime, and partial-effect reporting rather than implying transactional multi-row behavior.

### Completed work and decisions

- Added `SqlInsertBinder.Bind` returning a captured `SqlInsertCommand`. Target names resolve ordinally ignoring case; implicit targets use schema order and explicit lists reorder values. Omitted nullable fields become NULL; required omissions, duplicate/unknown targets, inconsistent widths, column-reference VALUES expressions, nullability/type errors, and exact int64 overflow fail with source spans before inserts. No defaults/coercion/INSERT SELECT or new grammar was introduced.
- Shared literal/parameter data conversion with SELECT through `SqlValueBinder`, preserving parser independence and existing parameter naming/snapshot/missing/duplicate/unused rules. Every row's full encoded size is checked, not just individual values. Bounds remain 64 rows, 64 columns, 64 supplied parameters, and the existing 4,072-byte persisted record limit.
- Added `CurioTable.ValidateInsert` as the shared non-writing mutation preflight for binding, execution, and existing single-row Insert. It checks connection/read ownership, schema/size, current index dirty markers/registered-file presence, and key limits without heap-row reads or logical mutations. Binding preflights every row; execution repeats the complete preflight before its first insert to detect indexes/ownership changed since binding. Heap integrity, future I/O/rebuild success, isolation, and rollback are not promised.
- Commands are single-use: any Execute invocation consumes them, including preflight/closed-connection failures. Captured records and values are immutable; metadata Explain remains available after completion/disposal. Success returns immutable physical IDs in VALUES order and affected-row count. Explain exposes requested row count, full schema, and a non-transactional failure policy, not VALUES payloads or evidence of execution.
- Added `SqlInsertException` with the acknowledged completed-ID prefix, zero-based failed row index/span, preserved cause, and conservative attempted-row uncertainty. Preflight failures report no inserts attempted; per-row insertion failures stop the tail but may leave the failing row persisted or dirty despite no returned ID. No rollback/retry is attempted. Existing dirty-index repair remains explicit, and callers must reconcile actual data before retrying.
- Added `<directory> sql insert "<INSERT VALUES>" [--param name typed-value]... [--explain]`. INSERT execution failures emit structured effects on stderr before connection cleanup, so dirty writeback or secondary cleanup failures cannot hide the original report; cleanup may append a human-readable error. Binding errors retain ordinary diagnostics; usage/wrong-statement errors fail before directory opening. `sql execute` still rejects INSERT; docs Explain still accepts SELECT only. SQL INSERT Explain validates without Execute.
- Updated INSERT/SQL/table guides, README, CLI help, and agent context. Removed INSERT from the forward roadmap and narrowed NEXT_STEP.md to SQL UPDATE binding/execution. No page/record/catalog/index encodings, existing index-maintenance algorithm, transaction, or recovery guarantees changed.

### Evidence

- Added 41 INSERT cases covering implicit/reordered/omitted targets, every scalar parameter, nullability and exact ranges, immutable captures/IDs, all-row prevalidation/source spans, encoded row/key limits, one-frame exact-maximum rows spanning three pages and close/reopen persistence, inclusive count/width caps, one-shot command lifetime, and repeated Explain with no writes/heap reads.
- Preflight tests verify later-row errors and later oversized indexed keys leave all database bytes unchanged; execution rechecks indexes created/missing/dirty after binding and enforces active-read ownership without starting inserts. Successful inserts rebuild indexes correctly for duplicate/null keys. Controlled tests retain frames with a larger cache only for fault injection: a second heap write failure reports one acknowledged ID and an uncertain dirty row that later flushes; a pinned-index post-heap rebuild failure leaves the attempted row and dirty marker, blocks stale indexed reads, and is repaired explicitly. Tail rows are not attempted, scopes/pins clean up, and failed commands cannot be reused.
- CLI tests verify the explicit write boundary, no-write Explain, typed options/count/Unicode validation before directory creation, no success stdout on execution failure, and structured completed-prefix/uncertainty reporting for a real later corrupt-page failure. Added one docs API case proving INSERT still cannot be explained/executed by the web endpoint; existing SELECT/parse/security suites remain green.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 897 tests pass (83 PEG, 117 SQL, 697 database/CLI/docs), without warnings/failures/skips. `node --check` and `git diff --check` pass.
- Real Release CLI/mise smoke checks from an unrelated temporary directory passed explicit INSERT, no-write Explain hashes, reordered/null-filled rows, int64 extremes, Unicode/injection-as-data, index maintenance, typed temporal insertion, late-row unchanged-storage rejection, and SELECT-only execute with semicolon/space database paths. A real docs listener accepted INSERT parsing, rejected INSERT Explain, exposed no INSERT endpoint, and left user-database hashes unchanged. Temporary smoke data was removed.

## SQL UPDATE binding and execution

### Direction and contract

Dru selected UPDATE as the next engine increment. Added a separate explicit write route, simultaneous original-row assignment semantics, bounded target capture, and whole-batch preflight. Preserved SELECT/INSERT/parse/docs boundaries and non-transactional partial-effect reporting rather than implying rollback or atomic multi-row updates.

### Completed work and decisions

- Added `SqlUpdateBinder.Bind` with static target/assignment/type/null/literal/parameter checks and an immutable parameter snapshot. A synthetic full-row SELECT projection reuses the existing binder/executor for qualified/bare input scope, three-valued WHERE predicates, and original-row RHS evaluation. Assignment targets are unique ignoring case; swaps such as id=score, score=id use original values, and unassigned columns remain unchanged. No arithmetic/functions/joins/UPDATE aliases or new grammar were added.
- Binding and Explain read metadata only, not heap rows or target counts. Execute captures current matching physical IDs and immutable replacements in physical scan order before any write, including rows changed/added after binding. Captured targets are not rescanned after key/predicate changes. Matching no-op rows still count and use the existing Update/index-maintenance path; physical IDs are retained.
- Capture has explicit positive/inclusive row/accounted-byte budgets (default 10,000 rows / 16 MiB). Charges retain replacement records plus one ID per target; originals are evaluated one row at a time rather than retained separately. Parameters/plan/grouping metadata and temporary staged-page/encoding allocations are not an exact CLR heap cap; non-matching scan work is not limited by the matching-row budget. Overflow/nullability/full-row size/read failures abort before writes and dispose the capture cursor.
- Added `CurioTable.ValidateUpdates` to check mutation ownership, unique/live/owned IDs, schemas/sizes, and current index restrictions, then simulate each page's replacements in supplied order on private snapshots. Only one page is staged at a time; no staged page is published. Combined growth is checked across targets, including earlier shrink making room for later growth, without reordering or relocation. The existing single-row Update remains the actual mutation path and still rechecks its own constraints.
- Added single-use `SqlUpdateCommand`, detached metadata `SqlUpdatePlan`, immutable result IDs/counts, and `SqlUpdateException` with capture/preflight/update phase, acknowledged completed IDs, nullable known failing ID, source span, preserved cause, and conservative attempted-row uncertainty. Any Execute invocation consumes the command. Pre-write failures report no update attempted; later write/index errors can leave the failing row persisted/dirty in addition to the acknowledged prefix, with no tail attempts, rollback, or automatic retry. Failed source pulls do not misidentify the last successfully captured row as the failing target.
- Added `<directory> sql update "<UPDATE>"` with typed parameters, capture budget flags, and metadata-only --explain. No-WHERE execution requires --all; --all with a predicate is rejected. WHERE TRUE/broad predicates can still target all rows, so the flag is not a cardinality safety barrier. C# unfiltered commands remain explicitly executable via Execute and expose Unfiltered metadata. CLI errors emit phased effect reports before connection cleanup, with secondary cleanup errors permitted afterward. sql execute/insert still reject UPDATE, and HTTP tools never execute it.
- Updated UPDATE/SQL/table guides, README, CLI help, and agent context. Removed completed UPDATE work from the roadmap and narrowed NEXT_STEP.md to SQL DELETE. No on-disk formats, underlying index algorithm, transactions, concurrency guarantees, or recovery behavior changed.

### Evidence

- Added 53 focused UPDATE cases covering simultaneous swaps, capture-at-execution targets and immutable parameters, key changes without rescanning, all scalar/temporal precision, null/predicate semantics, matched no-op counts, static errors/spans under empty/false predicates, nullable RHS runtime checks, later oversized replacements, 64 assignments, and no-write metadata Explain.
- One-frame tests prove stable IDs across multi-page growing updates and reopen, combined same-page capacity failure before any prefix, shrink/grow order semantics, exact row/accounted-byte budgets, duplicate/foreign/deleted ID preflight, cursor exclusion/release, closed-connection/single-use behavior, and capture corruption before writes. Successful updates maintain indexes; indexes created after binding are checked for every captured target.
- Controlled I/O tests retain custom frames in a larger cache: a later heap write failure reports the acknowledged prefix and known uncertain row, retains a dirty frame through repeated cleanup failure, and can later flush without updating tail targets. A real post-heap index replacement failure leaves the known attempted row changed and dirty marker set, blocks indexed reads, and is repaired explicitly. CLI tests verify --all/write-route guards before directory opening, parameters/budgets, no success stdout on capture failure, and structured zero-effect phase reporting. Added one docs API case rejecting UPDATE Explain/execution.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 951 tests pass (83 PEG, 117 SQL, 751 database/CLI/docs), without warnings/failures/skips. `node --check` and `git diff --check` pass. The reference-link test caught an Outputs anchor renamed during the docs rewrite; restored the stable anchor and reran both full suites successfully.
- Real Release CLI/mise smoke from an unrelated temporary directory passed simultaneous swaps/stable IDs, no-write Explain hashes, unfiltered/SELECT-only guards, capture-budget and same-page preflight rejection, parameter data safety, actual post-heap index failure/uncertain-ID effects and repair, and semicolon/space database paths. A real docs listener accepted UPDATE parsing, rejected UPDATE Explain, exposed no UPDATE execution endpoint, rendered the corrected Outputs anchor, and preserved user-database hashes. Temporary smoke data was removed.

## SQL DELETE binding and execution

### Direction and contract

Dru selected DELETE as the next engine increment. Added a separate explicit write route, bounded ID capture, whole-batch non-writing preflight, and conservative non-transactional effects reporting. Kept SELECT-only sql execute, the INSERT/UPDATE surfaces, syntax-only parsing, and non-executing docs boundaries unchanged.

### Completed work and decisions

- Added `SqlDeleteBinder.Bind` using the existing SELECT binder/executor for table/qualified/bare column resolution, typed immutable parameters, exact literals, and three-valued WHERE predicates. The source projects a constant internal marker solely to carry lineage IDs; original rows are still decoded/validated transiently, but only IDs are retained. Bind/Explain read metadata, not target rows or counts; targets are captured from current rows at Execute rather than binding.
- Added single-use `SqlDeleteCommand`, detached `SqlDeletePlan`, immutable result IDs/counts, and capture/preflight/delete-phase `SqlDeleteException`. Any Execute invocation consumes the command, including empty/capture/preflight/closed-connection outcomes. Failures preserve the acknowledged prefix, nullable known failing ID, statement span, cause, and conservative attempted-row uncertainty; failed source pulls do not falsely identify a prior captured row. No tail delete, rollback, automatic retry, transaction snapshot, or power-loss guarantee is implied.
- Capture uses positive/inclusive row/accounted-byte limits (default 10,000 IDs / 16 MiB), with a documented 88-byte accounted charge per retained target independent of payload size. Overflow aborts before deletion; no spilling or silent truncation occurs. Transient row decoding, parameters/plans/grouping metadata, buffer frames, and a staged page remain outside this non-heap-cap budget; non-matching scan work is not bounded by the matching-ID cap.
- Added `CurioTable.ValidateDeletes` for connection/mutation ownership, unique/live/owned IDs, current index restrictions, and supplied-order deletion on private per-page snapshots after capture cursor disposal. One page is staged at a time and none is published. Empty targets still check ownership/index health. The existing single-row Delete remains the actual tombstone/compaction/write/flush/index-rebuild path and rechecks its own mutation.
- Successful deletion preserves survivor IDs, leaves persistent tombstones, and does not drop tables/files/pages, renumber slots, or reuse deleted slot IDs. Duplicate data matches remain distinct physical targets. A failed attempted delete can already be persisted/tombstoned or dirty for later cleanup/Flush, and index failures retain explicit fail-closed repair semantics. Acknowledged IDs are not an exact final-effect count or recovery certificate.
- Added `<directory> sql delete "<DELETE>"` with typed parameters, ID-capture budget flags, metadata-only --explain, and absent-WHERE --all opt-in consistent with UPDATE. --all with a predicate is rejected; WHERE TRUE/broad predicates can still select all rows without that flag. CLI phased effects are emitted before connection cleanup, with secondary cleanup errors permitted afterward. Docs continue to reject mutation Explain/HTTP execution.
- Updated DELETE/SQL/table guides, README, CLI help, and agent context. Removed DELETE from the forward roadmap and narrowed NEXT_STEP.md to SQL CREATE TABLE binding/execution, keeping DROP ownership/invalidation later. No parser, binary format, underlying deletion/index algorithm, concurrency policy, transaction, or recovery behavior changed.

### Evidence

- Added 47 focused DELETE cases covering duplicate/null matches, three-valued predicates, exact int64/temporal/text/null parameters, static errors/spans under empty/short-circuited execution, captured parameters with current-row target selection, stale tombstone skipping, immutable IDs, single-use lifetime, and metadata-only Explain.
- One-frame tests prove multi-page large-payload deletion within an ID-only budget, exact row/88-byte bounds and no-write overflow, persistent tombstones and slot non-reuse after reopen, retained heap length, duplicate/foreign/missing/deleted-ID preflight without publication, active-read exclusion/release, empty-target health checks, corruption before any delete prefix, and correct nullable failed-ID reporting. Index maintenance covers duplicate/null keys, empty trees, indexes created/missing after binding, and explicit repair.
- Controlled I/O tests retain a custom heap frame in a larger cache: a later write failure reports the acknowledged prefix/known uncertain ID, keeps dirty tombstones through repeated cleanup failure, and later flushes without deleting tail targets. A real post-heap index replacement failure leaves the known uncertain row deleted and dirty marker set until repair. CLI tests verify --all/route guards before directory creation, parameters/budgets, no success stdout on capture failure, and structured zero-effect diagnostics. Existing parser/security/HTTP mutation-isolation suites remain green.
- `dotnet test --no-restore` and `dotnet test --no-restore -c Release`: all 998 tests pass (83 PEG, 117 SQL, 798 database/CLI/docs), without warnings/failures/skips. `node --check` and `git diff --check` pass.
- Real Release CLI/mise smoke from an unrelated temporary directory passed duplicate-match deletes, stable survivor IDs, tombstones/non-reused slots, retained heap size, --all/SELECT-only guards, exact ID budgets/no-write overflow, no-write Explain hashes, index maintenance, and actual post-heap delete failure/known uncertainty plus repair with semicolon/space database paths. A real docs listener rendered DELETE reference anchors, accepted DELETE parsing, rejected DELETE Explain, exposed no DELETE execution endpoint, and preserved user-database hashes. Temporary smoke data was removed.

## SQL CREATE TABLE binding and execution

### Direction and contract

Dru selected CREATE TABLE as the next SQL increment. Added a narrowly explicit DDL write route over the existing catalog/table API, settled SQL nullability and conditional no-op policy, and preserved parser independence, SELECT-only sql execute, HTTP isolation, and honest non-transactional multi-file failure reporting.

### Completed work and decisions

- Added SqlCreateTableBinder, single-use SqlCreateTableCommand, detached SqlCreateTablePlan, actual-definition SqlCreateTableResult, and phased SqlCreateTableException. Supported types map explicitly to engine column types rather than sharing enum numbers. SQL omitted nullability means nullable; explicit NULL/NOT NULL remain nullable/required. The parser retains all three AST states; low-level CurioColumn/table-create defaults stay NOT NULL.
- Validate complete requested declarations even for IF NOT EXISTS: ordered names/types/nullability, duplicate names ignoring case, 1..64 columns, existing ASCII identifier rules, and the 4,072-byte encoded catalog-record bound. Invalid declarations never become successful conditional no-ops. Duplicate/existing names and manually constructed invalid nodes retain appropriate source spans; whole-schema/storage/ownership errors use statement spans.
- Added CurioCatalog.ValidateCreateTable as the non-creating engine preflight shared with CreateTable. Checks connection/read ownership, schema encoding, catalog integrity/existence policy, candidate ID overflow and known path collisions without creating or reserving anything. IF NOT EXISTS returns an existing definition after checking that its heap opens without recreation; it does not inspect heap rows/index integrity or assert schema compatibility.
- Valid IF NOT EXISTS leaves existing schema/data/indexes/spelling/IDs unchanged and returns the actual definition, even if the requested valid schema differs. Plan.Schema remains the requested schema and ExistingTableId is bind-time historical metadata. Execute rechecks current existence/IDs; differently named commands bound against an empty catalog get successive IDs, and same-name conflicts/no-ops are resolved against execution-time state.
- Any Execute invocation consumes the command, including no-op/preflight/closed-connection failures. Explain survives disposal and never reserves IDs, creates tables/catalogs/heaps, or reads heap rows. Bind/preflight exclude active managed read cursors, including no-op requests; connection ownership remains with the caller.
- Retained the existing lazy catalog bootstrap/flush → exclusive numeric-ID empty heap creation → catalog-definition page write/flush sequence. No formats, atomic publication, transactions, rollback, auto-cleanup, auto-retry, concurrency behavior, or recovery layer were introduced. Catalog/heap creation can leave empty/root-only catalogs, orphan heaps, extra pages, or unacknowledged persisted/dirty definitions; later cleanup/Flush may publish dirty metadata. Known collisions are never truncated. Existing collision exception type remains IOException.
- Failures report preflight/create phase, requested table, nullable diagnostic CandidateTableId, statement span, preserved cause and conservative DatabaseMayHaveChanged. Preflight reports no CreateTable call attempted; after entry into creation uncertainty is true even if the specific failure preceded a write. Candidate identity is not proof of a reserved/published definition or recovery. Reconcile real catalog/file/cache state before deliberate rebinding.
- Added explicit <directory> sql create "<CREATE TABLE>" [--explain], without parameter/all/buffer options or broader execute semantics. CLI creation failures emit structured effects before connection cleanup, with no success stdout and possible secondary cleanup errors afterward. Syntax/usage/wrong-statement errors fail before storage opens. Docs remain Parse/SELECT Explain only; CREATE is rejected by web Explain and has no HTTP execution endpoint.
- Updated CREATE/SQL/table guides, README, CLI help, and agent context. Removed completed CREATE from PLAN.md and narrowed NEXT_STEP.md to DROP TABLE ownership/catalog/cache/handle invalidation, explicitly deferring ID non-reuse/removal policy until that task.

### Evidence

- Added 46 focused CREATE cases covering every type spelling, all nullability forms, unchanged low-level defaults, immutable/detached plans, no-write/no-bootstrap Explain, no ID reservation, current-state conditional/conflict resolution, actual existing-schema no-ops, duplicate/name/type/nullability/count spans, and wrong-statement boundaries.
- One-frame tests prove exact 4,072-byte/64-column schemas append a second catalog page, nullable rows and schema metadata survive reopen, one-byte oversized declarations fail before bootstrap and even for existing conditional targets, monotonic execution-time IDs, and no wrap at uint.MaxValue while a valid no-op still succeeds.
- Ownership/file tests cover active-read exclusion/release, consumed failed commands, missing heaps, missing/empty/corrupt catalogs after binding, file/directory candidate collisions without truncation, and no integrity/repair claim for corrupt heap rows/dirty indexes on a metadata no-op. DML/index interoperability covers exact int64/temporal/Unicode values with SQL-created schemas across reopen.
- Controlled cache-source tests preserve a catalog frame in a larger cache: failed catalog writes leave an empty heap and dirty unacknowledged definition while disk metadata is unchanged; deliberate later Flush persists it. A deterministic post-bootstrap collision leaves only the root catalog and reports the known candidate with conservative uncertainty. No automatic retry/rollback occurs; manual reconciliation is explicit.
- Full Debug and Release suites pass: 1,044 tests (83 PEG, 117 SQL, 844 database/CLI/docs), without warnings/failures/skips. Existing docs/security/parser/SELECT/DML tests remain green. git diff --check and JavaScript syntax checks pass. During implementation, existing orphan-collision coverage caught an exception-type regression (restored IOException), and initial new test assertions were corrected for exclusive primary-file ownership and the actual two-byte text-length encoding before final verification.
- Real Release CLI/mise smoke from an unrelated temporary directory passed non-creating Explain/hashes, SQL nullable defaults, created/existing actual definitions, byte-unchanged duplicate/oversize rejection, temporal/int64/Unicode DML and index interoperability, a maximal 64-column definition on a second catalog page, SELECT-only/DDL route guards before directory creation, and semicolon/space database paths. A real docs listener rendered CREATE reference anchors, accepted syntax parsing, rejected CREATE Explain, exposed no creation endpoint, and preserved user-database hashes. Temporary smoke data was removed.

## SQL DROP TABLE, owned-file removal, and catalog retirement

### Direction and contract

Dru selected DROP TABLE as the next engine increment. Defined catalog compatibility/ID lifetime, managed-handle invalidation, cache/file ownership, and partial-effect reporting before adding the destructive SQL surface. Preserved all prior uncommitted work and parser/docs isolation.

### Completed work and decisions

- Added CurioCatalog.ValidateDropTable/DropTable, immutable owned-identity/file plans/results, and CurioDropTableException. Preflight excludes active readers and requires the entire connection cache clean/unpinned before metadata reads; it never flushes/discards prior dirty state to enable DROP. Catalogs, registered heap/tree files, and an existing dirty marker must be regular non-symlink files. Missing owned files are not waived by IF EXISTS. Names never become paths, and no recursive/glob/orphan cleanup is performed.
- Added explicit retirement-aware catalog version 2 while retaining version-1 creation defaults and readers. Before retirement, each affected catalog root upgrades/flushed 1→2; older readers fail closed. Complete definitions remain in their original slots with only the first signed int64 ID negated. This preserves encoded lengths, schemas, and absolute consumed IDs without introducing page/slot tombstones. Zero/out-of-range IDs, duplicate absolute IDs, negative IDs under version 1, and unknown root versions fail closed. Page version 2 and typed-record version 1 are unchanged.
- Live metadata lists omit retirees and require unique live names; table/index allocation uses max absolute ID over all live/retired definitions, preserving non-reuse across reopen, highest/all-object removal, name reuse, and uint.MaxValue exhaustion. Retired index references are historical rather than requiring a still-live table. No catalog vacuum or history removal is implemented. CurioCatalog.FormatVersion remains the version-1 creation default; MaxFormatVersion is 2, StoredFormatVersion reports the persisted root, and CLI catalog now reports that actual nullable version.
- DROP quarantines the target ID on the current connection before its first metadata attempt, retires index definitions before table definitions, then rechecks/invalidate-clean/unlinks registered trees in ID order, heap, and an existing dirty marker. Catalog/primary files and unrelated/unregistered files remain. Cache invalidation prevents successfully deleted files from being resurrected by later Flush/disposal. Heap rows/tree nodes are not scanned or rebuilt; dirty markers/corrupt contents do not prevent coherent registered-object removal.
- Added connection-lifetime table-ID rejection to table operations, including deferred empty scans, plus index/query validation. Stale table/index handles, deferred scans, bound SELECT (including LIMIT zero), and INSERT/UPDATE/DELETE commands cannot operate after DROP or reach a same-name replacement. Detached schema/plan/data snapshots remain inspectable. Even an uncertain attempted metadata failure quarantines handles until deliberate reconciliation/reopen; reopening itself is not repair.
- Added SqlDropTableBinder/SqlDropTableCommand, detached SqlDropTablePlan, and phased SqlDropTableException. Commands bind identity, recheck it at Execute, recollect current registered indexes, and refuse new same-name objects (including appearance after an absent IF EXISTS binding). Gone-original IF EXISTS requests are no-ops, never orphan cleanup. Direct engine DropTable operates on current name state; the SQL command adds identity protection. Any Execute invocation consumes the command, including no-op/preflight/closed-connection failures.
- Failures report preflight/index-metadata/table-metadata/unlink phase, table identity, acknowledged deleted-file prefix, failed filename, source span/cause, and conservative DatabaseMayHaveChanged. Preflight failures make no DROP attempt/quarantine; attempted failures can leave root upgrades, partial/persisted/dirty retirements and leftover files, with later cleanup/Flush publishing dirty metadata. The first error stops the tail. There is no exact metadata-prefix claim, rollback, automatic retry/cleanup, atomic multi-file removal, WAL/recovery, secure erasure, or crash/power-loss guarantee.
- Added explicit <directory> sql drop "<DROP TABLE>" [--explain], without broadening SELECT-only sql execute or adding param/all/buffer/CASCADE options. CLI attempted errors report structured effects before connection cleanup, without success stdout; secondary cleanup errors may append afterward. Parse/docs continue to reject mutation Explain/execution and expose no DROP endpoint.
- Updated DROP/SQL/table/index/format references, README, CLI help, and agent context. Removed DROP from the forward roadmap and narrowed NEXT_STEP.md to read-only catalog/file ownership diagnostics for deliberate inspection of non-transactional leftovers, not automatic repair.

### Evidence

- Added 44 focused DROP cases covering owned index/heap/marker deletion, unrelated/orphan preservation, no-write metadata Explain, IF EXISTS no-bootstrap/no-op semantics, immutable effects, single-use commands, exact binding spans, hand-built name rejection, and syntax/usage/SELECT-only guards before directory creation.
- One-frame/reopen tests cover version-1→2 root upgrade, same-name/new-ID replacements, highest/all-retired table/index allocation history, no wrap after a retired uint.MaxValue table, multiple catalog pages, 110 index definitions across pages, and current indexes added after binding. Version-1 negative IDs and unknown versions fail closed. CLI catalog reports actual version 2 after DROP.
- Handle tests prove old table/index/deferred scan/zero-limit query/bound DML operations cannot read/write replacements. Ownership tests reject active readers, pinned/dirty cache without writeback/discard, missing registered files/catalogs, and directory/symlink substitutions without changing external sentinel files. Corrupt heap/tree contents remain droppable without scans; valid dirty markers are removed only with their owned table.
- Controlled metadata-source failures preserve a larger cache for injection: index/table retirement writes can remain dirty, stop all unlinks, quarantine handles and publish on a deliberate later Flush/reopen. A deterministic later unlink failure reports the acknowledged first-tree deletion, preserves the remaining tree/heap/marker tail, and never resurrects a deleted file; subsequent IF EXISTS absence remains non-cleaning. No auto-retry/rollback occurs.
- Full Debug and Release suites pass: 1,088 tests (83 PEG, 117 SQL, 888 database/CLI/docs), without warnings/failures/skips. Existing parser/security/HTTP/SELECT/DML/CREATE/organization suites remain green. JavaScript syntax and git diff --check pass. Initial focused checks corrected one nullable test annotation and increased the multi-page index fixture to the actual 110-definition size before final verification.
- Real Release CLI/mise smoke from an unrelated temporary directory passed unchanged Explain hashes, root upgrade/actual CLI version, registered-only tree/heap/marker deletion, unrelated/orphan preservation, IF EXISTS no-op/no-bootstrap, table/index ID non-reuse across subprocess reopen/all-dropped catalogs, missing-file/symlink preflight, route guards before directory creation, and semicolon/space paths. A real docs listener rendered DROP anchors, accepted syntax parsing, rejected DROP Explain, exposed no DROP endpoint, and preserved user-database hashes. Temporary smoke data was removed.

## Read-only catalog/file ownership audit

### Direction and contract

Dru approved the ownership diagnostics increment. Added a non-creating, strictly observational API/CLI to inspect catalog history and non-transactional file leftovers without guessing repairs. Preserved all prior uncommitted work and mutation/parser/docs boundaries.

### Completed work and decisions

- Added CurioOwnershipAudit.Inspect(existingDirectory, budget), immutable CurioOwnershipReport/catalog/table/index/file/issue observations, and CurioAuditBudget. Standalone inspection requires an existing physical directory and regular non-symlink primary.dat, acquiring an existing read-only exclusive primary stream without constructing a connection or creating directories/files. Root/ancestor links are rejected; callers must use a physical path, including macOS filesystem aliases.
- Added connection.AuditOwnership for caller-owned connections. It checks liveness, no active readers, and an entirely clean/unpinned cache before independent disk inspection, without cache hits/misses, eviction, flushing, clearing, or caller disposal. Shared clean-ownership validation now names the operation in its diagnostic. Quarantined DROP IDs are reported but never cleared; a successful prior DROP also leaves old IDs quarantined on that connection. Closing/reopening or explicitly flushing prior effects remains the caller's separate decision, not recovery.
- Catalogs are opened only with read-only FileMode.Open streams, never CurioFile.Open or buffered mutation/writeback paths. Version-1/2 roots and complete live/retired definitions are decoded independently. Shared pure table and newly extracted index definition validation retain shape/name/type/nullability/ID guards without requiring live heap access. Normal index-catalog behavior remains unchanged.
- Complete present catalogs report exact maximum absolute consumed IDs, including all-retired histories; absent/incomplete catalogs report null high-water. Partial validated prefixes remain visible but never certify file ownership/absence. Corrupt/unavailable/limited metadata does not block independent inspection of the other catalog. Live index references are checked only against trusted present table metadata; missing/incomplete schemas yield unverified references, not invented ownership.
- Immediate directory entries are enumerated without recursion. Canonical numeric heap/tree/marker and build-temp names are recognized; owned-looking links/directories are reported, never followed. Unrecognized names are not opened/stat'ed; noncanonical owned-looking names receive explicit warnings. Heap/tree/marker/build/unrelated contents are never read. File framing is checked by length only, so aligned corrupt heap/tree contents can have no findings; FullIntegrityChecked is always false.
- File ownership distinguishes metadata/live/retired/unregistered/unknown/unclassified. A complete present catalog can identify registered/retired/unregistered IDs; absent/corrupt/incomplete metadata preserves unknown ownership/history. Missing live files are concluded only with complete inventory/relevant metadata, and absent retired files are expected. Retired/unregistered leftovers, dirty markers and temporary builds are findings, never safe-delete/repair certificates. No schema inference, registration, rebuild, migration, retirement, unlink, or automatic cleanup occurs.
- Inclusive positive-int32 work defaults are 4,096 directory entries, 256 total catalog pages and 10,000 non-root definition attempts across both catalogs. Exact limits succeed; overflow exposes incomplete/unknown state and suppresses unseen-absence claims rather than truncating silently. Definition budget checks precede decoding non-root records. A single extra directory name may detect overflow without stat/retention. Limits are not CLR heap caps, elapsed-time/I/O deadlines, or protection from external hostile filesystem races/special devices; filesystem access timestamps are outside the database-content no-change guarantee.
- Added <existing-directory> audit with --max-files/--max-pages/--max-definitions before the normal connection-bootstrap route. Exit 0 requires complete/no-findings; exit 1 with JSON reports findings/incomplete inspection, while initial ownership/open failures use stderr/no report. Usage/limit errors return 2 before opening storage. There are no repair/all/SQL/HTTP execution additions.
- Added AUDIT.md and static /audit documentation/navigation/resource, with API/CLI/defaults, ownership/uncertainty, no-full-integrity and physical-path caveats. Updated README/table/index/DDL guides and agent context. Removed ownership audit from the roadmap and narrowed NEXT_STEP.md to bounded read-only heap integrity validation, keeping index consistency/repair/WAL/recovery later.

### Evidence

- Added 41 focused audit cases proving primary-only non-bootstrap behavior, exclusive standalone ownership, immutable live/retired/history reports, exact high-water and same-name replacements, mixed catalog versions and multiple pages, independent corruption handling, partial duplicate prefixes, invalid references, null high-water/unknown ownership after metadata loss, and noncanonical-name warnings.
- Byte-unchanged tests cover missing registered files, retired/unregistered leftovers, dirty markers/build temporaries, owned directories/symlinks and external sentinel preservation, unrecognized entries without traversal, malformed/misaligned/empty/version/negative-ID metadata, and explicit aligned heap/tree corruption with no full-integrity claim. Exact directory/page/definition bounds and overflow produce incomplete observations without false missing/orphan certification.
- One-frame tests show unchanged cache counters; active readers/pinned/dirty frames reject inspection without flushing/discarding or changing caller scopes. A real controlled failed DROP leaves dirty unacknowledged retirement: audit rejects it without retrying writeback, then after explicit caller Flush reports retired heap/tree leftovers and quarantine without clearing state. Missing directory/primary and root/ancestor/primary links never bootstrap/traverse. CLI tests verify locking, JSON findings/limits, non-creating failures and usage guards.
- Full Debug and Release suites pass: 1,129 tests (83 PEG, 117 SQL, 929 database/CLI/docs), without warnings/failures/skips. Existing parser/SQL/DML/DDL/organization/security/docs suites remain green. git diff --check and JavaScript syntax checks pass.
- Real Release CLI/mise smoke from an unrelated physical temporary directory passed clean ownership JSON, byte/mode preservation even with database files chmod 0400, exact version/history, missing-path/usage non-creation, work limits/unknown high-water, unregistered/retired/dirty/temp/symlink findings without cleanup, and the explicit no-heap/tree-integrity claim. Semicolon/space paths worked. A real docs listener rendered the static audit reference, exposed no audit API, and preserved database hashes. Temporary smoke data was removed.

## Delegated sequence: heap validation, incremental indexes, bounded transactions

### Direction and scope

Dru explicitly authorized proceeding through heap integrity, incremental index maintenance, and durability/transactions without routine pauses while he slept. Implemented and verified the first concrete scope of each in sequence. This entry does **not** claim all advanced index extensions, page-level WAL/checkpoints, preparation-crash cleanup, or power-loss certification are complete. Remaining durability hardening is the single next task, not a hidden success claim. All earlier uncommitted work was preserved.

### Read-only heap validation

- Added CurioHeapIntegrity.Inspect, connection.CheckHeap, immutable budgets/issues/reports, and non-creating check-heap CLI. A shared read-only ownership lease remains held through metadata binding and heap scanning; connected inspection retains clean/unpinned/no-reader preconditions and bypasses cache I/O/writeback.
- Require trusted complete live table metadata and a regular canonical heap; never infer schemas from retired/unregistered/missing/corrupt metadata. Validate existing page headers, compacted slot-directory bounds/tombstones, typed records, field types/counts/nullability and scalar encodings without index traversal or repair. Page-level corruption reports exact file/page and skips to the next page; record/schema errors report file/page/slot and continue within bounds. No row payloads are returned.
- Positive inclusive limits cover pages, all slots including tombstones, page bytes, and retained issues. Complete means the requested scan finished, not data validity; limit/unavailable/I/O failures remain incomplete. Nested ownership findings remain visible and IndexConsistencyChecked is always false. Read-only diagnostics still never bootstrap or recover a journal.
- Added nine cases covering empty/multi-page/tombstone heaps, one-frame cache/byte preservation, exact work bounds/issue cap, header/slot/record/schema corruption locations and continuation, all scalar/temporal types/nullability, retired/unknown targets and existing-only CLI behavior. Added HEAP-CHECK.md and static documentation route.

### Incremental B+ tree maintenance

- Replaced ordinary whole-table rebuild maintenance with physical-ID/key deltas for insert/update/delete and NULL transitions. Capture original rows before heap replacement/deletion. Unchanged semantic keys do not rewrite trees, while registered descriptors still must open/validate. Explicit create/rebuild remains the bulk-build repair path; dirty markers still surround heap/index publication and fail closed after uncertainty.
- Local node writes implement byte-balanced leaf/ancestor splits, separator propagation, sibling redistribution/merge, root growth and unary-root collapse. Variable-sized replacement minima can grow an ancestor even during deletion, so deletion-induced overflow also splits/propagates. Empty trees retain a root leaf; merged/superseded pages remain unreferenced with no free-list/reuse/truncation.
- Descriptor version 2 preserves node/entry layouts but permits append-generated children after older parents and non-monotonic physical leaf links. Legacy version-1 spatial constraints remain enforced; v2 uses pointer bounds, unique child checks, bounded levels and visited-node cycle rejection. Older binaries reject v2 descriptors. Page/record versions are unchanged.
- This is incremental **write** maintenance, not a promised O(log N) read implementation: scalar-only separators require duplicate-run scans and ancestry discovery can read many nodes via bounded-height DFS. Stronger occupancy proofs, path optimization, free-page reuse, uniqueness/composites/overflow and external-sort construction remain forward work.
- Added seven cases: five seeded reference-model mutation streams (fixed/variable-size duplicate/null keys, thousands of insert/update/delete operations, capacity preflight and reopen), repeated multi-level split/merge/root-shrink to empty, unchanged-key byte identity and local changed-page bounds. Existing index/DML/partial-failure/repair tests remain green. A legacy post-heap failure fixture required retaining descriptor validation even when an indexed key is unchanged; capacity failures in random fixtures are now preflighted rather than misclassified as index failures.

### Bounded explicit transactions and redo

- Added CurioConnection.BeginTransaction/CurioTransaction with an isolated transaction.Connection. Parent operations are blocked while it owns a stable private working copy; raw primary mutation, nested transactions and concurrent operations are unsupported. Begin requires clean ownership/cache/read state. Copy only canonical managed catalog/table/index/marker files, never primary raw data or unrelated live-root paths. Defaults/hard bounds are 1,024 managed names and 64 MiB total images, not a CLR heap cap.
- Rollback/dispose before decision abandons only private dirty cache/files and leaves live bytes/original handles intact. Uncommitted IDs must be discarded after rollback and may be reused; committed retirement history is preserved. Commit verifies coherent working ownership, buffers after-images/deletions, disposes work, then publishes through explicit big-endian whole-file redo framing with SHA-256 and commit footer. Journals/workspaces contain plaintext data and are not secret-safe artifacts.
- Force transaction.prepare bytes with Flush(true), then atomically rename to transaction.redo as the commit decision **before** rewriting/deleting live files. Force after-images, clean only the identified private workspace, remove the decision file, release the parent gate and invalidate old table/query generations. A recorded decision cannot be rolled back. Post-decision errors block the parent until close/reopen; acknowledged commit results are not printed early.
- Normal Open now acquires primary ownership and replays a complete valid redo idempotently before catalog/cache access, including repairing torn live after-images. Failed replay retains the journal and releases ownership for deliberate retry; corrupt/unsupported/torn journals fail closed without guessing. A complete valid preparation with no rename is aborted without live publication. Torn preparations/unidentifiable pre-prepare orphan workspaces remain a documented manual/hardening gap. Read-only audit/check-heap report journals/workspaces without decoding/recovering them.
- Added explicit sql transaction batch routing (1..64 parsed write statements, no SELECT/parameter surface, trailing --all for unfiltered UPDATE/DELETE), commit-only buffered stdout and structured rollback/recovery-required failure diagnostics. Ordinary routes remain non-transactional. C# transactional reads use the workspace connection. Added TRANSACTIONS.md with exact journal layout, isolation/lifetime, force/decision ordering, open-time effects, limits and recovery caveats.
- Added 12 cases proving isolated DML/DDL commit, byte-unchanged rollback/dispose, parent/workspace/old-query lifetime, committed ID retirement/file deletion, limits before decision, reader exclusion, batch rollback, blocked live publication, repeated failed recovery then replay of a torn heap, corrupt-journal fail-closed behavior, unrenamed complete preparation abort, dirty-marker refusal, and an actual publisher subprocess killed after its redo decision followed by recovery on reopen. These tests do **not** constitute power-cut certification.

### Remaining durability scope — explicitly not done

Whole-file redo is a first bounded transaction implementation, not page-level physiological WAL/LSNs/checkpoints, nested/savepoint/MVCC/lock-manager behavior, implicit autocommit, complete interrupted-preparation cleanup, portable directory-fsync ordering, or certified power-loss safety. File forcing alone cannot certify durability of renames/unlinks across power loss. PLAN.md retains that work; NEXT_STEP.md narrows the next task to preparation/recovery hardening and failure/force-boundary proofs. No statement of completion should erase these limits.

### Verification evidence

- Full Debug and Release suites pass: **1,157 tests** (83 PEG, 117 SQL, 957 database/CLI/docs), without warnings/failures/skips. The 28 new cases include randomized/variable-size index reference streams and real process-kill/restart recovery. Existing parsing, SQL, mutation failures, ownership audits, docs/security and source organization suites remain green. git diff --check and JavaScript syntax checks pass.
- Real Release/mise smoke from an unrelated physical temporary directory passed non-writing heap validation/limits/corruption locations, descriptor-v2 incremental index lookup maintenance, explicit committed DML/DDL, byte-unchanged batch rollback, committed retired-ID/file effects, no successful-transaction journal/workspace leftovers, existing-only/unfiltered route guards and semicolon/space paths. A real docs listener rendered heap/transaction references, exposed no data endpoints, preserved database hashes and displayed power-loss limitations. Temporary smoke data was removed.

## Transaction preparation ownership and recovery hardening

### Direction and contract

Dru approved the next preparation/recovery hardening task. Closed the identifiable-workspace/torn-preparation process-crash gap without guessing orphan ownership, preserved primary errors across secondary cleanup failures, and documented the platform directory-force design without claiming those barriers are implemented. Existing page-level WAL/checkpoint and power-loss limitations remain explicit. Earlier uncommitted work was preserved.

### Completed work and decisions

- Added a fixed 97-byte ownership record: CURINT01, the 49-byte ASCII transaction-work GUID name, SHA-256 of the 57-byte payload, and OWNED001. CreateNew transaction.claim is drained/forced, then atomically renamed to transaction.intent before workspace creation or any copying. File forcing and name publication remain process-crash guarantees, not directory-fsync/power-loss certification.
- Recovery validates exact owner framing/version/checksum/name. A complete unused claim can be removed only if its workspace is absent; empty/partial/corrupt claims and unexpected existing workspaces fail closed. A valid published intent with no redo authorizes aborting its known workspace and optional prepare even when prepare bytes are empty/torn/corrupt, without decoding or inventing journal payloads. Unknown directories are never claimed from their names. Legacy no-intent transactions retain complete-journal abort/redo semantics; torn legacy preparation still fails closed.
- Redo remains the authoritative decision. Matching owners/control combinations are validated, and conflicting claim/intent, redo/prepare or mismatched ownership fail before publication. Recovery validates cleanup paths before live replay. Abort removes prepare/intent only after private cleanup; commit/recovery removes intent before deleting redo last. Partial cleanup and recovery can repeatedly exit/retry with a missing or partially removed workspace.
- Replaced recursive private-directory cleanup with bounded shallow validation followed by individual unlinks and empty-directory removal. Only regular primary/managed files and known build-temporary names are allowed; unknown files, directories and links remain untouched and block cleanup. Read-only audit reports claim/intent state without reading payloads or recovering anything.
- Begin/copy/commit failures retain the primary InnerException and optional distinct CleanupFailure. Failed pre-decision abort cleanup now sets RecoveryRequired and fences the parent instead of releasing a usable live-data connection. Rollback rejects caller readers/leases while work is still retryable, then treats later cleanup errors as recoverable owned state. Parent Dispose cleanup failure retains primary ownership until the caller corrects/releases resources and retries close; reopening performs the known abort. CLI handles constructor failures and preserves statement/commit errors when rollback cleanup also fails, exposing phase/primary/cleanup/decision/recovery fields without falsely claiming completed rollback.
- Added internal AsyncLocal persistence-boundary observations with no production CLI/environment fault flag, plus a separate test-only ACM.Curio.CrashProbe executable. Its deterministic process exit skips managed finally/Dispose, allowing filesystem-state assertions at claim/write/force/rename, copy, prepare, decision, cache fence, live truncate/write/force/delete, workspace cleanup and authority removal. Direct BCL I/O remains the production path; no transaction storage abstraction or extra production package was introduced.
- Added DURABILITY.md and static /durability reference, documenting the owner state table, cleanup/lifetime/errors, compatibility/no-downgrade rule and required-but-unimplemented directory barriers. Updated transaction/audit/format/filesystem/README/agent guidance. NEXT_STEP.md now narrows forward work to supported-platform directory force adapters and ordering/failure evidence; PLAN.md retains page-level WAL/LSNs/checkpoints and power-loss certification as future work.

### Evidence

- Added 91 focused hardening cases. Real child exits cover every exposed persistence state, abort/replay outcomes, repeated recovery deaths, interrupted aborted cleanup and restart idempotence; pre-decision exits preserve live bytes. A valid owner safely handles multiple truncated preparations; unidentifiable claims remain fail-closed with no workspace creation.
- Returned I/O failures at the same boundaries preserve the exact original exception and correct decision/fencing state. Separate primary-plus-cleanup tests cover begin copy, prepare failure, CLI statement rollback, CLI constructor reporting and parent Dispose retry. Unknown workspace files/directories/links are retained before both abort cleanup and decided replay; checksummed traversal/absolute/primary/duplicate/misaligned journal targets, corrupt/unsupported/mismatched ownership, conflicting controls, linked control files and unowned orphan directories fail closed before new live writes. Complete legacy owner-less prepare/redo recovery is explicitly regression-tested.
- The first process-exit run exposed a real distinction between buffered writes and filesystem-visible writes at the complete-claim boundary. Added an explicit managed-buffer drain before that observation, leaving the disk-force boundary separate; partial claims still remain unidentifiable, with no workspace permitted. Removed a duplicate primary-constructor exception capture warning before final checks.
- Full Debug and Release suites pass: **1,248 tests** (83 PEG, 117 SQL, 1,048 database/CLI/docs), with no warnings/failures/skips. Existing DML/DDL/index/transaction, heap/audit, organization and docs/security suites remain green. git diff --check and JavaScript syntax checks pass.
- Real Release/probe/mise smoke from an unrelated physical temporary directory passed exact owner length/checksum, actual pre-/post-decision process exits, unchanged data/control hashes under read-only audit/heap checks, unknown private-entry preservation, safe known torn-prepare abort, authoritative DML/DDL/index replay and full successful cleanup. Semicolon/space paths worked. The docs listener rendered ownership/persistence references with explicit missing-barrier limits, exposed no recovery API and preserved database hashes. Temporary smoke data was removed.

### Explicit remaining limits

This completes the scoped process-crash ownership/preparation hardening, not page-level WAL/checkpoints or certified power-loss durability. A partial/unidentifiable initial claim, corrupt authority or unknown orphan is still preserved/fail-closed rather than guessed away. Directory fsync, macOS F_FULLFSYNC/device-cache policy, Windows namespace semantics, platform failure evidence and actual power-cut certification are design requirements documented in DURABILITY.md, not shipped guarantees.

## Transaction file and directory synchronization barriers

### Completed work and decisions

- Added explicit CurioDurability native synchronization policy and typed barrier failures: Linux x64/ARM64 file/directory fsync; Darwin x64/ARM64 fsync plus mandatory F_FULLFSYNC. Unsupported OS/CPU profiles and failed syscalls fail closed with no weaker fallback. Native errors retain barrier, target, operation and errno; transaction/CLI errors expose primary and cleanup barrier identities. PowerLossCertified remains false.
- Forced ownership publication before workspace creation/copy, redo publication before any live mutation, image contents and live namespace before authority cleanup, and workspace/intent/final redo removal before commit acknowledgement. Abort forces preparation/claim/intent removal. Recovery re-forces existing redo content and publication before replay. Supported-platform normal Open also forces a clean root to fence an unconfirmed prior redo deletion before allowing later operations; read-only diagnostics never synchronize or recover.
- Preserved authoritative-redo/no-rollback behavior, primary/secondary failure causes, parent fencing and idempotent retry, including failure after redo was already unlinked. Successful transaction JSON reports its synchronization profile and explicitly false hardware-certification flag. No page/header/journal format or implicit-transaction change was made.
- Updated DURABILITY.md, TRANSACTIONS.md, README.md and agent context. Planning now identifies the page-level WAL/LSN/checkpoint contract as next, rather than relabeling whole-file images as page WAL. Existing uncommitted work was preserved.

### Evidence

- Added 67 cases covering returned errors and actual process exits before/after barriers, recovery and abort barrier failures, primary-plus-cleanup failures, final acknowledgement ordering, unsafe directories, architecture-specific flags, native file/directory forcing and non-writing diagnostics.
- Linux ARM64 container integration caught a genuine ABI mismatch: O_DIRECTORY/O_NOFOLLOW differ from x64. Corrected the flags and added regression assertions. Linux ARM64 normal commit, pre-work abort and decided replay passed; emulated Linux x64 decided replay passed. Both built with no warnings/errors and verified indexed/data state on the container filesystem. These are virtualized integration checks, not hardware power-cut evidence.
- Native macOS ARM64 full Debug and Release suites each pass **1,315 tests**: 83 PEG, 117 SQL and 1,115 database/CLI/docs; no failures/skips or build warnings. git diff --check and playground JavaScript syntax checks pass.
- Real Release CLI smoke verified the selected macos-fsync-fullfsync profile, powerLossCertified=false, committed SQL results and complete artifact cleanup. Read-only audit/check-heap and a live /durability listener preserved all database bytes. The smoke used a resolved physical temporary path with spaces/semicolon; initial invalid INT syntax and an unresolved macOS temporary-path alias were correctly rejected before the corrected smoke passed. Temporary data/listener were removed.

### Explicit remaining limits

This completes supported-profile directory-barrier implementation and its deterministic/native integration evidence, not every durability roadmap item. Physical storage/controller power-cut certification, Windows transaction namespace semantics, native macOS x64/broader filesystem validation, and page-level WAL/LSNs/checkpoints remain unimplemented or unproven. No power-loss certificate follows from native syscall success, containers or process-exit tests.

## Page-delta redo, global LSNs and checkpoint authority

### Contract and completed work

Dru requested continued implementation of unfinished durability work. Implemented a bounded commit-time page-redo/checkpoint foundation, not an in-place physiological WAL or a hardware certificate. Whole-file workspace isolation/copying/comparison remains; ordinary writes remain non-transactional and page headers remain version 2.

- New CURTXN02 decisions encode final file lengths/deletions and ordered chunks with global consecutive record LSNs: changed/new chunks carry bytes, retained chunks carry SHA-256. All retained chunks across all targets validate before the first live mutation. Publication uses offset writes and final lengths rather than truncating entire files; retained files are forced too. Retained-data corruption fails closed rather than inventing bytes from a digest.
- Persisted global commit high-water/authority in exactly 137-byte CURCKP01 wal.checkpoint, binding workspace identity, commit LSN and journal payload digest. Force wal.checkpoint-next, rename and force root only after all live files/namespace are forced, before removing workspace/intent/redo authority. CommitLsn is available through the API and successful transaction JSON. Sequence exhaustion refuses rather than wrapping/resetting.
- Recovery validates baseline eligibility or the exact completed checkpoint. A matching checkpoint is re-forced and authorizes cleanup without stale replay, preserving later ordinary writes if an already-checkpointed log reappears. Older/gapped decisions or same-LSN identity/digest mismatches fail closed. Partial checkpoint staging is rewritten only under an eligible v2 redo; unowned staging remains untouched/fail-closed.
- Complete legacy CURTXN01 recovery remains supported before checkpoint adoption; legacy redo alongside newer checkpoint state fails closed. Permanent checkpoints prohibit downgrade even when transient journals are gone. No page/catalog/index/record layout was silently changed. Read-only audit recognizes and validates the bounded checkpoint metadata and reports staging/corruption without recovery or synchronization.
- Added WAL.md and bundled /wal reference with exact layouts, sequence/namespace/replay/checkpoint invariants, limits and downgrade policy. Updated existing references/CLI help/agent context and forward planning. Next is the persisted page-LSN/version and buffer-pool in-place WAL contract, not a claim that whole-file workspaces have disappeared.

### Verification evidence

- Added 44 cases for write locality/log size, heap growth, monotonic LSNs across reopen, partial-page/checkpoint process deaths and repeated recovery deaths, checkpoint barrier errors, retained-page corruption, malformed/re-signed sequence/identity/kind/coverage/commit records, torn journals, checksum rejection, stale/gapped/mismatched authority, exhausted LSNs, checkpoint order and staging refusal. A 24-page heap single-row update logs/writes only one changed page; the decision is under one-third of that heap's size. Existing legacy, ownership, DML/DDL/index and error/fencing regressions remain green. Updated old whole-file-truncation fault points and blockers to exercise actual modified-page writes rather than expecting unnecessary rewrites of unchanged catalogs.
- Full native macOS ARM64 Debug and Release suites each pass **1,359 tests**: 83 PEG, 117 SQL and 1,159 database/CLI/docs; no failures/skips/build warnings. git diff --check and playground JavaScript syntax checks pass.
- Linux ARM64 and emulated Linux x64 container builds and real process exits during partial page writes, checkpoint prefixes and checkpoint renames all recover with verified data/index state, a complete checkpoint and no transient leftovers. These are virtualized tests, not physical power-cut evidence.
- Real Release CLI smoke from an unrelated physical temporary directory with spaces/semicolon verified commit LSN progression 3 to 6, committed results, the 137-byte checkpoint and cleanup. Read-only audit/check-heap and a live bundled /wal listener preserved all database bytes. Temporary data/listener were removed.

### Remaining limits

This completes bounded page-delta redo/global LSN/checkpoint authority, not persisted per-page LSNs, live buffer-pool WAL-before-eviction enforcement, undo/in-place transaction isolation, multi-transaction log segments/concurrent checkpoints or arbitrary media repair. Windows synchronization and physical storage/controller power-cut certification remain unimplemented/unproven; native syscall/process/container tests do not certify power-loss safety. Earlier uncommitted work was preserved; no commit was made.

## Persisted-page LSN and no-steal contract, with candidate envelope tests

### Scope and completed decisions

Dru approved the next task from NEXT_STEP.md: define the persisted-page/in-place WAL contract before changing live formats. This increment defines and tests the candidate envelope; it does not activate migration or claim a live buffer-pool WAL implementation.

- Added WAL-PAGES.md and bundled /wal/pages reference defining the exact candidate 4096-byte v3 envelope: 80-byte header, canonical network-order file-incarnation GUID, page number, nonnegative int64 LSN, payload length, reserved zero fields and SHA-256 binding the complete header/payload except the checksum field. Internal CurioWalPageCodec/CurioWalPage provide isolated encode/decode and detached snapshots; no production reader/writer calls them. Existing pages, format enum, record/slot codecs, live transaction/checkpoint behavior and ordinary writes remain unchanged.
- Demonstrated the migration capacity problem before enabling a format: the extra 68 header bytes reduce an analogous single-slot maximum from 4072 to 4004 bytes and empty-slot capacity from 1019 to 1002. Overfull records/directories/tombstones require explicit preflight refusal, not hidden relocation/re-ID, value truncation or page-size changes. Current and candidate readers refuse cross-version interpretation; a real file-read refusal preserves bytes.
- Defined no-steal/writeback requirements: committed snapshot-bound authorization must bind database/file incarnation, page, immutable image/digest, LSN and frame version, with WAL content/namespace forcing before live I/O. A durable-LSN scalar or forced uncommitted record is not authorization. Private spill or admission refusal is required under uncommitted cache pressure. Retain dirty snapshots on failures; never clear a newer frame version using an older completion. No active enforcement gate is falsely advertised.
- Audited append/namespace/direct-publication bypasses: a cache WriteBack hook alone would miss materialized appends, bootstrap, growth, rebuild/replacement and DROP. Defined replay conflict/checksum/identity rules and checkpoint/segment obligations, with no skipping solely because an untrusted page has a higher LSN.
- Defined a prerequisite namespace/incarnation registry bound to incompatible adopting journal/permanent checkpoint authority. An ignored metadata filename cannot prevent an old binary from opening a partly adopted database. Its exact bounded metadata/authority framing is now the one next task; registry persistence, slotted v3 migration and no-steal integration are not implemented in this increment. Updated format/buffer/WAL/README/agent guidance and forward planning.

### Verification evidence

- Added 31 envelope/refusal tests plus one served-contract case. Coverage includes exact golden bytes/GUID byte order, independent checksum calculation, 0/full payloads, integer bounds, detached snapshots, all 4096 single-byte corruptions, re-signed invalid fields/padding/identity, wrong-file/page substitution, exact physical lengths, argument validation, live/candidate format refusal, maximum-record and full-directory capacity evidence.
- Full native macOS ARM64 Debug and Release suites each pass **1,391 tests**: 83 PEG, 117 SQL and 1,191 database/CLI/docs; no failures/skips/build warnings. git diff --check and playground JavaScript syntax checks pass. Existing real transaction crash/native-force tests remain green; no new native synchronization/platform implementation was added.
- Real Release CLI smoke from an unrelated physical temporary directory verified that explicit transactions still emit only page version 2. The bundled /wal/pages listener rendered the candidate/refusal/no-steal contract without changing database bytes. Temporary data/listener were removed.

### Remaining limits

This completes the contract/executable envelope increment, not persisted live page LSNs, registry/adoption metadata, migration, slotted v3 readers/writers, snapshot-bound buffer writeback authority or in-place transaction isolation. Windows synchronization and hardware power-cut certification remain unimplemented/unproven. Earlier uncommitted work was preserved; no commit was made.

## Namespace/incarnation registry and feature-authority metadata foundation

### Scope and completed work

Dru approved implementing the explained metadata step first, without upgrading existing databases. Added isolated internal formats and pure eligibility checks, not live adoption/recovery activation or a new automatic registry file.

- CURREG01 snapshots bind database GUID, positive generation/commit LSN, resulting page format and canonical role/name/incarnation/length/state entries. Immutable arrays and records retain active/retired history; identities are never reused, live names are unique, retired names may repeat. Limits are 1024 live files, 4096 total history entries, 64 MiB aggregate live lengths and 256 KiB frames. Canonical GUID ordering, network-order bytes, checksums, aligned lengths and exact enum/name/state rules are validated; history exhaustion refuses rather than pruning.
- CURTXN03 metadata decisions bind database/transaction identity, baseline checkpoint LSN and complete-frame digest, predecessor/result registry digests, generation, commit LSN and separately validated page-log digest. Explicit Adopt/Create/Update/Delete/Replace actions bind prior/result incarnations and final lengths; initial-only Adopt cannot masquerade as ordinary creation. Decisions have 1024-action/128-KiB bounds and strict canonical target ordering.
- Pure transition eligibility verifies independent expected database/checkpoint/page-log inputs, exact predecessor and result, strict LSN/generation advancement, expected incarnation/role, non-reuse and preservation of every unmentioned entry/history record. The candidate 160-byte CURCKP02 checkpoint additionally binds the exact decision and registry identities/digests/generation/LSN. Codec/eligibility success is explicitly not force/commit/writeback authority or filesystem/schema ownership.
- Added bounded metadata reader with checked spans/counts and maximum-plus-one nonseekable/short stream reads; caller streams are never closed or written. Digests use immutable canonical uppercase hex; byte order/checksums/framing are explicit BCL code, without serializers or new packages.
- Documented exact formats and future adopting-decision-before-live-change/permanent-checkpoint-before-removal ordering in WAL-REGISTRY.md and bundled /wal/registry. Current CURTXN01/02 + CURCKP01-aware code is the tested prior-reader boundary: incompatible candidate authority is refused before catalog access. A wal.registry filename alone is unrecognized/ignored, not an upgrade gate. No new registry path is automatically reserved/created, and future activation must refuse collisions rather than infer ownership from names/contents.
- Updated page/WAL/format/README/agent context and forward planning. The next bounded task is lossless slotted-v3 conversion/migration preflight; physical registry persistence, private migration log, adopting publication/recovery, live v3 I/O and no-steal integration remain deferred. Earlier uncommitted work was preserved; no commit was made.

### Verification evidence

- Added 88 focused tests plus one served-reference case: golden bytes/GUID/endian/checksum formats, immutable/canonical round trips, every prefix and every single-byte corruption across all three formats, re-signed invalid fields, role/path/state/identity/length/order/count checks, inclusive byte/file/history/action limits, stream lookahead bounds and ownership, exact namespace/history transitions, stale/gapped/digest/authority conflicts, non-reuse, no-op/zero-baseline and generation-exhaustion cases.
- Real existing-reader compatibility cases place complete candidate decision/checkpoint frames at established authority paths with a separately corrupt catalog; normal Open refuses authority first and leaves every root file unchanged. A separate valid registry-name-only case confirms existing rows/pages are unchanged and no adoption is inferred.
- Full native macOS ARM64 Debug and Release suites each pass **1,480 tests**: 83 PEG, 117 SQL and 1,280 database/CLI/docs; no failures/skips/build warnings. Existing process-crash/barrier/recovery suites remain green. git diff --check and playground JavaScript syntax checks pass.
- Real Release CLI smoke from an unrelated physical temporary directory verifies unchanged v2 page/CURCKP01 behavior, monotonic commit LSNs, no automatically created registry, and byte-preserving audit/heap diagnostics. The bundled /wal/registry listener renders all candidate formats and the no-activation boundary without changing database bytes. Temporary data/listener were removed.

### Remaining limits

This completes metadata codecs and eligibility/compatibility evidence only. It does not prove or implement actual adopting I/O ordering, migration-page-log replay, registry/staging ownership, slotted v3 migration, live registry diagnostics, buffer-pool WAL enforcement, Windows namespace synchronization or physical power-cut certification. No new native/platform implementation was introduced, and codec tests do not certify storage durability.

## Roadmap split — Features active, advanced durability paused

Dru explicitly redirected work toward SQL/user-facing features and requested that the existing durability work and resume point be preserved separately.

- Added FEATURES.md as the active future-feature roadmap: COUNT first, followed by additional aggregates/grouping/HAVING, expressions/predicates, query composition, SQL CLI usability and separately scoped schema/index features. All listed syntax is marked future work; char/varchar remain explicitly deferred candidates. Feature slices cover parsing, engine execution, binding, CLI/Explain, tests and examples without relaxing browser isolation or storage guarantees.
- Added DURABILITY-ROADMAP.md as the paused track, preserving the previous slotted-v3 conversion/preflight goal, contracts and evidence requirements. It retains adoption/registry persistence, interrupted migration recovery, no-steal/in-place WAL, platform/certification, isolation and storage-integrity/evaluation backlogs, with links to existing implemented contracts and history. No code/tests/formats were removed or activated.
- Recast PLAN.md as the active/paused roadmap index with remaining engine-optimization backlog. NEXT_STEP.md now selects a proposed bounded SELECT COUNT(*)/COUNT(column) vertical slice; COUNT is not implemented by this roadmap change. Updated agent instructions so finishing a feature does not automatically resume durability, and made clear that advanced durability is not a feature-development gate.
- Updated README and durability references; embedded both roadmaps in the CLI docs at /plan/features and /plan/durability, with navigation/source-link resolution. Historical entries remain unchanged.
- Added two served-roadmap cases and one roadmap-direction/resume-contract guard. Focused docs/playground suites pass **71 tests in Debug and 71 in Release**, without failures/skips/build warnings; git diff --check passes. The full engine suites were not rerun for this documentation/navigation-only change. No parser/execution/storage behavior changed, and no commit was made.

## Documentation design review and dtools theme

Dru requested a comparison against design.drusellers.com and an update to the dtools theme. Consulted the live agent guidance, typography/surfaces/navigation foundations, and published dtools CSS declarations.

- Bundled the dtools palette and distinct action/link tokens locally; explicitly mark rendered pages with the theme and keep native controls dark regardless of OS appearance. This requested fixed theme intentionally overrides the design foundation's usual system default. No external dependencies or server/security/API changes.
- Bounded prose measure while retaining wide reference/tool content, strengthened field boundaries and error styling, preserved readable disabled controls, quieted parser-statistic grouping, and added a light print treatment. Existing light SVG illustrations remain unchanged.
- Added DOCS-DESIGN-REVIEW.md with prioritized recommendations for grouped navigation, a mobile disclosure, generated contents links, a shorter learning entry, related destinations, and separately authored dark diagrams. Navigation/content restructuring remains proposed, not shipped. NEXT_STEP.md still selects COUNT; no engine/roadmap work was resumed.
- Focused documentation/Explain/playground Debug suite: **95 passed**, no failures/skips. Chromium smoke at 1440px and 390px covered home/types/storage/playground without document-level horizontal overflow, with successful Parse/Explain and no page JavaScript errors. Checked fixed theme under light OS emulation and white print background; inspected screenshots. Full engine suite and comprehensive accessibility/cross-browser audits were not run.

## Documentation navigation selection refinement

Dru rejected the selected navigation item's left-edge border after reviewing a screenshot. Removed that stripe from styles.css; selection retains its dtools background and bold text without shifting the label. Forced-colors mode uses a full outline instead of a colored stripe. Focused DocsTests: **44 passed**, no failures/skips; git diff --check passes.

## Playground bound-plan disclosure tree

Dru requested an actual tree control instead of the indented plan text on `/sql/playground`.

- Render operators as nested lists with native, initially expanded details/summary disclosures, branch connectors, and wrapping descriptions. Unary pipelines and ordered join inputs use the same recursive renderer; leaves have no disclosure. Native controls supply keyboard and accessibility behavior without an incomplete custom ARIA tree widget. All server-provided strings still use textContent, not HTML.
- Preserve result columns, raw CLI-shaped Plan JSON, and stale-result clearing; no API, binding, execution or storage changes. Updated SQL-PLAYGROUND.md and served-markup coverage. Preserved existing uncommitted documentation/theme work; NEXT_STEP.md remains COUNT.
- Focused Debug docs/Explain/playground suite: **95 passed**, no failures/skips. JavaScript syntax and git diff --check pass. Chromium smoke at 1440px and 390px verified single-table/join trees, two join leaves, initially open branches, Enter/Space collapse/expand, edit invalidation, no horizontal overflow and no page JavaScript errors. Inspected the mobile screenshot. Restarted the local docs server on port 7070 with the rebuilt assets. Full engine suite and cross-browser audits were not run.

## Playground readable Parse output

Dru clarified that seeing JSON was not the requested human-friendly experience. The earlier change covered only Explain; Parse still exposed raw AST JSON as its main output.

- Replaced the main Parse JSON dump with a native disclosure tree: readable clause labels, SQL source excerpts, compact column/literal leaves and recursive expression branches. Complete raw AST JSON remains collapsed underneath, and parser counters move into an optional diagnostics disclosure. Result columns now use named rows instead of preformatted text. Both Parse and Explain preserve safe text-only rendering, cancellation, errors and stale-result clearing; no server or execution contract changed.
- Focused Debug docs/Explain/playground suite: **95 passed**. Chromium checked every bundled Parse example at 1440px and 390px, including syntax failure, hidden raw JSON/counters, keyboard disclosure, clearing on edit, no document overflow or page errors, and preserved Explain columns. The earlier single-table/join Explain smoke also passes. Inspected the mobile statement-tree screenshot; JavaScript syntax and git diff --check pass. Rebuilt and verified the actual served assets after restarting the listener on port 7070. Full engine/cross-browser suites were not run.

## Playground horizontal space and tree density

Dru requested better use of horizontal space after reviewing the readable statement tree.

- Let the playground workspace escape the prose width cap, reduce its outer gutters, and allocate three-fifths of the desktop grid to results. Other reference pages retain their reading measure.
- Put tree labels and SQL excerpts side by side with tighter rows and indentation. Native disclosures retain their keyboard behavior with explicit visual chevrons; narrow mobile screens stack excerpts without horizontal overflow.
- Focused Debug docs/Explain/playground suite: **95 passed**. Existing Chromium checks pass for all bundled Parse examples and single-table/join Explain at 1440px and 390px, including keyboard disclosure, invalidation and no overflow/errors. Inspected the desktop tree screenshot; git diff --check passes. Restarted port 7070 with rebuilt assets. No full engine or cross-browser suite was run.

## Theme-aware storage diagram

Dru requested removal of the bright illustration on `/storage` and reusable authoring guidance in AGENT.md.

- The asset was already SVG. Replaced its fixed light colors with semantic docs tokens and readable standalone dark fallbacks, preserving all geometry and worked-example values. Namespaced accessible labels and marker IDs. An allowlisted Markdig image renderer inlines only this trusted bundled diagram so it inherits the actual page theme and light print overrides; the full-size SVG URL remains available. No arbitrary SVG loading, Markdown HTML enabling, CSP relaxation, or changes to other diagrams.
- Added the SVG authoring/security/testing pattern to AGENT.md and a responsive theme-aware diagram rule. Preserved existing uncommitted playground/theme work and the COUNT roadmap.
- Focused Debug docs/Explain/playground suite: **95 passed**, no failures/skips. Chromium checks pass at 1440px and 390px for theme-color inheritance and no document overflow; white/black print and standalone dark fallback colors also pass, with no page errors. Inspected the desktop screenshot. Rebuilt/restarted the local listener on port 7070 and verified the served inline SVG; git diff --check passes. Full engine and cross-browser suites were not run.

## Theme-aware diagrams across the documentation

Applied the storage-diagram pattern to filesystem, page anatomy and query flow SVGs. All four bundled diagrams now use semantic theme colors with standalone dark fallbacks and namespaced accessible/marker IDs. The renderer uses the existing explicit SvgAssets allowlist; arbitrary resources remain excluded. Updated AGENT.md and extended inline/theme coverage to every diagram. Focused Debug docs/Explain/playground suite: **95 passed**; no full engine suite run.

## Shared d / curio header

Added a quiet full-width sticky header modeled on Dru's reference screenshot: bold `d / curio` home link, theme background and subtle bottom rule. Removed the duplicated sidebar brand, offset the desktop sidebar below the header, kept a compact mobile treatment, adjusted heading anchor clearance and hid the header in print. Shared-page markup tests cover the header/home link. Focused Debug docs/Explain/playground suite: **95 passed**; git diff --check passes. No engine behavior changed or full engine suite run.

## Common tools navigation and plan visualizer

Dru selected Documentation, SQL playground and a dedicated plan visualizer for the top bar.

- Added shared top-level links with current-location styling and a compact two-row mobile header. `/tools/plan-visualizer` is a sidebar-free workspace accepting CLI JSON, a bare operator plan, or a full playground Explain response. Native disclosures, Expand all / Collapse all, a clearly illustrative example, clear and edit invalidation are included. Extracted the existing safe text-only tree builder into a bundled script shared with the playground.
- Visualization stays entirely in the browser: no upload, persistence, query execution or new POST API. CSP enables only same-origin scripts for this page, not connections. Validate before rendering: 262,144 UTF-16 units, 512 nodes, 64 levels, 4,096 units per kind/description, required inputs arrays. Invalid input clears stale output. PLAN-VISUALIZER.md documents shape, limits and absence of cost/timing estimates; README links the tool.
- Focused Debug docs/Explain/playground suite: **98 passed**. Chromium checks at 1440px/390px cover selected navigation, no horizontal overflow, native keyboard/bulk disclosures, all three input shapes, real demo Explain join output, malformed/oversized/deep/wide plans, text-only hostile labels, clear and edit invalidation, with no page errors. Existing playground single-table/join keyboard/tree smoke passes after sharing the renderer. Full engine/cross-browser suites were not run.

## Entry template

Future entries should capture:

- date and lesson;
- learning goal;
- completed work;
- decisions and trade-offs;
- tests or demonstrations;
- open questions;
- the next lesson.
