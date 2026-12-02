# Curio: a relational database from the lower layers up

Curio is a learning exercise in building a small relational database management system in .NET. The goal is not to make a production database. The goal is to understand what higher-level database libraries normally hide: bytes on disk, page layouts, record placement, indexes, query execution, and durability.

The coding harness implements and tests the C# engine, with Dru directing scope and reviewing design decisions. We keep the work incremental and document the contracts, physical behavior, and evidence behind each change. The repository contains a .NET 10 class library and NUnit test project.

## Learning goals

By the end of the exercise, the learner should be able to explain and demonstrate:

- how a database file is divided into fixed-size pages;
- how numeric values and records become deterministic bytes;
- how a slotted page stores variable-length records;
- how a catalog describes tables, columns, and indexes;
- how a heap table scans and locates records;
- why a buffer pool exists and how dirty pages are managed;
- how a B+ tree supports ordered lookup;
- how expressions and a query executor operate before SQL syntax is added;
- how a small SQL tokenizer and parser map into the executor;
- why write-ahead logging, transactions, recovery, and concurrency are difficult.

## Working boundaries

The first version should remain deliberately small:

- local, single-process storage rooted in a database directory;
- a small, documented set of scalar types;
- explicit binary formats and page sizes;
- focused tests for every storage invariant;
- no ORM or embedded database engine;
- no attempt to match SQL standards or production performance.

High-level .NET conveniences are not forbidden forever, but they should not hide the mechanism currently being studied. In particular, do not introduce a dependency simply to avoid learning the file, byte, page, or parsing behavior of the current lesson.

## Project records

| File | Purpose |
| --- | --- |
| `AGENT.md` | Working agreement for the assistant and future contributors. |
| `NEXT_STEP.md` | The one engine task currently in progress. |
| `HISTORY.md` | A chronological record of completed lessons, evidence, and decisions. |
| `PLAN.md` | The implementation roadmap and intended order of database layers. |

Start with `NEXT_STEP.md`. Do not implement a later phase from `PLAN.md` until the current task has evidence of completion, unless Dru explicitly redirects the work.

## Definition of success

This project succeeds when the learner can trace a simple operation from its public request down to bytes on disk and back again, explain the invariants at each layer, and recover from at least the basic failure cases covered by the lesson tests. A small, understandable engine is more valuable here than a large feature list.

## Connecting to a database

```csharp
using var connection = CurioConnection.Open("Data Source=./data/my-database");
var page = connection.Append();
connection.Flush();
```

`Data Source` names a directory, not a file. Opening creates missing directories and opens or creates `<directory>/primary.dat` without truncating existing data. Relative paths resolve against the working directory at open time. Use standard connection-string quoting for paths containing semicolons, for example `Data Source="./data/my;database"`.

Only `Data Source` is supported; blank paths, malformed strings, and unknown options are rejected. An existing file cannot be used as the database directory. Old standalone database files are not automatically migrated.

The connection owns the primary page file and releases it on disposal. Only one connection may open a database at a time; concurrent operations on the same connection are unsupported. `OpenAsync` supports cancellation before opening, but directory creation and file opening are synchronous filesystem operations. Async page I/O is available through the connection. `CurioFile` remains available as the low-level page-file abstraction, not the database connection entry point.

`CurioDirectory` owns directory creation, path resolution, and the database file layout. `CurioConnection` uses it to open the primary file rather than constructing file paths itself. For low-level access:

```csharp
var directory = CurioDirectory.Open("./data/my-database");
using var primary = directory.OpenPrimaryFile();
```

Opening a `CurioDirectory` creates only the directory; `OpenPrimaryFile()` creates or opens `primary.dat` on demand. The directory holds no file handles and is not disposable; the caller owns each returned `CurioFile`. Opening another directory object does not acquire a database lock; opening its primary file does.

The directory currently contains just `primary.dat`. Additional database-owned files can be introduced when their features need them; no WAL, catalog file, or manifest is added yet. Page bytes and the existing big-endian format are unchanged.

## Current status

Fixed-page storage and deterministic page headers are implemented. Directory-based connections are supported. Slotted-page records are partially implemented; the remaining tests and invariants are in `NEXT_STEP.md`.

Run checks with `dotnet test --no-restore`. Unfinished Lesson 3 tests are intentionally failing; report those separately from regressions.
