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
6. Keep exactly one next engine task in `NEXT_STEP.md`; update `PLAN.md` when scope or sequence changes.

## Current baseline

The repository contains a .NET 10 class library and NUnit test project. Fixed-page storage and page headers are implemented. Slotted-page records are partially implemented with unfinished tests; see `NEXT_STEP.md` and `HISTORY.md` for evidence rather than assuming the engine is complete.
