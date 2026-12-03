# Curio: a relational database from the lower layers up

Curio is a learning exercise in building a small relational database management system in .NET. The goal is not to make a production database. The goal is to understand what higher-level database libraries normally hide: bytes on disk, page layouts, record placement, indexes, query execution, and durability.

The coding harness implements and tests the C# engine, with Dru directing scope and reviewing design decisions. We keep the work incremental and document the contracts, physical behavior, and evidence behind each change. The repository contains .NET 10 engine, PEG, and SQL class libraries, a CLI, and separate NUnit test projects.

## Browse the documentation

```sh
mise cli docs --serve
```

Open **http://127.0.0.1:7070/** for rendered documentation with navigation, type tables, code examples, storage layouts, and the roadmap.

Start with the illustrated guides:

- [How data is stored](STORAGE.md) — values → record bytes → slots → pages → file.
- [Filesystem layout](FILESYSTEM.md) — the database directory, primary/catalog/table files, ownership, and page offsets.
- [Page anatomy](PAGES.md) — step-by-step SVGs showing headers, slot entries, free space, and record placement.

The SVGs are bundled, responsive, and available at full size from each guide. No database path is required and no database is opened. Stop with **Ctrl+C**.

Use `mise cli docs --serve --port 8080` to choose another port. The server binds only to IPv4 loopback and serves bundled pages plus a bounded, same-origin SQL syntax API. The [SQL playground](SQL-PLAYGROUND.md) at `/sql/playground` edits SQL and inspects ASTs/errors/statistics; it never executes statements or opens a database. There are no database or arbitrary filesystem endpoints. If the port is occupied, it reports an error rather than selecting another port silently.

Direct invocation is `curio docs --serve` when the built/published `curio` executable is on your PATH, or `dotnet run --project src/ACM.Curio.Cli -- docs --serve`. The project produces `curio` as its executable name; this does not install a global command.

Markdown remains the editable source of truth, not a second documentation set. Sources and styling are embedded into each CLI build, so published docs work outside the repository. Restart via `mise cli docs --serve` after source edits to rebuild the bundled pages; this is not a live-reload server. The .NET 10 ASP.NET Core runtime is required by the framework-dependent CLI (included with the .NET 10 SDK used for development).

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

## Engine source layout

The engine is `src/ACM.Curio` (separate from the PEG and SQL syntax libraries):

| Folder / namespace | Responsibility |
| --- | --- |
| Root / `ACM.Curio` | Storage, buffers, records/codecs, tables/catalog, query pipeline, and supporting models. |
| `Types/` / `ACM.Curio.Types` | Column declarations/type codes, scalar variants, temporal helpers, and shared scalar comparison. |
| `Indexes/` / `ACM.Curio.Indexes` | Index handles/catalog/metadata and the internal B+ tree implementation. |

Each declared class, record, struct, interface, and enum has a dedicated named file. Nested variants/helpers use partial scoping containers (`CurioValue.Int64.cs`, `CurioQuery.ScanOperator.cs`, etc.) to preserve visibility and qualified names. A scoping container contains only its nested declaration; implementation members stay in the owner's dedicated file(s). Roslyn-based checkout tests enforce this organization and folder/namespace alignment; compiler references are test-only and come from the required .NET SDK.

C# callers should import `ACM.Curio.Types` and/or `ACM.Curio.Indexes` where needed; `using ACM.Curio;` alone no longer imports those public types. This is an intentional source-level namespace change, not a storage migration. Nested case names, persisted data formats, and CLI behavior are unchanged.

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
| [FORMAT.md](FORMAT.md) | The on-disk page/record layouts and slot API contract. |
| [TYPES.md](TYPES.md) | Supported scalar types, ranges, limits, APIs, and CLI syntax. |
| [TABLES.md](TABLES.md) | Table schemas, catalog bootstrap, heap rows, IDs, CLI, and failure boundaries. |
| [BUFFER.md](BUFFER.md) | Shared LRU cache, pins, dirty writeback, view lifetime, and counters. |
| [INDEXES.md](INDEXES.md) | Persistent B+ trees, ordering, range lookup, rebuilds, and failure markers. |
| [QUERIES.md](QUERIES.md) | Scans, predicates, projections, ordering, joins, budgets, plans, and cursor ownership. |
| [PARSING.md](PARSING.md) | Standalone PEG/packrat primitives, memoization, diagnostics, limits, and tests. |
| [SQL.md](SQL.md) | SQL reference index, shared lexical/grammar/resource rules, and per-statement pages. |
| [SQL-PLAYGROUND.md](SQL-PLAYGROUND.md) | Browser syntax editor, examples, diagnostics, ASTs, statistics, and operating limits. |

