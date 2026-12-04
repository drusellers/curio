# Bounded read-only heap validation

`check-heap` validates one live table's page headers, slot directories, typed records and schema/nullability without changing database contents. It does not traverse indexes or repair anything.

```sh
mise cli ./data/demo check-heap people
mise cli ./data/demo check-heap people --max-pages 10000 --max-slots 100000 --max-bytes 40960000 --max-issues 100
```

## Ownership and target contract

The standalone `CurioHeapIntegrity.Inspect(directory, table, budget, metadataBudget)` holds the same existing read-only exclusive primary lock as [ownership audit](AUDIT.md) through both metadata inspection and heap reading. No gap releases ownership between schema binding and validation. Root/ancestor links are rejected; use a physical path. Neither directory nor primary/catalog/heap is created. `connection.CheckHeap(table, budget, metadataBudget)` requires no readers, pinned leases or dirty frames, bypasses cache I/O/writeback, and does not own/dispose the connection.

A complete present table catalog and a live, case-insensitively resolved schema are required. Retired, missing, unregistered or unknown schemas produce an incomplete untrusted-target report, never a guessed decoder. The canonical numeric-ID heap must be present, regular and non-symlink; links/directories are not followed. Nested ownership diagnostics remain in the result; an unrelated bad index catalog does not prevent scanning a trusted live heap. Quarantine is reported, not cleared. No external concurrent filesystem race/special-device sandbox or elapsed-time deadline is promised.

## Validation and locations

The validator checks file alignment/page-number range, existing page version/header, reserved bytes, directory bounds, compacted live ranges and tombstones through the normal page parser. Each live slot is decoded with the normal typed-record codec and validated against exact field count, types, required/nullability and encoded-size rules. All supported scalar/temporal values use existing validation. Deleted slots count toward work but are not decoded as live records. Empty heaps are valid.

Invalid page headers/layouts produce a file/page issue with null slot; that page's records cannot be trusted, so validation continues at the next physical page. Bad records/schema produce file/page/slot issues while later slots/pages remain inspectable. Read/open errors make inspection incomplete. Returned reports contain counts and immutable issues, never row values. Previously retained snapshots/backup data are not erased.

## Limits and completion

`CurioHeapBudget` defaults to 10,000 pages, 100,000 total slots (including tombstones), 40,960,000 page bytes, and 100 issues. All limits are positive and inclusive; exact bounds succeed. The metadata audit has its own independent `CurioAuditBudget`. Page/byte limits are checked before reading another page; slot limits before visiting another slot. Exceeding the issue cap stops without retaining an unbounded report. Limits are work/accounting bounds, not CLR heap or I/O time caps.

`Complete` means the requested heap work finished, not that data was valid. A fully visited corrupt heap can be complete with issues. Limits, unavailable targets, or I/O failures make it incomplete. `HasFindings` includes nested ownership findings. `IndexConsistencyChecked` is always false: no B+ tree header/node validation or heap/index equivalence is claimed. No checksums, recovery, mutation, repair, migration, bootstrap, dirty flush, cache eviction or automatic escalation occurs.

CLI exit 0 requires complete/no-findings; exit 1 with JSON means findings/incomplete work, exit 1 without a report means initial ownership/open failure, and invalid options return 2 before storage opens. Documentation at `/heap-check` is static; there is no HTTP heap-inspection endpoint.

```csharp
using ACM.Curio;
var report = CurioHeapIntegrity.Inspect("./data/demo", "people", new CurioHeapBudget(MaxPages: 100));
var connected = connection.CheckHeap("people");
```

See [Ownership audit](AUDIT.md), [Page format](FORMAT.md), and [Table schemas](TABLES.md).
