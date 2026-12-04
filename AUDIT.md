# Read-only ownership audit

Permanent `wal.checkpoint` is recognized metadata: audit validates its bounded 137-byte framing/checksum/identity/sequence without synchronization or recovery, reporting `invalid-wal-checkpoint` on failure. Reserved `wal.checkpoint-next` staging is reported as pending transaction state; it is never repaired or removed by diagnostics. Checkpoint validity is not a page/index integrity certificate. See [WAL/checkpoint contracts](WAL.md).

Inspect on-disk catalog history and file ownership without repairing or changing database contents.

> **Ownership observations, not recovery.** The audit never creates a directory/primary/catalog, flushes dirty cache state, registers inferred schemas, rebuilds indexes, retires metadata, or deletes files. A clean report does not certify row/tree contents, durability, safe cleanup, or successful acknowledgement of a prior operation.

## CLI

```sh
mise cli ./data/demo audit
mise cli ./data/demo audit --max-files 4096 --max-pages 256 --max-definitions 10000
```

Unlike ordinary database commands, `audit` has its own non-creating route. The directory and regular non-symlink `primary.dat` must already exist. It acquires primary.dat with `FileMode.Open`, `FileAccess.Read`, and exclusive sharing; it refuses an already-open database. Catalogs use existing read-only streams, never `CurioFile.Open`, buffered cache reads, or writeback/disposal paths. Read-only file permissions do not require opening files for writing. No catalog/heap/tree/marker is synthesized on failure.

The directory **and every ancestor must not be a symbolic link/reparse point**. Use a physical/canonical path where the OS supplies aliases—for example, resolve `/tmp` or `/var` aliases on macOS before invocation. This rule also applies to connection-bound audits, even if a normal connection was opened through an alias. Owned-looking links and directories inside the database are reported without following or recursing into them. Unrecognized entries are listed by basename only; their attributes/contents are not inspected. Noncanonical owned-looking names receive a warning rather than being interpreted as IDs.

This is a serialized local filesystem inspection, not a sandbox against concurrent external filesystem replacement, hard links, special devices, hostile mounts, or kernel-level changes. Work limits are not elapsed-time/I/O deadlines. Read-only access can still affect filesystem access timestamps; the no-change contract concerns database contents/creation/mutation/writeback, not OS access accounting.

### Exit codes

- **0**: requested ownership inspection completed with no findings.
- **1 with JSON stdout**: findings or incomplete inspection. Findings remain observations, never deletion/repair instructions.
- **1 with stderr/no report**: inspection could not start (missing directory/primary, unsafe root, lock/open failure).
- **2**: invalid options/positive-integer limits; storage is not opened.

There is no `--repair`, `--delete`, `--all`, SQL audit statement, or HTTP audit/filesystem endpoint. Transaction claim/intent/journals/workspace entries are reported without reading their contents or invoking recovery; normal mutating connection open has a separate [redo recovery protocol](TRANSACTIONS.md). The docs server only renders this bundled reference.

## Scope and output

`CurioOwnershipReport` contains:

- `Complete`, `HasFindings`, and always-false `FullIntegrityChecked`.
- Requested `Budget`, observed directory-entry count, and total catalog pages read.
- Independent `TablesCatalog` / `IndexesCatalog` observations: filename, status, supported root version when known, nullable exact high-water ID, and validated definition count.
- Immutable `Tables` / `Indexes` observations including full validated definitions and `Retired` flags. Partial prefixes are explicitly not trusted complete catalogs.
- Immutable `Files`, `Issues`, and connection-local `QuarantinedTableIds`.

`Complete` means the bounded inventory and metadata inspection finished, not that findings are absent. Missing registered files, dirty markers, bad references, or leftover retired files can produce a complete report with findings. Corrupt/unavailable catalogs and work-limit truncation make it incomplete. A missing catalog is a known absence, but its past ID history is **unknown**; `HighWaterId` is null. Only a fully decoded present catalog certifies its observed maximum absolute consumed ID (zero for a valid root-only catalog).

### Catalog observations

Statuses are `complete`, `absent`, `invalid`, `unavailable`, or `limit`. Both legacy version-1 and retirement-aware version-2 roots are supported independently. Negative IDs require version 2; complete definitions retain live/retired state, all consumed IDs count toward the high-water value, duplicate absolute IDs/live names and invalid fields fail validation. The audit reuses the engine's pure table/index definition validation without invoking live-table resolution or opening heaps.

A bad table catalog does not stop independent index-catalog decoding, and vice versa. Previously validated records remain visible as **partial observations** with null high-water and unknown file ownership for that catalog. Live index references are checked against trusted table metadata; retired index references are historical and need not refer to live tables. If table metadata is incomplete, the audit reports unverified references instead of inventing a schema. Catalog metadata may disclose schema names and database identity; reports are not secret-safe output.

### File observations

