# Curio: a relational database from the lower layers up

Curio is a learning exercise in building a small relational database management system in .NET. The goal is not to make a production database. The goal is to understand what higher-level database libraries normally hide: bytes on disk, page layouts, record placement, indexes, query execution, and durability.

The coding harness implements and tests the C# engine, with Dru directing scope and reviewing design decisions. We keep the work incremental and document the contracts, physical behavior, and evidence behind each change. The repository contains .NET 10 engine, PEG, and SQL class libraries, a CLI, and separate NUnit test projects.

## Browse the documentation

```sh
mise cli docs --serve
```

Open **http://127.0.0.1:7070/** for rendered documentation with navigation, type tables, code examples, storage layouts, and the roadmap.

The top bar links to Documentation, the SQL playground, and the [Plan visualizer](PLAN-VISUALIZER.md). Paste Curio `--explain` JSON into the visualizer to explore an expandable operator tree entirely in the browser, without uploading data or executing queries.

Start with the illustrated guides:

- [How data is stored](STORAGE.md) — values → record bytes → slots → pages → file.
- [Filesystem layout](FILESYSTEM.md) — the database directory, primary/catalog/table files, ownership, and page offsets.
- [Page anatomy](PAGES.md) — step-by-step SVGs showing headers, slot entries, free space, and record placement.

The SVGs are bundled, responsive, and available at full size from each guide. No database path is required and no user database is opened. Stop with **Ctrl+C**.

Use `mise cli docs --serve --port 8080` to choose another port. The server binds only to IPv4 loopback and serves bundled pages plus bounded, same-origin SQL parse/explain APIs. The [SQL playground](SQL-PLAYGROUND.md) at `/sql/playground` edits SQL, inspects ASTs/errors/statistics, and explains SELECT (including inner/left joins) using the real binder against a fixed demo schema. Explain creates and removes an isolated empty temporary catalog; it never executes the query, reads rows, or opens your databases. There are no user-database or arbitrary filesystem endpoints. If the port is occupied, it reports an error rather than selecting another port silently.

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
| `NEXT_STEP.md` | The one active task: SELECT COUNT aggregates (planned, not implemented). |
| `HISTORY.md` | A chronological record of completed lessons, evidence, and decisions. |
| [PLAN.md](PLAN.md) | Roadmap index: features active, advanced durability paused. |
| [FEATURES.md](FEATURES.md) | Active SQL syntax, execution and user-facing feature roadmap. |
| [DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md) | Preserved storage/durability backlog and exact v3 preflight resume point. |
| [FORMAT.md](FORMAT.md) | The on-disk page/record layouts and slot API contract. |
| [TYPES.md](TYPES.md) | Supported scalar types, ranges, limits, APIs, and CLI syntax. |
| [TABLES.md](TABLES.md) | Table schemas, catalog bootstrap, heap rows, IDs, CLI, and failure boundaries. |
| [AUDIT.md](AUDIT.md) | Read-only catalog history/file ownership, uncertainty, work limits, and non-creating CLI. |
| [BUFFER.md](BUFFER.md) | Shared LRU cache, pins, dirty writeback, view lifetime, and counters. |
| [INDEXES.md](INDEXES.md) | B+ tree queries, incremental split/merge maintenance, explicit rebuild repair and failure markers. |
| [HEAP-CHECK.md](HEAP-CHECK.md) | Bounded read-only page/slot/record/schema validation. |
| [TRANSACTIONS.md](TRANSACTIONS.md) | Isolated bounded transactions, page-delta redo/checkpoints, and durability limits. |
| [WAL.md](WAL.md) | Page-delta record formats, global LSNs, checkpoint authority and recovery limits. |
| [WAL-PAGES.md](WAL-PAGES.md) | Candidate v3 envelope and no-steal/migration contract; not an enabled live format. |
| [WAL-REGISTRY.md](WAL-REGISTRY.md) | Tested registry/adoption/checkpoint metadata formats and eligibility; no live activation. |
| [DURABILITY.md](DURABILITY.md) | Ownership proof/recovery state machine, crash tests and remaining directory-sync design. |
| [QUERIES.md](QUERIES.md) | Scans, predicates, projections, ordering, joins, budgets, plans, and cursor ownership. |
| [PARSING.md](PARSING.md) | Standalone PEG/packrat primitives, memoization, diagnostics, limits, and tests. |
| [SQL.md](SQL.md) | SQL reference index, shared lexical/grammar/resource rules, and per-statement pages. |
| [SQL-PLAYGROUND.md](SQL-PLAYGROUND.md) | Browser syntax editor, examples, diagnostics, ASTs, statistics, and operating limits. |

