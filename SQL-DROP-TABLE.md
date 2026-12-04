# DROP TABLE

Retire one table and its registered indexes, then delete only their owned numeric-ID files.

> **Status: explicit non-transactional execution.** `<directory> sql drop "..."` is destructive. `--explain` never drops anything. Parse/docs tools remain non-executing, and `sql execute` stays SELECT-only. No rollback, atomic multi-file removal, automatic cleanup/retry, or recovery is promised.

[Try DROP TABLE syntax in the playground](/sql/playground?example=drop-table) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
DROP TABLE [ IF EXISTS ] table_name
[ ; ]
```

## Description

DROP TABLE removes a table object, unlike [DELETE](SQL-DELETE.md), which preserves its schema/heap pages and tombstones selected rows. DROP automatically includes every currently registered index on the target; there are no foreign-key dependencies or SQL CASCADE/RESTRICT semantics. It never recursively removes a directory, globs away temporary/orphan files, or treats a SQL name as a filesystem path.

Names resolve ordinally ignoring case. A command binds a **table ID**, not merely a reusable name. If another table with the same name appears after binding, Execute rejects the identity change rather than dropping the replacement. An absent IF EXISTS binding likewise cannot start deleting a table that appears later. If the original target is simply gone, IF EXISTS can acknowledge a no-op. The direct engine `Catalog.DropTable(name, ifExists)` acts on current state; the SQL command adds the bind-time identity check.

Execute recollects the same target's current registered indexes/files, including indexes created after binding. Explain contains historical bind-time metadata, not a name/ID/file reservation. Heap rows and B+ tree nodes are never scanned for preflight/Explain; corrupt row/node contents do not prevent dropping a coherently registered object. Catalog metadata must still decode correctly, and registered files must be present and be regular non-symlink files. Missing files are not silently recreated or waived by IF EXISTS for an existing target.

## Parameters

| Part | Meaning |
| --- | --- |
| `table_name` | One unquoted identifier using existing ASCII name/length rules. No schema qualification, alias, path, or multiple names. |
| `IF EXISTS` | A missing catalog name is a no-op, not an ownership/integrity bypass or orphan-cleanup request. |

There are no scalar bindings, `--param`, `--all`, CASCADE/RESTRICT, table lists, or buffer options. The explicitly named database and `sql drop` route are the write boundary; no additional confirmation flag is required.

## Ownership and execution

```sh
mise cli ./data/tables-demo sql drop "DROP TABLE people" --explain
# Destructive: deletes the table's registered index trees, heap and existing dirty marker.
mise cli ./data/tables-demo sql drop "DROP TABLE people"
mise cli ./data/tables-demo sql drop "DROP TABLE IF EXISTS people"
```

`Catalog.ValidateDropTable(name, ifExists)` checks connection/read ownership and requires the **entire connection cache to be clean and have no pinned leases** before metadata reads. Dispose active read cursors, release explicit leases, and deliberately Flush/reconcile prior dirty effects first. Bind/Execute/no-op preflight do not flush or discard dirty frames to make DROP succeed. This deliberately conservative cache policy also applies to unrelated dirty/pinned frames.

Metadata catalogs, the target heap, registered tree files, and an existing target dirty marker must be regular non-symlink files. Paths are constructed from validated persisted IDs. Directories/symlinks are rejected, not traversed/deleted; this is not a sandbox against external concurrent filesystem races, hard-link manipulation, or physical disk corruption. Serialized single-connection/no-concurrent-operations policy remains unchanged. Index catalog loading still validates its live references, so unrelated catalog inconsistencies can also block preflight. An absent IF EXISTS request is not a database-wide audit.

After current-state/identity preflight, execution:

1. Quarantines the target table ID on this connection **before** its first metadata attempt. Live table/index/query/bound DML handles for that ID can no longer perform operations, even after an uncertain failure. Immutable schemas/plans/previously returned row snapshots remain inspectable.
2. Retires registered index definitions, flushing each changed catalog page; it upgrades the index-catalog root to retirement-aware version 2 first if needed.
3. Retires the table definition, likewise upgrading its catalog root first and flushing changed pages. No live index reference is intentionally left pointing at a retired table.
4. Rechecks and invalidates clean cached file frames, then unlinks registered tree files in ID order, the heap, and finally an existing dirty marker. Unrelated files/tables/indexes and unregistered temporary/orphan files are untouched. Catalogs/primary.dat are retained.

Each unlink is acknowledged separately. The first failure stops the tail. Cache invalidation prevents later Flush/disposal from recreating successfully deleted files. No connection ownership transfers to the command or result. Explain creates no table/catalog/heap, upgrades no root, invalidates no handle/file frame, and reads no target rows/tree nodes. Opening the explicit connection can still create a missing directory/empty primary.dat; this is not a read-only-open mode.

### Catalog versions and ID non-reuse

Legacy roots `[text:curio.catalog, int64:1]` and `[text:curio.indexes, int64:1]` remain readable and are still the creation defaults. On the first retirement in a catalog, its root is upgraded/flushed to version **2 before** retirement fields appear. Older binaries reject version 2; there is no automatic downgrade. The two catalogs upgrade independently. Existing page version 2 and typed-record version 1 are unchanged.

Version 2 retains the complete original definition in its original slot but stores the negative of its positive ID in the first int64 field. Its absolute value is the consumed uint32 ID. The sign changes no encoded length; no page/slot tombstone, schema growth, rewrite of unrelated definitions, or new append is needed. All other fields remain validated. Version 1 rejects negative IDs; version 2 rejects zero/out-of-range IDs and duplicate absolute IDs. Catalog page/slot tombstones remain unsupported.

Live lists omit retired definitions; live names can be reused, **IDs cannot**. Allocation uses the maximum absolute ID across live and retired definitions, including when every object or the highest ID was dropped. uint.MaxValue exhaustion never wraps. Retired definitions remain as high-water/history metadata across reopen, preventing old table/page/slot IDs from addressing replacements. There is no catalog vacuum/compaction that discards this history. The catalog CLI reports the actual stored root version (null before bootstrap), not merely the version-1 creation default; `CurioCatalog.MaxFormatVersion` is 2.

## Outputs

Parsing returns `SqlDropTableStatement` with Table, IfExists, and Span; parsing alone has no effects. C# `SqlDropTableBinder.Bind(connection, statement)` returns a single-use identity-bound command. `Explain()` returns a detached `SqlDropTablePlan`: kind DropTable, requested name/IfExists, nullable target definition with registered indexes/relative owned filenames, transactional=false, and failure policy.

`Execute()` returns `CurioDropTableResult` with Dropped, nullable actual Table, and immutable DeletedFiles in acknowledged order. Dropped=false/Table=null means an IF EXISTS no-op, not a cleanup/integrity certificate. No rows/old values are returned. Success means the method's metadata writes/flushes/unlinks returned; it does not certify power-loss durability or secure erasure of backups/retained snapshots.

```csharp
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;

