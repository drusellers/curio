# Bounded single-writer transactions and redo recovery

An explicit transaction uses an isolated working copy and a forced **page-delta redo journal** and persistent checkpoint before publishing live catalog/heap/index changes. Ordinary table/SQL write commands remain non-transactional unless explicitly run through this API/batch route.

> **Scope:** bounded single-writer table/catalog/index transactions and interrupted-publication/process-crash recovery. This is not page-level physiological WAL, concurrent MVCC, savepoints, or certified power-loss durability. Supported macOS/Linux policies now enforce file and directory synchronization ordering. This is still not hardware power-loss certification; Windows/untested transaction profiles fail closed. See DURABILITY.md for precise support/evidence.

## API and CLI

```csharp
using var transaction = connection.BeginTransaction();
var table = transaction.Connection.OpenTable("people");
// Use transaction.Connection for reads, tables, indexes and SQL binders.
table.Insert(record);
transaction.Commit();
```

The parent connection and its existing operational handles are blocked while a transaction is active. The workspace has a separate exclusive connection; nested transactions and raw primary writes/leases are rejected. Transactional SELECT is available through the C# query/binder API. Use committed schemas/IDs after commit, not discarded workspace handles. A rollback discards uncommitted allocations: record IDs returned inside a rolled-back transaction must be discarded and can be reused by later work. Committed DROP retirement history still preserves consumed IDs.

```sh
mise cli ./data/demo sql transaction \
  "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)" \
  "INSERT INTO people VALUES (1, 'Ada')"

mise cli ./data/demo sql transaction \
  "UPDATE people SET name='Grace' WHERE id=1" \
  "DELETE FROM people WHERE id=2"
```

The batch accepts 1..64 parsed INSERT/UPDATE/DELETE/CREATE TABLE/DROP TABLE statements, no SELECT/parameters/options besides trailing `--all` when at least one UPDATE/DELETE omits WHERE. Without that flag an unfiltered write is rejected before opening storage. A broad WHERE can still match everything. Every statement is parsed/type-of-statement checked before opening the database. SQL BEGIN/COMMIT/ROLLBACK syntax is not introduced. CLI emits buffered results only after commit, never partial success stdout. A pre-decision statement failure rolls the workspace back and reports `rollbackPerformed: true`; after a recorded commit decision it reports recovery-required, not rollback. Statements' ordinary exception effects refer to the workspace until publication, not live files.

## Begin, isolation and budgets

Begin requires a complete clean [ownership audit](AUDIT.md), no readers/pins/dirty frames, no quarantine/findings, and a physical non-linked root. Before creating any workspace or copying files, it forces a checksummed `transaction.claim` ownership record and atomically publishes it as `transaction.intent`. It then copies only canonical table/catalog/index/marker files into that identified private `transaction-work-<32 GUID>` directory. Ownership/abort/redo states and non-recursive cleanup are specified in [DURABILITY.md](DURABILITY.md). Unrelated live-root files and raw primary.dat content are neither copied nor changed. A workspace primary file is only its own lock. Existing primary raw pages remain outside transaction scope.

The transaction is serializable by exclusion: one owning primary lock, a stable private copy, no parent operations and no second connection. It is not MVCC or a lock manager. Work is in a disposable private directory; failed statements do not automatically abort it in the C# API. Inspect/fix deliberately or rollback. The CLI wrapper aborts its batch on any statement failure.

`CurioTransactionBudget` defaults/hard bounds are at most 1,024 managed file names and 64 MiB of aggregate file images. Limits are checked before cloning and before decision; the union of original and resulting names must also fit. Metadata audit limits still apply. A pre-decision budget/ownership failure allows rollback. Staged copies, after-image arrays, journal encoding/checksum buffers, metadata and caller snapshots are additional allocations; this is not a CLR memory cap or large-database design.

## Commit decision and publication

1. Reject active workspace readers/pins, explicitly flush its buffered writes, and verify coherent ownership. Successful retired-ID quarantine is allowed only for retired definitions; dirty markers/orphans/unsafe paths/incomplete metadata are not.
2. Capture bounded working images and compare them against the locked parent. Journal changed/new 4096-byte chunks, retained-chunk digests, final lengths and deletions. No arbitrary paths, primary.dat, directory trees or unrelated files enter the journal.
3. Dispose the workspace connection. Write `transaction.prepare` exclusively; append SHA-256 and a commit footer, then force its complete bytes using the selected native file synchronization profile.
4. Atomically rename preparation to `transaction.redo` in the same directory. **That rename records the commit decision**, even though Commit may not have returned. From that point rollback is forbidden; failure means committed/in-doubt publication, not an aborted transaction. Force the root directory before the first live mutation. Recovery also re-forces redo content and its directory entry before replay.
5. Clear the parent's clean cache, validate every retained chunk before mutation, write changed chunks at their offsets, apply final lengths and unlink listed deletions. Force all resulting files, including retained ones. Validate every current target is regular/non-linked before starting. Force the root namespace after all images/deletions, before removing recovery authority. The original primary lock excludes observers through managed APIs during partial publication.
6. Write/force and atomically publish/force the checkpoint before removing any authority. Validate and non-recursively remove only this journal's private workspace, remove its matching intent, force workspace/intent removal, delete and force redo removal last, release the parent transaction gate, and advance its table-handle generation. Existing table/query handles must be reopened after successful publication; closed workspace handles reject use. Original parent handles remain usable after rollback.