Start with `NEXT_STEP.md` and the active [feature roadmap](FEATURES.md). Advanced durability is [paused, not lost](DURABILITY-ROADMAP.md), and is not a prerequisite for new SQL/CLI features. The first proposed slice is COUNT(*) / COUNT(column); roadmap examples are not supported syntax until implemented. Work one slice at a time unless Dru redirects; do not automatically return to the paused track.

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

Single-column non-unique B+ trees support equality and inclusive ranges with duplicate keys, omitting nulls. Temporal ordering is semantic (datetimez by UTC instant); text ordering is ordinal. Keys are capped at 512 encoded bytes. Table mutations apply incremental leaf/path deltas (splits, redistribution, merges and root changes) before reporting success; unchanged semantic keys are not rewritten. If maintenance fails after the heap write, the row may already be persisted; dirty markers block stale indexed queries/further row mutations until explicit `index rebuild`. Ordinary writes remain non-transactional; an explicit bounded transaction wraps working-copy changes in a page-delta redo/checkpoint publication decision. See [Persistent indexes](INDEXES.md).

`char`/`varchar`, advanced index extensions, in-place buffer-pool WAL/persisted page LSNs and certified power-loss durability remain deferred. Incremental core maintenance and explicit bounded transactions are now available; DROP TABLE remains a separate owned-file removal route.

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

Aggregation, broader SQL binding/execution, and automatic access-path planning remain future work. The API streams rows; CLI data output materializes results before printing so read failures do not produce partial JSON.

## Standalone PEG parser library

`src/ACM.Curio.Parsing` provides reusable typed PEG/packrat machinery with no dependencies on the database engine or CLI. It includes ordered choice, sequences, repetitions, lookahead, captures/spans, recursive rules, memoized successes/failures, diagnostics, cancellation, and explicit limits.

```sh
dotnet test src/ACM.Curio.Parsing.Tests --no-restore
```

Its 83 NUnit cases include 6,000 seeded grammar/input comparisons against an independent recognizer. The separate SQL grammar builds syntax-only ASTs on top; the execution adapter described below binds SELECT, INSERT, UPDATE, DELETE, CREATE TABLE, and DROP TABLE without changing parser independence. See [PARSING.md](PARSING.md), served at `/parsing`. A separate SQL tokenizer is no longer a prerequisite; lexical rules can live in the PEG grammar.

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

For interactive syntax inspection, restart `mise cli docs --serve` and open **http://127.0.0.1:7070/sql/playground**. Load examples, edit SQL, parse with Ctrl+Enter/⌘+Enter, or click **Explain SELECT** to inspect a bound plan and result columns against the built-in demo schema. Jump to syntax or binding errors. SQL remains in editor/request memory; no query is executed or persisted. Statement pages work without JavaScript.

## SQL SELECT execution

```sh
mise cli ./data/tables-demo sql execute "SELECT p.id, p.name AS person FROM people p WHERE p.id >= 1"
mise cli ./data/tables-demo sql execute "SELECT * FROM people" --explain
mise cli ./data/tables-demo sql execute "SELECT id, name FROM people WHERE id >= @minimum ORDER BY name LIMIT 2" --param minimum int64:1
```

`ACM.Curio.Sql.Execution` references the independent SQL parser and the engine, binding table/column names, aliases, wildcards, typed named parameters, exact int64/text/NULL literals, and WHERE predicates into existing scan/join/filter/sort/projection/limit plans. Literal projections require names (`1 AS one`); duplicate output names require distinct aliases. Comparisons have no implicit coercion and retain three-valued null semantics. SELECT does not perform logical writes, but database opening still creates a missing directory/primary file like other database commands.

