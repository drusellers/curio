# Durability and storage evolution roadmap

**Paused track, preserved for explicit resumption.** SQL/user-facing features are active in [FEATURES.md](FEATURES.md). Nothing here is a mandatory gate for ordinary feature work on the current supported v2 engine. Do not resume this track automatically after a feature finishes.

This roadmap contains future work only. Completed implementation, exact formats and evidence remain in [TRANSACTIONS.md](TRANSACTIONS.md), [DURABILITY.md](DURABILITY.md), [WAL.md](WAL.md), [WAL-PAGES.md](WAL-PAGES.md), [WAL-REGISTRY.md](WAL-REGISTRY.md) and [HISTORY.md](HISTORY.md). Preserve existing code/tests; pausing does not remove or activate candidate formats.

## Resume point — Lossless slotted-v3 conversion and migration preflight

This preserves the previous NEXT_STEP.md task and its acceptance contract.

### Goal

Implement bounded, in-memory slotted-v3 page parsing/conversion and explicit migration preflight against the candidate envelope and registry contracts. Keep live databases/version-2 readers and current redo/checkpoint behavior unchanged until adoption persistence/recovery is implemented.

### Contract

- Rebase the 8-byte slot metadata and directory behind the 80-byte v3 envelope, preserving every existing page number, slot index, tombstone and live record byte. Do not silently move rows or reuse/drop slots.
- Require the 68-byte capacity delta; reject oversized records or full directories/tombstone-heavy pages with file/page/capacity evidence and byte-unchanged input.
- Validate exact page/checksum/incarnation/LSN/slot/offset/padding structure, preserve detached snapshot behavior and ensure logged page LSN is distinct from retained-record/checkpoint sequence.
- Bind conversion outputs to explicit trusted file incarnation and future page-log identity, without minting commit/force/writeback authorization.
- Define bounded aggregate migration preflight: validate trusted catalogs/index descriptors/namespace and all managed pages before any adopting decision. Do not claim schema/index equivalence or filesystem ownership from codec success alone.

### Evidence

Golden layouts and conversion round-trips; maximum record/directory/tombstone cases; corrupt header/page/slot checks; wrong identity/LSN/offset rejection; unchanged bytes/IDs on refusal; limits and current-format regressions. Run Debug/Release; diagnostics remain non-writing/non-recovering.

## Following — Explicit adoption and interrupted-migration recovery

- Implement durable registry/staging ownership and collision refusal; a plausible filename or decoded frame is not ownership.
- Implement and validate the complete owned private migration page log and its digest/LSN/namespace binding.
- Force the incompatible adopting decision before the first live registry/v3 page change; force permanent incompatible checkpoint authority before decision removal. Prove no downgrade-gate gap.
- Integrate explicit live v3 I/O and registry-aware bounded diagnostics only after preflight/refusal and compatibility contracts are enforced.
- Test process exits, failed barriers, partially published namespaces/pages, repeated recovery, primary/cleanup errors, parent fencing and unchanged-data rejection. Retain v2/legacy recovery and workspace isolation until explicit adoption succeeds.

## Following — No-steal in-place WAL and buffer integration

- Implement snapshot-bound authorization covering database/file incarnation, page, exact image/digest, page LSN, frame version and committed/forced authority.
- Gate eviction, Flush, FlushFile, Dispose, append/growth, bootstrap, rebuild/replacement, DROP and direct publication paths; a MarkDirty/WriteBack hook alone is insufficient.
- Implement private spill or pre-mutation admission refusal under uncommitted cache pressure. Do not leak uncommitted live pages or add undo implicitly.
- Preserve dirty retry state and captured-version correctness on page/WAL force failures and cancellation; never treat a scalar durable-LSN high-water as authorization.
- Add persisted page-LSN redo eligibility, corruption/identity conflict checks, multi-transaction log segments and safe checkpoint/log-retention rules before advertising them.

## Platform durability and external evidence

- Windows file/directory/namespace synchronization only after native API/filesystem evidence; unsupported profiles must remain fail-closed.
- Native macOS x64 and broader filesystem/mount/device coverage beyond current evidence.
- Real storage/controller power-cut testing and certification before stronger guarantees. Native syscall success, process kills and virtualized/container runs are not power-cut certification.
- Keep synchronization failures explicit, authority retained where required, and unknown state preserved rather than guessed away.

## Later transaction/isolation work

- Extend bounded transaction coverage/ergonomics only with explicit invariants.
- Define single-process concurrency/isolation before locks or MVCC.
- Savepoints, undo and concurrent checkpoints require their own rollback/ownership/log-lifecycle contracts.
- Keep ordinary writes non-transactional unless explicit autocommit semantics are separately approved.

## Storage integrity and evaluation backlog

- Deeper index-tree and heap/index consistency diagnostics, with diagnostic and repair authority kept separate.
- Broader page integrity/checksum evaluation, crash/fault testing and repeatable demonstrations.
- File-size/offset hardening, explicit migration/downgrade policies and recovery work limits.
- Benchmarks explaining copy/read/write amplification and memory trade-offs, rather than unproven asymptotic/durability claims.

To resume: explicitly choose this track, reread the linked contracts/latest history, revalidate the baseline, and put exactly one bounded durability task into NEXT_STEP.md. Do not overwrite the feature roadmap or discard candidate-format work.