Page-delta journaling/publication reduces write amplification while retaining whole-file workspace copying/comparison. It covers catalog creation/retirement, heap data, index nodes/descriptors and namespace changes. Global record/commit LSNs and durable checkpoint authority are implemented; database pages do not yet contain persisted page LSNs, and the buffer pool is not an in-place physiological WAL system. See [Page redo and checkpoints](WAL.md). No index dirty marker is treated as a transaction log. The journal is retained if publication/cleanup fails after decision. Parent operations fail closed until it is closed/reopened. Dispose never undoes a recorded decision. Pre-decision rollback/dispose abandons only private cache/files, without flushing dirty private pages into the live database.

## Legacy journal format

All integers are explicit signed big-endian. Names are bounded UTF-8 strings (`int32 byte_length`, bytes), validated against canonical managed numeric filenames; workspace names must match the private GUID grammar. No serializers infer ownership or paths.

```text
8 bytes: CURTXN01
string:  transaction-work-<32 GUID>
int32:   entry count (0..1024)
repeat:
  string: canonical relative managed filename
  int64:  -1 deletion, otherwise image byte length
  bytes:  complete image when length >= 0
32 bytes: SHA-256 of every preceding payload byte
8 bytes: COMMIT01
```

The reader caps journal length to 64 MiB plus 1 MiB framing overhead, total image bytes to 64 MiB, validates exact end consumption/checksum/footer/version, unique safe names, size bounds and page-image alignment **before publishing any entry**. The SHA detects corruption; it is not authentication against a hostile local administrator. Journals/workspaces contain complete plaintext database images; apply filesystem access controls and do not treat them as encrypted or secret-safe artifacts. Malformed/torn/unsupported journals fail closed with no inferred repair or path traversal.

## Reopen/recovery and failure cases

Normal `CurioConnection.Open` acquires the exclusive primary lock and performs recovery **before** constructing catalog/index/cache access. A complete valid redo journal is authoritative: validate checkpoint eligibility and replay pending page/namespace records (or legacy images) idempotently, force images, validate/clean its private workspace without following unknown entries, persist/force checkpoint authority, remove a matching intent, then remove the journal last. An exactly matching checkpoint instead proves publication already completed: recovery re-forces it and finishes cleanup without replaying stale writes. Thus even SELECT/info/open can finish a previously decided commit. A failed recovery keeps the journal and fails the open; releasing the ownership lock permits a deliberate retry after correcting I/O conditions.

A valid published intent with no redo identifies an uncommitted transaction before any copy: recovery safely aborts its known private workspace and optional preparation, even if preparation contents are empty/torn/corrupt, without decoding them. The intent is removed last on abort. A complete unused claim can be removed only if its workspace does not exist; an incomplete/corrupt claim fails closed and cannot have authorized workspace creation. Unknown directories are never claimed from a name alone. For legacy no-intent transactions, only a complete validated preparation identifies cleanup ownership; a torn legacy preparation still fails closed. Conflicting or mismatched control records fail before live publication.

Read-only `audit` and `check-heap` never recover or decode journal content. They report journal/workspace entries and may observe partial publication; do not infer a consistent committed database from such disk observations. They do not open a mutating recovery connection. A valid committed journal can redo torn live files on reopen. A damaged journal cannot provide that guarantee; preserve files and inspect rather than deleting it blindly.

`CurioTransactionException` reports phase, `CommitDecisionRecorded`, `RecoveryRequired`, preserved primary `InnerException` and separate optional `CleanupFailure`. Failed abort cleanup can require recovery even without a commit decision; it fences the parent rather than releasing a usable connection with unresolved owned state. CLI rollback is not marked complete when cleanup remains pending. After decision, earlier file publications may already be persisted and an unacknowledged transaction can become visible during recovery. There is no per-file undo or safe rollback of a decided commit. Pre-decision operation errors can leave partial *workspace* changes only. `FailedBarrier`/`CleanupBarrier` identify native barrier failures where applicable. Transaction success JSON reports commitLsn and its synchronization profile and an always-false `powerLossCertified` flag. Supported-platform normal Open forces even a clean namespace before access, so cold opens can fail on a directory synchronization error; read-only diagnostics do not sync or recover. The primary remains exclusive throughout the live operation; caller-owned streams/read cursors/leases must be released before ending work.

## Explicit limitations / still to do

- Selected file/directory barriers are implemented for macOS/Linux x64/ARM64; unsupported/failed calls fail closed. **Power-loss durability/atomicity is not certified.** Native calls, containers and process-kill tests are not power-cut evidence. Windows transaction synchronization remains unsupported.
- No persisted per-page LSNs, in-place buffer-pool WAL enforcement, multi-transaction log segments, undo records, speculative salvage of unidentified/corrupt authority records, checksummed database pages, savepoints, nested transactions, multi-writer isolation, locks, MVCC or distributed recovery.
- Ordinary standalone SQL/DML/DDL and direct low-level file writes do not become automatically transactional. No transaction API covers raw primary-page mutation or external edits bypassing ownership.
- Whole-file copying/image buffering and conservative clean ownership preconditions intentionally bound this first implementation to small databases.
- Data/metadata integrity is not inferred from an image checksum; [heap validation](HEAP-CHECK.md) and deeper index/heap equivalence checks remain separate diagnostics.

Recovery ownership, implemented synchronization profiles/barriers and remaining power-loss certification requirements are detailed in [DURABILITY.md](DURABILITY.md). The new control protocol reserves transaction.claim/intent in addition to prepare/redo; do not downgrade while control state remains.

See [incremental indexes](INDEXES.md), [file format](FORMAT.md), [ownership audit](AUDIT.md), and the forward work in [PLAN.md](PLAN.md).