Supply parameters with repeated `--param name typed-value` flags or an immutable-value snapshot through the C# binder. Names are ordinal-ignore-case; missing, duplicate, and unused bindings fail before rows are read. All scalar types are supported without coercion; SQL null stays untyped. See [parameter rules and C# examples](SQL-SELECT.md#typed-parameter-bindings). ORDER BY resolves unqualified output aliases before input names, supports non-projected input columns, and defaults to stable ASC / NULLS LAST ordering. LIMIT accepts unsigned literals or non-null int64 parameters in 0..int.MaxValue; zero validates but reads no rows. Sort consumes all filtered input within explicit row/accounted-byte budgets (`--buffer-rows` / `--buffer-bytes`), even with a small positive limit. See [ordering and limit contracts](SQL-SELECT.md#ordering-limits-and-sort-budgets). INNER/LEFT joins bind left-to-right with ambiguity/alias checks, bounded right buffers, and preserved null padding/lineage. Bare input columns must be unique; wildcard/default output names remain bare and require explicit aliases on collision. See [join scopes and budgets](SQL-SELECT.md#joins-and-source-scopes). CLI buffer flags apply independently to each sort/join-right buffer. Syntax inspection remains database-free; playground Explain binds only against its fixed demo schema, never this database. See [SELECT execution](SQL-SELECT.md#single-table-execution) for CLI errors, C# usage, ownership, naming, and resource limits.

## Explicit SQL INSERT execution

```sh
mise cli ./data/tables-demo sql insert "INSERT INTO people (id, name) VALUES (10, @name), (11, NULL)" --param name 'text:Dru 👋'
mise cli ./data/tables-demo sql insert "INSERT INTO people (id, name) VALUES (12, 'Ada')" --explain
```

