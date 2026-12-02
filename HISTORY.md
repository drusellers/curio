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

## Entry template

Future entries should capture:

- date and lesson;
- learning goal;
- completed work;
- decisions and trade-offs;
- tests or demonstrations;
- open questions;
- the next lesson.