var parsed = SqlParser.Parse("DROP TABLE IF EXISTS people");
if (!parsed.Success) throw new InvalidOperationException(parsed.Error!.ToString());
var command = SqlDropTableBinder.Bind(connection, parsed.Value);
var plan = command.Explain(); // Metadata only; no retirement/unlinks.
var result = command.Execute();
```

Any Execute consumes the command, including no-op/preflight/closed-connection failures. Explain remains inspectable after completion/disposal. Rebind deliberately after reconciliation; commands never retry automatically. Stale table/index handles, deferred scans, bound SELECT (even LIMIT zero), and bound INSERT/UPDATE/DELETE reject operation after DROP. Recreating the same name returns a new ID and never revives those handles. Previously returned data/schema/Explain snapshots are not erased.

CLI success emits `{ command: "DROP TABLE", dropped, table, deletedFiles, plan, cache }`; --explain emits `{ plan }` only. Other database execution routes reject DROP before opening storage. The browser still only parses its syntax and rejects DROP Explain/execution.

## Examples

Unconditional, destructive object removal:

```sql
DROP TABLE people;
```

Conditional name absence:

```sql
DROP TABLE IF EXISTS old_events;
```

Both remain syntax-only when sent to browser Parse or `sql parse`.

## Diagnostics

Missing TABLE/name, incomplete IF EXISTS, IF NOT EXISTS, schema qualification, CASCADE/RESTRICT, multiple targets, or extra statements fail parsing. Invalid manually constructed identifiers and binding/ownership/catalog/file errors use the table identifier's half-open UTF-16 source span. Explain performs the same strict non-writing preflight; it is not a future I/O success guarantee.

`SqlDropTableException` preserves the cause and exposes Phase (`preflight`, `index-metadata`, `table-metadata`, or `unlink`), requested Table, nullable TableId, DatabaseMayHaveChanged, immutable acknowledged DeletedFiles, nullable FailedFile, and statement Span. Engine attempted failures use `CurioDropTableException` with phase/ID/file effects.

- Preflight failures report false uncertainty and no DROP metadata attempt/quarantine; ordinary caller handles remain usable. Changed identities, active readers, pinned/dirty frames, missing owned files, bad catalogs, and wrong path kinds can fail here.
- Once metadata is attempted, uncertainty is conservatively true. Root upgrade alone may have happened; some index definitions may be retired while the table remains live, or the table may already be retired with all heap/tree files still present. Dirty unacknowledged definitions can flush during cleanup/later Flush. No exact metadata-prefix count is claimed.
- Unlink failures identify the current filename and acknowledged deleted-file prefix, not an exact final filesystem-effect certificate. The remaining tail is not attempted. An absent IF EXISTS retry does **not** remove leftover orphan files. A failed attempt quarantines the target for this connection; inspect actual metadata/files, reconcile deliberately, and reopen before considering further target operations. Closing/reopening is not recovery and does not repair anything.

There is **no rollback, atomicity, auto-cleanup/retry, WAL/recovery, or crash/power-loss guarantee**. Catalog writes can tear on failure. Fatal/process-crash failures cannot promise a structured report. CLI execution errors return 1 with no success stdout and emit structured stderr `{ error }` with kind dropTableFailure, phase/identity/uncertainty/files/cause/span and rollbackPerformed=false **before** connection cleanup; a secondary cleanup failure may append a human-readable line. Binding errors return ordinary diagnostics without attempting DROP. Syntax/usage errors return 2 before directory opening.

## Compatibility

One existing heap-table target only. No quoted/schema-qualified names, lists, CASCADE/RESTRICT, TRUNCATE, dependency management, views, temporary tables, transactional DDL, catalog vacuum, or implicit orphan repair. This is Curio's explicit bounded-page metadata retirement and owned-file removal contract, not PostgreSQL DROP TABLE compatibility. HTTP Parse/SELECT Explain remain non-executing with no DROP endpoint.

For deliberate non-writing inspection of these leftovers, use the [ownership audit](AUDIT.md). It reports on-disk history/files and connection quarantine but never repairs, unlinks or clears state; dirty frames require explicit caller reconciliation first.

## See also

[CREATE TABLE](SQL-CREATE-TABLE.md) · [DELETE](SQL-DELETE.md) · [Table/catalog formats](TABLES.md) · [Filesystem ownership](FILESYSTEM.md) · [Roadmap](PLAN.md)
