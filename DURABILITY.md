# Transaction persistence states and synchronization barriers

Roadmap status: advanced durability work is **paused and preserved** in [DURABILITY-ROADMAP.md](DURABILITY-ROADMAP.md). [FEATURES.md](FEATURES.md) is the active SQL/user-facing track. The contracts and implementation boundaries below remain unchanged.

This document specifies the recovery state machine and implemented file/directory synchronization policy on supported macOS/Linux x64/ARM64 platforms. Unsupported/failed barriers are operation failures, never weak fallback successes. **Native syscall success, process exits, container tests and restart evidence are not hardware power-cut certification.** `CurioDurability.PowerLossCertified` remains false. Page-delta redo, global record/commit LSNs and bounded durable checkpoints are now implemented in [WAL.md](WAL.md); persisted page-header LSNs/in-place buffer-pool WAL remain unfinished.

## Ownership before workspace creation

A transaction first reserves an unpredictable workspace name after checking it is absent under the exclusive primary lock. It writes `transaction.claim` with CreateNew, drains the managed buffer and forces the complete ownership bytes, then atomically renames it to `transaction.intent`. **No workspace directory or copy is created before that rename succeeds.**

The fixed 97-byte ownership record is:

```text
8 bytes:  CURINT01
49 bytes: ASCII transaction-work-<32 GUID>
32 bytes: SHA-256 of the preceding 57 bytes
8 bytes:  OWNED001
```

Exact length, identity/version/footer/checksum and workspace grammar are validated. The record proves which private workspace this transaction is allowed to clean; filenames alone never confer that authority. Checksums detect corruption, not a hostile local administrator. The primary lock and no-concurrent-operations contract remain mandatory. Root/target filesystem races outside that protocol are not sandboxed.

`transaction.claim`, `transaction.intent`, `transaction.prepare`, and `transaction.redo` are reserved names. Never downgrade binaries while transaction control state remains: older binaries may not understand the ownership protocol, and never downgrade after checkpoint adoption: new journals use CURTXN02 and permanent wal.checkpoint authority. Complete legacy CURTXN01 journals remain readable before checkpoint adoption. The new reader still handles complete legacy journals without an intent; a torn legacy preparation has no independent proof and remains fail-closed.

## Recovery state table

All control paths must be regular/non-linked. A claim plus an intent, a redo plus a prepare, or a claim plus either journal is a conflict and fails before live publication.

| Observed state | Authority and action |
| --- | --- |
| No control record | Do not claim/delete orphan workspace directories; read-only audit reports them. |
| Empty/partial/corrupt/unsupported claim only | Fail closed. No workspace could have been created by this protocol before a valid intent. Do not infer an identity from a prefix. |
| Complete valid claim only | If its workspace path is absent, remove just the unused claim. An unexpected existing workspace is not claimed or deleted. |
| Complete valid intent, no redo | Abort its known workspace and optional prepare, even if the prepare bytes are empty/torn/corrupt. No decision rename means live publication could not have begun under the process-crash contract. The preparation payload is not decoded or guessed. |
| Complete valid redo, optional matching valid intent | Validate the entire redo, control-state agreement and workspace cleanup paths before live publication; replay every image/deletion idempotently, then clean the known workspace and intent, and delete redo last. |
| Redo invalid, owner invalid/mismatched, conflicting controls, unsafe target/workspace | Fail closed before new live publication. Preserve artifacts for diagnosis; do not select the most convenient record. |
| Complete legacy prepare with no owner/redo | Validate its full payload/checksum/name before aborting its identified workspace; a torn legacy preparation fails closed. |

An intent may identify a not-yet-created or already-cleaned workspace. Both are safe absent paths, not requests to create it. An abort removes its optional prepare and the intent **after** private cleanup. A decided commit/recovery removes the intent before deleting redo **last**. Therefore dying during cleanup always retains either a valid abort authority or a redo authority; recovery can repeat with a partially cleaned workspace or no workspace at all.

## Non-recursive cleanup

Workspace cleanup first validates the whole immediate inventory within a bounded entry cap. Only regular `primary.dat`, canonical managed table/catalog/index/marker names and known index-build temporary names are allowed. Unknown files, nested directories and links are preserved and block cleanup. No recursive Directory.Delete is used. After validation, files are unlinked individually and the empty directory is removed. A later failure/exit can leave a prefix deleted, but the surviving ownership/redo record permits idempotent retry.

On recovery, this path validation happens before any live replay. It does not authorize deleting unrelated root files or following a link. The private namespace and validated record are not authentication against malicious users with arbitrary write access to the database directory.

## Exceptions and parent lifetime

Returned I/O failures are tested at the same boundaries as process exits. A primary exception remains `CurioTransactionException.InnerException`. If cleanup also fails, `CleanupFailure` preserves that separate exception; it never replaces the primary cause. `RecoveryRequired` can be true **without a commit decision** when aborted private state could not be cleaned. The parent is fenced until close/reopen retries the known abort, just as a decided but incompletely published commit is fenced for redo.

Begin/copy failures receive the same protection even though no transaction object was returned. If disposing a parent with active work itself reports a rollback-cleanup failure, it retains primary ownership; release interfering resources/correct the error and retry Dispose before attempting a new connection. The parent never becomes a usable live-data connection merely because cleanup failed. Rollback first rejects active scopes/leases without consuming retryable work; a subsequent cleanup failure retains authority and fences the parent. A recorded commit still cannot be rolled back. CLI errors report decision, recovery requirement, primary cause/phase and secondary cleanup where available; they do not falsely report completed rollback when cleanup remains pending. Read-only diagnostics enumerate these control files but never read their payloads, recover, or clear them.