Canonical recognized names include `transaction.claim`, `transaction.intent`, `transaction.prepare`, `transaction.redo`, GUID transaction workspaces, `primary.dat`, `catalog.dat`, `indexes.dat`, positive lowercase eight-hex-ID `table-<id>.dat` / `index-<id>.dat`, `table-<id>.index-dirty`, and `index-build-<32 hex GUID>.tmp`. Files contain basename/kind, observed path kind, nullable byte length, and ownership:

| Ownership | Meaning |
| --- | --- |
| `metadata` | Primary/catalog entry, not a user heap/tree. |
| `live` | Validated definition in a complete present catalog. This does not certify its data contents. |
| `retired` | Consumed ID retained in complete version-2 metadata; remaining file is a partial-DDL leftover, not automatically removable. |
| `unregistered` | No definition in a complete present catalog, or a temporary build entry. Possible orphan, never a safe-delete certificate. |
| `unknown` | Catalog absent/incomplete or entry unavailable; ownership/history cannot be established. |
| `unclassified` | Unrecognized name; only the basename was enumerated. |

Path kinds are `regular`, `symlink`, `directory`, `unavailable`, `not-inspected`, or synthetic `missing`. Regular-looking recognized entries are stat'ed for length; aligned lengths are checked without opening heap/tree contents. BCL attributes are not a full POSIX file-type/security certificate. Missing **live** files are reported only when the inventory and relevant metadata are complete. Absent retired files are expected, not findings. A missing catalog alongside owned-looking files is reported as missing metadata/unknown ownership, not evidence that a filename can safely be registered or removed.

Markers and build temporaries are reported by existence/name only; their contents are never read and abandonment/repair safety is not inferred. Noncanonical names are not treated as numeric IDs. Unrelated files, nested directories, and unrelated links are never opened or recursed into. The audit does not validate heap row schemas, B+ tree headers/nodes, payload corruption, row/index consistency, checksums, or crash recovery. A corrupt heap/tree with valid file length can therefore yield no findings; `FullIntegrityChecked` remains false.

## C# APIs and ownership

```csharp
using ACM.Curio;

// Existing physical directory, exclusive read-only primary lock, no connection/bootstrap.
var report = CurioOwnershipAudit.Inspect("./data/demo",
    new CurioAuditBudget(MaxFiles: 4096, MaxCatalogPages: 256, MaxDefinitions: 10000));

// Or inspect through a caller-owned, already-open connection:
var connectedReport = connection.AuditOwnership();
```

The standalone API never constructs/disposes a database connection. The connected API checks connection liveness, no active managed read cursors, no pinned leases, and an **entirely clean cache** before disk inspection. It reads disk directly without cache hits/misses, eviction, flushing, or clearing. Dirty state is rejected, even if unrelated; the caller must deliberately reconcile/Flush prior effects before asking for disk observations. Rejection leaves frames and caller-owned scopes/leases intact. Disposing the caller's connection later is a separate operation that may write back prior dirty state; the audit does not own that disposal.

Connection-local DROP quarantine is reported and never cleared. A successful DROP on the same connection also leaves its old ID quarantined, even when its files were all removed; this is a finding explaining retained-handle state, not proof of on-disk damage. After reopening, the new connection has no old in-memory quarantine; persisted history/leftovers remain observable. Reopening is not recovery. An audit cannot determine whether a now-coherent definition was previously acknowledged successfully or merely flushed after an error.

Reports and their lists/schema values are immutable snapshots usable after disposal. The APIs are reusable observations, not single-use mutation commands or transaction snapshots. No file format, ID allocation, or mutation semantics are changed.

## Work limits

Defaults are inclusive positive int32 limits: **4,096 immediate directory entries**, **256 total catalog pages**, and **10,000 total non-root definition attempts** across both catalogs. CLI flags are `--max-files`, `--max-pages`, and `--max-definitions`. Exact bounds succeed. A single extra directory name can be observed to detect entry overflow but is not stat'ed/retained. Enumeration order at truncation is filesystem-dependent; do not interpret an incomplete prefix as exhaustive.

Tables are inspected before indexes. Every catalog page read and non-root definition attempt is charged, including retired definitions and invalid attempted definitions. Each page/record remains bounded by existing engine formats; no heap/tree pages are read. On exhaustion, remaining metadata becomes unavailable/partial, high-water becomes null for incomplete catalogs, and missing-file conclusions are suppressed when inventory is incomplete. The report never quietly treats unseen files/records as absent.

Synthetic missing-file observations and issues are bounded by the decoded definitions; they do not consume directory-entry quota. Retained definition/schema/report objects, sorting, lookup dictionaries, transient page/record decoding and caller snapshots are not a CLR heap cap. Limits do not guarantee completion against stalled filesystem I/O. No external spilling, repair, deletion, bootstrap, or automatic limit escalation occurs.

## See also

[Tables and catalog history](TABLES.md) · [Index ownership](INDEXES.md) · [CREATE failure boundaries](SQL-CREATE-TABLE.md) · [DROP partial effects](SQL-DROP-TABLE.md) · [Buffer ownership](BUFFER.md)