`sql execute` stays SELECT-only; `sql insert` explicitly opts into **non-transactional writes**. `SqlInsertBinder.Bind` captures typed values, maps/reorders columns, fills omitted nullable fields with NULL, and validates all rows/schema/record sizes/current index-key restrictions before writing. `--explain` only validates and describes the command. Commands are single-use and revalidate ownership/index restrictions before execution; later I/O or post-heap index failures can still leave a prefix and an uncertain failing row, without rollback. Success returns affected rows and physical record IDs; execution errors report the acknowledged prefix and uncertainty before cleanup. Inspect/reconcile actual data and dirty indexes before retrying. See [INSERT contracts, C# examples, and failure reporting](SQL-INSERT.md).

## Explicit SQL UPDATE execution

```sh
mise cli ./data/tables-demo sql update "UPDATE people SET name=@name WHERE id=@id" --param name 'text:Dru 👋' --param id int64:1
mise cli ./data/tables-demo sql update "UPDATE people SET name=NULL" --explain
# Deliberately target every live row (only if name is nullable):
mise cli ./data/tables-demo sql update "UPDATE people SET name=NULL" --all
```

`SqlUpdateBinder.Bind` validates names/types/parameters without heap-row reads. Single-use execution captures matching IDs and simultaneous original-row assignments within explicit replacement row/byte budgets, releases read cursors, and preflights the full batch—including combined same-page growth—before writing. Physical IDs do not change. No-WHERE CLI execution requires `--all`; `WHERE TRUE` can still target every row without that flag. Explain is metadata only, not a target preview or page-capacity guarantee. I/O/index failures can still leave completed/uncertain effects without rollback; structured errors report the phase and IDs before cleanup. See [UPDATE contracts, budgets, lifetime, and failure reporting](SQL-UPDATE.md).

## Explicit SQL DELETE execution

```sh
mise cli ./data/tables-demo sql delete "DELETE FROM people WHERE id=@id" --param id int64:1
mise cli ./data/tables-demo sql delete "DELETE FROM people" --explain
# Deliberately delete all live rows, not the table or its heap pages:
mise cli ./data/tables-demo sql delete "DELETE FROM people" --all
```

`SqlDeleteBinder.Bind` validates table/predicate/typed parameters without target-row reads. Single-use execution captures stable matching IDs within row/accounted-byte budgets, releases the read cursor, preflights all live/owned targets and current index restrictions, then calls the existing tombstone/compaction/index-maintenance path in captured order. IDs cost 88 accounted bytes each, independent of payload size; budget overflow deletes nothing. Survivor IDs are stable, deleted IDs remain tombstones, and pages are not dropped or slots reused. No-WHERE CLI execution requires `--all`; broad predicates can still select every row. Explain is metadata only; I/O/index failures can still leave completed/uncertain effects without rollback. See [DELETE contracts, budgets, lifetime, and error reporting](SQL-DELETE.md).

## Explicit SQL CREATE TABLE execution

```sh
mise cli ./data/tables-demo sql create "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)" --explain
mise cli ./data/tables-demo sql create "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)"
mise cli ./data/tables-demo sql create "CREATE TABLE IF NOT EXISTS people (id BIGINT NOT NULL, name TEXT)"
```

`SqlCreateTableBinder.Bind` validates the complete declaration without creating catalog/heap files or reserving an ID. SQL omitted nullability means nullable; the low-level API/CLI default remains NOT NULL. Valid IF NOT EXISTS requests leave an existing schema unchanged and return its actual definition, not a compatibility assertion. Single-use Execute rechecks current state before the existing catalog-bootstrap/heap-create/catalog-definition write sequence. I/O failures can leave partial files/metadata or dirty definitions that flush later, with no rollback or automatic recovery. Explain is metadata-only; Parse/docs tools still never execute DDL. See [CREATE TABLE defaults, limits, lifetime, and effects](SQL-CREATE-TABLE.md).

## Explicit SQL DROP TABLE execution

```sh
mise cli ./data/tables-demo sql drop "DROP TABLE people" --explain
# Destructive: remove the table and its registered indexes, not the database directory.
mise cli ./data/tables-demo sql drop "DROP TABLE people"
mise cli ./data/tables-demo sql drop "DROP TABLE IF EXISTS people"
```

`SqlDropTableBinder.Bind` captures target identity and preflights catalog/file ownership without scanning heap/tree contents. Single-use Execute rejects a same-name replacement, recollects current registered indexes, retires metadata before deleting owned files, and never touches unrelated/unregistered files. DROP requires no active readers and a clean/unpinned cache; stale handles/bound queries/DML reject use afterward. Catalog roots upgrade to version 2 before signed-ID retirement, preserving consumed IDs across reopen so replacements never reuse them; older binaries fail closed. Explain never retires/deletes, IF EXISTS is not orphan cleanup, and partial failures report metadata/file uncertainty without rollback/retry/recovery. See [DROP TABLE contracts and effects](SQL-DROP-TABLE.md).

## Read-only database ownership audit

```sh
mise cli ./data/demo audit
mise cli ./data/demo audit --max-files 4096 --max-pages 256 --max-definitions 10000
```

This route opens only an existing physical directory/primary file, read-only and exclusively; it never creates a database. It reports live/retired metadata, consumed-ID high-water history, registered/missing/retired/unregistered files, dirty markers, temporary builds, and ambiguous/corrupt ownership without repairing anything. Incomplete metadata means unknown ownership, not inferred safe cleanup. Connected `connection.AuditOwnership()` requires a clean/unpinned cache and no active readers, reads disk without cache I/O/writeback, and reports DROP quarantine without clearing it. Exit 1 with JSON means findings/incomplete inspection, not a failed repair. No row/tree contents are checked and no full integrity/recovery guarantee is implied. Root/ancestor links are rejected; use a physical path. See [audit scope, limits, APIs, and caveats](AUDIT.md).

## Heap checks and explicit transactions

```sh
mise cli ./data/demo check-heap people --max-pages 10000 --max-slots 100000 --max-bytes 40960000
mise cli ./data/demo sql transaction \
  "UPDATE people SET name='Grace' WHERE id=1" \
  "DELETE FROM people WHERE id=2"
```

Heap validation is read-only/non-creating and checks live schema/page/slot/record contents with physical issue locations; it is not an index consistency check. Explicit transactions isolate work on `transaction.Connection`, block parent operations, and commit a forced page-delta redo decision before publishing changed catalog/heap/index chunks, preserving unchanged-page digests and durable checkpoint/LSN authority. Rollback before decision leaves live data unchanged; interrupted decided publication is replayed on normal reopen. Defaults/hard bounds are 1,024 managed names / 64 MiB images; raw primary writes, nested transactions, persisted per-page LSNs/in-place buffer-pool WAL and certified power-loss durability remain outside this scope. See [page redo and checkpoint contracts](WAL.md). A forced ownership intent precedes copying, so known uncommitted work can be safely aborted even with a torn prepare; original errors survive secondary cleanup failure and the parent remains fenced when recovery is needed. macOS/Linux file/directory barriers now enforce ownership, decision, publication and cleanup ordering; failed/unsupported calls fail closed. Native/container tests are not power-cut certification, and Windows transaction synchronization remains unsupported. See [persistence states and synchronization policy](DURABILITY.md). Ordinary SQL/DML/DDL routes do not become implicitly transactional. See [heap validation](HEAP-CHECK.md) and [transaction/recovery contracts](TRANSACTIONS.md).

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

The directory initially contains just `primary.dat`. First table creation adds `catalog.dat` and an empty `table-00000001.dat`; more tables get separate numeric-ID heap files. Index creation adds `indexes.dat` and numeric-ID B+ tree files; builds use temporary files and conditional dirty markers. Explicit transactions add forced transaction.claim/transaction.intent ownership records before bounded transaction-work GUID directories and transaction.prepare/transaction.redo journals, plus permanent wal.checkpoint metadata after a committed publication; ordinary operations create none. Normal connection open replays a valid decided journal before data access; read-only audit/check-heap never recover. The big-endian page and slot layout is documented in `FORMAT.md`.

## Current status

Fixed-page storage, deterministic page headers, directory-based connections, and slotted-page insert/read/update/delete are implemented. Records, tombstones, and slot metadata survive close/reopen. Mutations preserve slot IDs, immediately compact live records, and reclaim payload space without reusing deleted directory entries. Typed record encoding and typed CLI commands are implemented. Persistent schemas, the catalog, and multi-page tables with CLI access are implemented. The shared buffer cache, datetime/datetimez/duration types, and persistent equality/range indexes are implemented with CLI diagnostics. The relational executor supports scans, predicates, projections, stable ordering, nested-loop inner/left joins, bounded buffers, lineage, limits, and plans. The independent PEG/packrat library and its separate test project are implemented. The separate SQL library parses basic CRUD and CREATE/DROP TABLE syntax without an engine dependency. The execution adapter supports SELECT projection, typed named parameters, INNER/LEFT joins, WHERE, ORDER BY, and LIMIT. INSERT VALUES now has a separate prevalidated single-use command and explicit CLI write route. `char`/`varchar` and advanced index extensions remain deferred; UPDATE now has a separate single-use command, bounded target capture/page preflight, and explicit CLI route. DELETE now has an explicit single-use write route, bounded ID capture, whole-batch preflight, and conservative effects reporting. CREATE TABLE now has an explicit single-use route, SQL-nullable default, validated IF NOT EXISTS no-op, and conservative catalog/heap failure reporting. DROP TABLE now has identity-bound execution, versioned catalog retirement/ID non-reuse, clean-cache ownership, stale-handle invalidation, and explicit partial-effect reporting. Read-only catalog/file ownership audit is implemented with a non-creating CLI, bounded independent metadata reads, explicit unknown/incomplete states, and no repair/writeback. Bounded read-only heap integrity validation, incremental index split/merge maintenance and bounded explicit whole-file redo transactions/reopen recovery are now implemented. Validated intent ownership now handles torn preparations and interrupted private cleanup without guessing; unknown claims/legacy preparations remain fail-closed. Supported macOS/Linux directory barriers are implemented with explicit failure/profile reporting and cross-platform integration evidence. Page-delta redo/global LSNs and durable checkpoints are implemented; persisted page-header LSNs/in-place buffer-pool WAL, Windows transaction synchronization and hardware power-loss certification remain future work in the [paused durability roadmap](DURABILITY-ROADMAP.md). Active SQL/user-facing work is in [FEATURES.md](FEATURES.md); see `NEXT_STEP.md`.

`WriteSlot` copies record bytes; `UpdateSlot(slotId, bytes)` replaces a live record, and `DeleteSlot(slotId)` deletes one. `ReadSlot` returns a read-only buffer-backed view. Retained record views keep their old bytes after an update/delete; read again by slot ID for current data. Deleted slots reject reads, updates, and repeated deletion. Async mutation wrappers are also available.

Persist modified pages explicitly with `Write` and `Flush`. The current on-disk version is **2**. Earlier version-1 pages are rejected on read and are not automatically migrated; see `FORMAT.md` for the layout and compatibility boundary.

Run checks with `dotnet test --no-restore` or `dotnet test --no-restore -c Release`. The PEG, SQL, and database suites include end-to-end SELECT/join coverage; see `HISTORY.md` for recorded results. There are no remaining lesson stubs.