## Implemented force ordering

`CurioDurability` drains managed file buffers then explicitly calls native fsync on regular file descriptors; macOS additionally requires F_FULLFSYNC. It opens non-linked directories with the platform's O_DIRECTORY/O_NOFOLLOW/O_CLOEXEC ABI and forces their descriptors using the same platform policy. Every barrier exposes before/after test observations and propagates errors as `CurioDurabilityException` with barrier/target/operation/native errno. There is no ignored failure or automatic weaker policy.

The transaction/recovery paths now enforce these barriers:

1. Create/force the ownership claim, rename claim to intent, then force the database directory **before workspace creation**. Persist ownership before any cleanup-dependent names can survive a power cut.
2. Build/force the complete preparation, rename prepare to redo, then force the database directory **before the first live-file truncation, write or unlink**. This is the durable commit-decision barrier.
3. Create/replace/force every live after-image; persist required directory metadata for file creation/deletion. Do not clear redo while a live image or namespace change can still be lost.
4. After deleting validated private files, force the workspace directory before removing it, force the database root after removing the workspace, and force intent removal while retaining redo authority. Retry forces the root even when the workspace/intent was already removed.
5. Before cleanup/redo removal, force wal.checkpoint-next, rename to wal.checkpoint and force its namespace. It binds the exact publication and global commit LSN; recovery can finish cleanup without replay when that authority matches. Then unlink redo and force the database directory before returning commit success. Abort forces optional prepare removal before intent removal; unused claim removal is also forced. Success means the selected synchronization profile returned, **not a hardware-certified durability promise**.

Recovery re-forces a valid redo file and its directory entry before replay, including legacy journals. Supported-platform normal Open also forces an apparently clean database directory before permitting subsequent operations: a prior process may have died after removing redo but before forcing that deletion. This prevents an unconfirmed obsolete namespace entry from being left pending while new operations proceed. Ordinary open can therefore fail on a synchronization error even with no current journal. Read-only audit/check-heap never invoke these barriers or recovery.

A failed post-decision barrier fences the parent for recovery and never permits rollback. A pre-decision failure aborts when all cleanup barriers succeed; a secondary cleanup/barrier failure preserves both exceptions and fences the parent. A final redo-removal barrier failure can leave no visible journal: the parent still fails closed, and reopening must complete the clean-namespace barrier. No success acknowledgement is issued before the last barrier.

### Supported policy and actual evidence

- **Linux x64 and ARM64:** file and directory fsync, with ABI-specific directory/no-follow flags. Linux ARM64 uses different O_DIRECTORY/O_NOFOLLOW values from x64; this is explicitly tested, not assumed. Native commit, pre-work abort and decided replay were exercised in Linux ARM64 and emulated x64 .NET SDK containers, with database files on the container filesystem. This is virtualized integration evidence, not a physical Linux power-cut test.
- **macOS x64/ARM64 policy:** both files and directories require fsync followed by F_FULLFSYNC. Native ARM64 tests on this machine confirmed regular-file, read-only-file and directory support and exercised the complete failure/process-exit suite. x64 uses the same Darwin constants but was not run on native x64 macOS here. Filesystems/devices returning unsupported or any other error fail closed; the code does not silently downgrade to plain fsync.
- **Windows/other OSes or untested CPU ABIs:** explicit transactions and pending recovery fail before new transactional mutation. No unverified directory FlushFileBuffers implementation is advertised. Ordinary non-transactional opens without pending state and read-only diagnostics retain their existing scope; they do not gain a supported transaction durability profile.
- **All supported environments:** reported profiles are `macos-fsync-fullfsync` or `linux-fsync`. `SupportedPlatform` combines OS/CPU policy, not a filesystem or controller certificate. Successful transaction JSON includes the profile and `powerLossCertified: false`. Correctness still depends on storage honoring the calls; no claim is made for every filesystem, mount, controller or volatile hardware cache. Real power-cut/storage certification remains external evidence to obtain.

## Evidence and boundaries

An internal AsyncLocal boundary observer has no production CLI/environment switch. A separate test-only crash-probe executable exits without finally/Dispose at deterministic points; production defaults execute direct BCL I/O with no observer. Tests cover incomplete and complete ownership, copy, torn preparation, decision rename, cache fence, truncation/image write/force, deletion, cleanup and decision removal, including crashes while recovering. The corpus also injects returned errors and tests corrupted checksums/versions, valid-checksummed unsafe targets, unknown paths and secondary cleanup failures.

The suite includes failures and actual process exits immediately before/after file/directory barriers, ordering assertions before live mutation/authority removal/acknowledgement, failed recovery/abort barriers and native integration. It also verifies that read-only diagnostics invoke neither synchronization nor recovery.

These implemented ordering barriers strengthen the storage protocol but do not supply hardware certification. Persisted per-page LSNs, in-place buffer-pool WAL, multi-transaction log segments, multi-writer isolation, MVCC, savepoints, recovery from arbitrary media corruption and certified power-loss durability remain separate future work.

See [Transactions and journal format](TRANSACTIONS.md), [Read-only ownership audit](AUDIT.md), and [Next task](NEXT_STEP.md).
