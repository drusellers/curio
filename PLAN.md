# Implementation roadmap

This is the intended implementation sequence, not a list of simultaneous tasks. The coding harness writes production code and tests; Dru directs scope and reviews decisions. `NEXT_STEP.md` narrows the roadmap to one engine task, with explicit user-directed changes allowed before returning to unfinished work.

## Current position

- Fixed-page files and deterministic page headers are complete according to the evidence in `HISTORY.md`.
- Directory-based connections are the public database boundary: `Data Source=<directory>`, initially containing `primary.dat`. `CurioDirectory` owns path resolution, directory creation, and opening database-owned files; the connection owns the returned primary file. Keep `CurioFile` as the low-level storage primitive and preserve existing page bytes.
- Slotted-page records are partially implemented. Finish their invariants and tests next; do not treat lesson stubs as completed behavior.
- Do not add a manifest, WAL, or separate catalog file until a later feature needs one. Existing standalone files are not automatically migrated.

## Phase 0 — establish the method

**Outcome:** a small repository, a clear scope, and a habit of documenting contracts before implementation.

- use harness-led implementation and tests, with Dru directing scope;
- keep a history of evidence and decisions;
- define a local, single-process database as the first target;
- keep the initial type and SQL surface intentionally small.

## Phase 1 — physical storage

**Outcome:** persistent fixed-size pages backed by `primary.dat` inside a database directory. Flush does not yet promise power-loss durability.

- directory connection strings, create/reopen behavior, exclusive ownership, and invalid paths;
- page size, page identifiers, offsets, and file-length invariants;
- exact reads and writes, append behavior, flushing, and resource ownership;
- malformed files and invalid page requests;
- a minimal page-oriented file abstraction.

## Phase 2 — bytes and page metadata

**Outcome:** a documented, deterministic binary format.

- explicit integer and length encoding with a chosen byte order;
- page headers, version markers, page kinds, and checksums as appropriate;
- boundaries, overflow, and corrupted metadata;
- tests that inspect bytes at the format boundary.

## Phase 3 — records and slotted pages

**Outcome:** variable-length records can be inserted, read, updated, and deleted within a page.

- record representation and a deliberately small scalar type set;
- slot directories, free space, tombstones or deletion markers;
- stable record identifiers and the difference between a record ID and a byte offset;
- page compaction and full-page boundary cases.

## Phase 4 — tables and the system catalog

**Outcome:** the engine can describe and scan a table without hard-coded knowledge of every table.

- schemas, columns, types, nullability, and table identifiers;
- catalog records and bootstrapping the catalog itself;
- heap-file/table storage and sequential scans;
- insert, fetch, update, and delete semantics at the storage layer.

## Phase 5 — buffer management

**Outcome:** callers can work with pages through a bounded in-memory cache without losing persistence semantics.

- page frames, pinning, unpinning, and dirty state;
- eviction policy and what makes a page evictable;
- flushing and the distinction between cache state and file state;
- tests for repeated access, eviction, and dirty-page handling.

## Phase 6 — indexes

**Outcome:** an index can accelerate lookup while remaining consistent with table records.

- ordered keys and record identifiers;
- B+ tree node layout, search, split, and merge behavior;
- duplicate keys and range scans;
- index creation, maintenance, and recovery after a failed operation.

The first index should be smaller than a production implementation. The learning target is the invariants of a persistent balanced tree, not every optimization.

## Phase 7 — relational execution

**Outcome:** relational operations work independently of SQL text.

- table scans and index scans;
- predicates, projections, ordering, and limits;
- joins, beginning with one simple join strategy;
- a row/value model and iterator or pull-based execution contract;
- observable query plans before adding a parser.

## Phase 8 — SQL surface

**Outcome:** a small, documented subset of SQL can be translated into the relational executor.

- tokenizer and token error reporting;
- parser and a syntax tree for the supported subset;
- statements for creating tables, inserting rows, and selecting rows;
- parameter/value handling and clear unsupported-syntax errors;
- end-to-end tests from SQL text to results and persisted data.

## Phase 9 — durability and transactions

**Outcome:** the engine can explain and demonstrate what happens when work is committed or interrupted.

- transaction boundaries and atomicity at a deliberately small scope;
- write-ahead logging and log record formats;
- force ordering, checkpoints, and recovery from a simulated crash;
- isolation limitations and a clear single-process concurrency policy;
- only then consider locks or a simple MVCC design.

This phase should not be started early. Without stable page, record, and buffer invariants, transaction behavior is difficult to reason about.

## Phase 10 — consolidation

**Outcome:** the engine's complete request path and design decisions can be explained and demonstrated.

- consistency checks and diagnostic tooling;
- corruption/failure tests and repeatable demonstrations;
- benchmarks that explain trade-offs rather than chase production numbers;
- documentation of the on-disk format and supported SQL;
- a retrospective on which .NET abstractions were useful and which hid important mechanisms.

## Explicitly out of scope at first

Distributed operation, replication, sharding, a full SQL standard, a cost-based optimizer, advanced data types, production-grade concurrency, and compatibility with existing database file formats can all wait. They are useful future studies only after the core storage path is understandable and tested.