Start with `NEXT_STEP.md`. Do not implement a later phase from `PLAN.md` until the current task has evidence of completion, unless Dru explicitly redirects the work.

## Definition of success

This project succeeds when the learner can trace a simple operation from its public request down to bytes on disk and back again, explain the invariants at each layer, and recover from at least the basic failure cases covered by the lesson tests. A small, understandable engine is more valuable here than a large feature list.

## Low-level CLI

Requires the .NET 10 SDK and mise. From the repository root, trust the task configuration once if prompted:

```sh
mise trust
mise cli help
```

Try this sequence with a fresh database directory:

```sh
mise cli ./data/demo init
mise cli ./data/demo page append
mise cli ./data/demo page inspect 0
mise cli ./data/demo slot insert 0 --text 'hello world'
mise cli ./data/demo slot read 0 0
mise cli ./data/demo slot update 0 0 --hex 00ff1234
mise cli ./data/demo slot insert 0 --text ''
mise cli ./data/demo slot delete 0 0
mise cli ./data/demo page inspect 0
mise cli ./data/demo page dump 0
mise cli ./data/demo info
```

`mise.toml` wraps the console project at `src/ACM.Curio.Cli`. Arguments are forwarded without shell interpolation; quote paths/text containing spaces or shell metacharacters. Use `mise cli help` for application help (`mise cli --help` shows mise's task help). Without mise:

```sh
dotnet run --project src/ACM.Curio.Cli -- ./data/demo info
```

- The first argument is a directory path, **not** a connection string. The CLI constructs the directory-based connection string safely.
- All valid **database** commands open/create the directory and `primary.dat`, including reads/info; a mistyped directory can therefore create an empty database. Command syntax and payload encoding are validated before opening storage.
- Each invocation closes its connection. Insert/update/delete write and flush automatically; page append is also flushed. This is not crash-atomic transaction support.
- Database command output is pretty JSON, except `page dump`, which prints the complete page as 16-byte hex lines with offsets. Mise's task log goes to stderr.
- `page inspect` shows header fields, page byte offset, free-space boundaries, and all slots including tombstones. `slot read` shows lossless hex and UTF-8 text when valid (`text: null` otherwise).
- `--text` encodes raw UTF-8 bytes; `--hex` accepts contiguous hex pairs without spaces or a `0x` prefix. Both accept an empty argument. These are raw records, not typed rows; use the `record` commands below for the typed codec.
- Page/slot IDs are zero-based unsigned decimal integers; table IDs start at 1. Errors go to stderr without stack traces. Exit codes: `0` success, `1` storage/operation failure, `2` invalid command/input. Mise forwards these task exit codes.
- Generated example databases under `/data/` are ignored by Git. Version-1 pages remain incompatible; no CLI migration or whole-database deletion command is provided.

## Typed records

The supported scalar set is **null, int64, text, datetime, datetimez, and duration**. Temporal precision is 100 nanoseconds; datetime is wall-clock, datetimez retains a numeric offset, and duration is signed elapsed time. See `TYPES.md` for the complete supported-type reference and extension rules.

```sh
# Use a fresh directory so this page and slot start at zero.
mise cli ./data/typed-demo page append
mise cli ./data/typed-demo record insert 0 null int64:42 'text:hello 👋'
mise cli ./data/typed-demo record read 0 0
mise cli ./data/typed-demo record update 0 0 int64:-7 text:
mise cli ./data/typed-demo record delete 0 0
```

A typed row is an ordered collection of explicitly tagged values, without a schema or field names. Omitting values creates an empty row. CLI JSON preserves integer precision by emitting int64 values as decimal strings with an explicit `type`. Typed CLI mutations persist automatically, just like raw slot mutations. Unsupported types, out-of-range integers, invalid Unicode, and over-limit encoded rows are usage errors before storage is opened.

The C# API is `CurioRecord`, the `CurioValue` variants, and `CurioRecordCodec.GetEncodedSize/Encode/Decode`. Records encode into existing slots and retain the same update/delete semantics. The codec rejects unknown tags/versions, truncation, invalid UTF-8, and trailing bytes. Typed records have their own version 1 header; **page format version 2 is unchanged**, and existing version-2 raw slots remain usable.

## Tables and the system catalog

```sh
mise cli ./data/tables-demo table create people id:int64 'name:text?'
mise cli ./data/tables-demo table insert people int64:1 'text:Dru'
mise cli ./data/tables-demo table scan people
mise cli ./data/tables-demo table read people 0 0
mise cli ./data/tables-demo table update people 0 0 int64:1 null
mise cli ./data/tables-demo table describe people
mise cli ./data/tables-demo catalog
```

Schemas enforce ordered field counts, the supported scalar types, and nullability (`?`). Names are case-insensitive ASCII identifiers. Table creation persists schemas in a lazily bootstrapped `catalog.dat`; each table has a numeric-ID heap file. Insertions grow across pages; row IDs contain table/page/slot, and updates/deletes preserve those IDs. Growing updates must fit the original page.

`table list`, `table delete`, and `table inspect` are also available. Existing raw page/slot/record commands still address `primary.dat`, not table heaps. Table operations write/flush automatically but are not transactions; multi-file create can leave incomplete/orphaned state after I/O failure or a crash. Full contracts and examples are in [Tables and the system catalog](TABLES.md), also at `/tables` on the docs site.

## Cache and indexes

```sh
# Repeated reads in one invocation show cache hits (requires an existing primary page).
mise cli ./data/demo cache demo 0 5

mise cli ./data/tables-demo index create by_id people id
mise cli ./data/tables-demo index find by_id int64:1
mise cli ./data/tables-demo index range by_id '*' int64:10
mise cli ./data/tables-demo index inspect by_id
mise cli ./data/tables-demo index rebuild people
```

The connection shares a bounded LRU cache across primary/catalog/table/index reads. Default capacity is 64 frames; configure `bufferPages` in `CurioConnection.Open` for another capacity. Pins prevent eviction, dirty writeback is retryable, and caller-owned snapshots remain safe after eviction. Cache lifetime is one connection/CLI invocation. See [Buffer management](BUFFER.md).

Single-column non-unique B+ trees support equality and inclusive ranges with duplicate keys, omitting nulls. Temporal ordering is semantic (datetimez by UTC instant); text ordering is ordinal. Keys are capped at 512 encoded bytes. Table mutations rebuild their indexes before reporting success. If a rebuild fails after the heap write, the row may already be persisted; dirty markers block stale indexed queries and further mutations until `index rebuild`. This is not transaction/recovery support. See [Persistent indexes](INDEXES.md).

`char`/`varchar`, incremental index maintenance, SQL execution, and transactions remain deferred.

## Relational execution

```sh
mise cli ./data/query-demo table create people id:int64 'score:int64?' name:text
mise cli ./data/query-demo table insert people int64:1 int64:10 text:Ada
mise cli ./data/query-demo query people --where score ge int64:10 --select id:person_id,name --limit 2
mise cli ./data/query-demo query people --where score is-null --explain
mise cli ./data/query-demo query people --select id:person_id,name --order-by person_id:desc --limit 2
mise cli ./data/query-demo table create items owner:int64 item:text
mise cli ./data/query-demo table insert items int64:1 text:book
mise cli ./data/query-demo query people --join left items id owner --select left.name:person,right.item:item --order-by person
```

The executor composes lazy table/explicit index scans, typed comparisons, null tests, named projections, stable multi-key ordering, nested-loop inner/left joins, and limits without parsing SQL. `--index name --lower value --upper value` selects an inclusive indexed input; null keys remain omitted. Repeated `--where` flags mean AND. `--explain` prints the bound operator tree without scanning rows.

Comparisons involving null produce unknown; filters keep true only. Incompatible operand types, unknown columns, and duplicate projection aliases fail during binding, even for empty tables or zero limits. Managed read cursors block mutations/close while active but release page pins before yielding. Limits do not prefetch an extra row. See [Relational queries](QUERIES.md), also at `/queries` in the docs site.

Sort keys specify asc/desc and first/last null placement; ties retain input order. Joins qualify columns as left.name/right.name and preserve ordered sourceIds lineage. Sort and join-right buffers default to 10,000 rows / 16 MiB accounted bytes each, with configurable budgets and explicit overflow rather than spilling. Plans expose blocking work. Read scopes protect buffered output even after child cursors finish.

Aggregation, SQL binding/execution, and automatic access-path planning remain future work. The API streams rows; CLI data output materializes results before printing so read failures do not produce partial JSON.

## Standalone PEG parser library

`src/ACM.Curio.Parsing` provides reusable typed PEG/packrat machinery with no dependencies on the database engine or CLI. It includes ordered choice, sequences, repetitions, lookahead, captures/spans, recursive rules, memoized successes/failures, diagnostics, cancellation, and explicit limits.

```sh
dotnet test src/ACM.Curio.Parsing.Tests --no-restore
```

Its 83 NUnit cases include 6,000 seeded grammar/input comparisons against an independent recognizer. The separate SQL grammar now builds syntax-only ASTs on top; binding and execution remain future work. See [PARSING.md](PARSING.md), served at `/parsing`. A separate SQL tokenizer is no longer a prerequisite; lexical rules can live in the PEG grammar.

## SQL syntax inspection

`src/ACM.Curio.Sql` is a separate syntax-only library with 117 tests and no engine dependency. It parses basic SELECT, INSERT, UPDATE, DELETE, CREATE TABLE, and DROP TABLE into immutable source-spanned ASTs. The CLI can inspect one statement without opening any database:

```sh
mise cli sql parse "CREATE TABLE people (id BIGINT NOT NULL, name TEXT NULL)"
mise cli sql parse "INSERT INTO people (id, name) VALUES (1, 'Dru'), (2, @name)"
mise cli sql parse "UPDATE people SET name = @name WHERE id = @id"
mise cli sql parse "DELETE FROM people WHERE id = @id"
mise cli sql parse "SELECT p.id, i.item FROM people p LEFT JOIN items i ON p.id = i.owner ORDER BY p.id DESC LIMIT 10"
mise cli sql parse "DROP TABLE IF EXISTS people"
```

These commands **only parse**—even DROP/DELETE never mutate data. The grammar supports named parameters, comparisons/null tests, boolean precedence, aliases, inner/left joins, ordering, limits, comments, and explicit nullability/type syntax. Char/varchar, constraints, functions/arithmetic, batches, and broad SQL compatibility remain unsupported. See the [SQL reference](SQL.md), served at `/sql`, with dedicated [SELECT](SQL-SELECT.md), [INSERT](SQL-INSERT.md), [UPDATE](SQL-UPDATE.md), [DELETE](SQL-DELETE.md), [CREATE TABLE](SQL-CREATE-TABLE.md), and [DROP TABLE](SQL-DROP-TABLE.md) pages. They use PostgreSQL-style reference sections while documenting only Curio's supported subset.

For interactive syntax inspection, restart `mise cli docs --serve` and open **http://127.0.0.1:7070/sql/playground**. Load examples, edit SQL, parse with Ctrl+Enter/⌘+Enter, inspect AST/statistics, or jump to errors. SQL remains in the editor/request memory; nothing is executed or persisted. Statement pages work without JavaScript.

## Connecting to a database

```csharp
using var connection = CurioConnection.Open("Data Source=./data/my-database");
var page = connection.Append();
var slot = page.WriteSlot("hello"u8.ToArray());
connection.Write(page);
connection.Flush();
var bytes = page.ReadSlot(slot.Index);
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

The directory initially contains just `primary.dat`. First table creation adds `catalog.dat` and an empty `table-00000001.dat`; more tables get separate numeric-ID heap files. Index creation adds `indexes.dat` and numeric-ID B+ tree files; builds use temporary files and conditional dirty markers. No WAL or manifest is added. The big-endian page and slot layout is documented in `FORMAT.md`.

## Current status

Fixed-page storage, deterministic page headers, directory-based connections, and slotted-page insert/read/update/delete are implemented. Records, tombstones, and slot metadata survive close/reopen. Mutations preserve slot IDs, immediately compact live records, and reclaim payload space without reusing deleted directory entries. Typed record encoding and typed CLI commands are implemented. Persistent schemas, the catalog, and multi-page tables with CLI access are implemented. The shared buffer cache, datetime/datetimez/duration types, and persistent equality/range indexes are implemented with CLI diagnostics. The relational executor supports scans, predicates, projections, stable ordering, nested-loop inner/left joins, bounded buffers, lineage, limits, and plans. The independent PEG/packrat library and its separate test project are implemented. The separate SQL library now parses basic CRUD and CREATE/DROP TABLE syntax without binding or execution. `char`/`varchar` and incremental index maintenance remain deferred; SQL SELECT binding and execution are next. See `NEXT_STEP.md`.

`WriteSlot` copies record bytes; `UpdateSlot(slotId, bytes)` replaces a live record, and `DeleteSlot(slotId)` deletes one. `ReadSlot` returns a read-only buffer-backed view. Retained record views keep their old bytes after an update/delete; read again by slot ID for current data. Deleted slots reject reads, updates, and repeated deletion. Async mutation wrappers are also available.

Persist modified pages explicitly with `Write` and `Flush`. The current on-disk version is **2**. Earlier version-1 pages are rejected on read and are not automatically migrated; see `FORMAT.md` for the layout and compatibility boundary.

Run checks with `dotnet test --no-restore` or `dotnet test --no-restore -c Release`. All 625 tests pass across the PEG, SQL, and database suites in both configurations; there are no remaining lesson stubs.
