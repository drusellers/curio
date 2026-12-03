# Implementation roadmap

Only future work belongs here, in intended order—not simultaneous tasks. `NEXT_STEP.md` narrows the roadmap to one engine task. Remove completed items and document shipped behavior in reference guides and decisions/evidence in [History](HISTORY.md).

## Next — SQL surface

- SELECT binding: catalog/name/alias resolution, typed parameters, wildcard expansion, and executor plans;
- SELECT execution with end-to-end result/ownership tests;
- INSERT/UPDATE/DELETE binding and execution, including honest non-transactional failure contracts;
- CREATE/DROP TABLE binding/execution and safe file/cache/catalog ownership for drop;
- future SQL syntax extensions only when explicitly scoped, with persistence and unsupported-feature tests.

## Candidate char/varchar field declarations

Dru deferred these declarations; do not assume they are aliases or supported codec tags.

- Decide whether to add `char(n)` and `varchar(n)` and where their constraints belong.
- Select the unit of length, padding/trimming, overflow behavior, comparison semantics, and physical representation.
- Specify schema/catalog encoding and compatibility without silently changing existing text.
- Add API/CLI, boundary, Unicode, exact-byte, malformed-input, and persistence tests before listing them as supported.

## Relational extensions

- explicitly scoped aggregation/grouping and distinct/set operations;
- additional join kinds and hash/index-assisted strategies;
- external spilling and top-N/order-aware optimization with visible resource contracts.

## Incremental index maintenance and extensions

- incremental B+ tree insertion splits and delete/rebalance/merge behavior;
- occupancy/min-fill and external-sort bulk-build improvements;
- evaluate uniqueness, composite/expression/prefix indexes, and overflow keys;
- explicit heap/index failure consistency and planner selection contracts.

Do not treat rebuild-on-mutation as incremental maintenance or imply transactional guarantees before implementing them.

## Durability and transactions

- transaction boundaries and atomicity;
- WAL record formats, force ordering, checkpoints, and crash recovery;
- explicit isolation and single-process concurrency policy;
- only then consider locks or MVCC.

Define atomic heap/catalog/index publication and recovery rather than treating temporary files or dirty markers as a substitute for WAL.

## Hardening and evaluation

- database-wide consistency checks and diagnostic/repair tooling, including orphan files and catalogs;
- evaluate checksums and integrity markers;
- broader crash/fault testing and repeatable demonstrations;
- benchmarks explaining memory/write-amplification trade-offs;
- file-size/offset limit hardening and migration/downgrade policies;
- document SQL and recovery as they ship.

## Deferred possibilities

Replication, sharding, distributed operation, cost-based optimization, production concurrency, broad SQL compatibility, further scalar types beyond explicit requests, and compatibility with other database formats remain outside near-term scope.
