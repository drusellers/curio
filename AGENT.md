# Agent instructions

## Purpose

Curio is a small relational database engine in .NET, built from the storage layer upward. Correctness and explainability matter more than production features or performance.

The coding harness implements production code and tests. Dru directs scope and reviews design decisions; understanding the mechanisms remains a project goal.

## Working agreement

- Inspect existing code and project records before changing behavior.
- The assistant may implement, refactor, test, and document C# code directly; learner-only implementation restrictions no longer apply.
- Define the smallest contract and its invariants before implementation.
- Keep changes focused on the current task; do not implement later database layers opportunistically.
- Explain important design decisions, physical behavior, and failure cases concisely.
- Run relevant checks and report actual results, including pre-existing failures. Do not claim completion without evidence.
- Preserve historical decisions in `HISTORY.md` rather than rewriting old entries.

## Source of truth

Read these files before giving project guidance:

1. `README.md` — purpose, boundaries, usage, and working method.
2. `NEXT_STEP.md` — the current incremental storage/engine task.
3. `HISTORY.md` — completed work and decisions already made.
4. `PLAN.md` — the long-range sequence and current priorities.

An explicit user-directed change can interrupt the current task. Record the change and its evidence, then return to the unfinished task. Test files should prove contracts; intentional lesson stubs may remain for unfinished work, but new implementation tasks should include working tests.

## Engineering constraints

- Build from storage upward: bytes, files, pages, records, catalogs, indexes, query execution, SQL, and transactions.
- Public database connections address a directory using `Data Source=<directory>`. Initially, that directory contains `primary.dat`; `CurioFile` remains the low-level page-file abstraction.
- Keep the engine local and single-process, with one exclusive connection per database and no concurrent operations on a connection for now.
- Favor BCL file streams, byte buffers, spans, and explicit numeric encoding.
- In `src/ACM.Curio`, give each class/record/struct/interface/enum a dedicated named file. Nested types may use partial scoping containers to preserve API names/accessibility; do not bundle another implementation into that container.
- Put engine column/value types in `Types/` / `ACM.Curio.Types`, and index APIs/implementation/metadata in `Indexes/` / `ACM.Curio.Indexes`. Use explicit imports in consumers; avoid root-namespace compatibility aliases or test-only global imports that hide dependency boundaries.
- Avoid ORMs, embedded database engines, database file libraries, and serializers that hide the mechanism being implemented.
- Avoid abstractions before their invariants are understood.
- Use big-endian encoding and document every on-disk layout.
- Treat offsets, file length, short reads, corruption, ownership, and flushing as first-class concerns.
- Each increment needs focused tests or another observable proof.
- Flush does not promise power-loss durability; WAL and recovery remain later work.

## Implementation workflow

1. State the goal, public contract, invariants, and failure cases.
2. Implement the smallest coherent change with focused tests.
3. Run targeted tests and the full suite when practical.
4. Review correctness, resource ownership, format compatibility, and scope.
5. Update documentation and record decisions and evidence in `HISTORY.md`.
6. Keep exactly one next engine task in `NEXT_STEP.md`. Keep `PLAN.md` forward-looking only: remove completed work from the roadmap, document shipped behavior in the relevant reference/guide, and retain decisions and evidence in `HISTORY.md`. Do not add completed-phase summaries or current-implementation inventories to the roadmap.

## Current baseline

The repository contains .NET 10 engine and parser class libraries, a CLI, and separate NUnit test projects. Fixed-page storage and page headers are implemented. Slotted-page insert/read/update/delete and immediate compaction are implemented and tested, with version 2 and compatibility limits in `FORMAT.md`. Typed record encoding supports null, int64, UTF-8 text, wall-clock datetime, offset-preserving datetimez, and elapsed duration, documented in `TYPES.md`; its record version 1 is independent of page version 2. The CLI exposes raw slots, typed records, and `docs --serve` for locally browsing bundled documentation. Markdown remains the editable source, embedded at build time rather than a separately maintained website. Tables now persist ordered schemas and nullability in a lazy `catalog.dat`, with numeric-ID heap files, table/page/slot record IDs, and CLI CRUD/scan commands; see `TABLES.md`. The shared bounded LRU cache and snapshot/pin/writeback contracts are in `BUFFER.md`. Persistent non-unique single-column B+ trees provide equality/range queries with correctness-first rebuild maintenance and fail-closed dirty markers; see `INDEXES.md`. The pull-based relational executor composes table/index scans, three-valued predicates, named projections, stable ordering, nested-loop inner/left joins, and limits with observable plans and CLI queries; see `QUERIES.md`. Sort/join-right buffers have explicit row/accounted-byte budgets; joined rows carry ordered multi-source lineage. Active source and blocking-operator scopes block managed mutations/close and release page pins before yielding. The standalone `ACM.Curio.Parsing` PEG/packrat class library has its own NUnit project and no engine/CLI dependencies; see `PARSING.md`. The separate `ACM.Curio.Sql` library parses basic CRUD and CREATE/DROP TABLE syntax into immutable source-spanned ASTs without an engine dependency; see `SQL.md`. The CLI `sql parse` route and the docs `/sql/playground` only inspect syntax and never open a database. The docs playground POST endpoint is loopback/same-origin, size/work/deadline/concurrency bounded, and has no execution/filesystem API. SQL.md is a shared reference index; each statement has its own SQL-*.md page, with examples verified against the parser. SQL SELECT binding/execution is next; char/varchar and incremental index maintenance remain deferred in `PLAN.md`; see `NEXT_STEP.md` and `HISTORY.md` for evidence rather than assuming the engine is complete.
