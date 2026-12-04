# DELETE

Delete selected live rows from one existing table, preserving survivor record IDs and table structure.

> **Status: explicit non-transactional execution.** `<directory> sql delete "..."` is the write surface. No WHERE means every live row; CLI execution requires `--all`. `sql execute` remains SELECT-only, and Parse/docs tools never execute DELETE. There is no rollback or atomic multi-row guarantee.

[Try DELETE syntax in the playground](/sql/playground?example=delete) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
DELETE FROM table_name
[ WHERE predicate ]
[ ; ]
```

## Description

DELETE binds one target table and an optional WHERE predicate. Names compare ordinally ignoring case. Bare columns or `table.column` references read the target schema; aliases, joins, USING, subqueries, ORDER BY, and LIMIT are unsupported. Only true WHERE results match; false and unknown are skipped. Duplicate data values/keys can match several distinct physical IDs and are not deduplicated. Unknown names, incompatible comparison types, integer overflow, and invalid/missing/unused/duplicate parameters fail during binding, even with empty tables or short-circuited predicates.

Binding captures immutable parameter values and reuses the existing SELECT scan/filter executor, with a constant `_delete_target` projection used only to carry source IDs. It does not read heap rows, collect targets, or count matches. On Execute, **current matching IDs are captured once** in physical scan order. The read cursor is disposed, every target is preflighted, and only then are deletes attempted in captured order. No streaming scan/delete interleaving, rescan after compaction, predicate pushdown, or automatic index selection is introduced.

DELETE is not DROP TABLE or TRUNCATE. Existing table/schema/catalog files and heap pages remain. The existing engine tombstones each deleted slot, immediately compacts live payloads, and makes payload space available for future insertions; slots are not renumbered or reused. Survivors keep their table/page/slot IDs. Successful deleted IDs remain tombstones across close/reopen and reject reads or repeated low-level deletion. This is logical row deletion, not a secure-erasure guarantee; previously retained snapshots/backups may still contain values.

## Parameters

| Part | Accepted syntax and execution meaning |
| --- | --- |
| `table_name` | One unquoted identifier, resolved against the explicitly opened connection. No alias, schema qualification, or implicit creation. |
| `predicate` | Comparisons, IS [NOT] NULL, NOT/AND/OR, groups, TRUE/FALSE; the same type/scope/three-valued rules as SELECT. |
| `@parameter` | Typed immutable scalar value supplied by the CLI/C# caller; never interpolated SQL. |
| Omitted WHERE | All live rows; C# Execute allows it and plan metadata exposes `Unfiltered`. CLI writing requires `--all`. |

[Shared lexical rules](SQL.md#expressions-and-lexical-rules), [limits](SQL.md#ast-spans-and-limits), and [typed parameter rules](SQL-SELECT.md#typed-parameter-bindings) apply: at most 64 supplied bare case-insensitive names, repeated references allowed, and no implicit coercion/CLR null. All scalar types work in predicates, including wall-clock datetime, UTC-instant datetimez comparisons, elapsed durations, exact int64 limits, Unicode text, and SQL null. Strings containing SQL punctuation remain data.

## Execution and capture budgets

```sh
mise cli ./data/tables-demo sql delete "DELETE FROM people WHERE id=@id" --param id int64:1
mise cli ./data/tables-demo sql delete "DELETE FROM people" --explain
# Deliberately delete every live row, not the table or its heap file:
mise cli ./data/tables-demo sql delete "DELETE FROM people" --all --buffer-rows 1000 --buffer-bytes 88000
```

CLI `--all` is required only when WHERE is absent; combining it with a predicate is a usage error. **WHERE TRUE or a broad predicate can still delete every row without that flag.** It is not a cardinality safety barrier. Explain needs no `--all` because it never executes. Other SQL write routes and SELECT-only `sql execute` reject DELETE. Valid database commands can create a missing directory/primary file before a later error or Explain; this is not a read-only-open mode and does not create a missing table.

Capture defaults to 10,000 matching IDs / 16 MiB accounted bytes. `--buffer-rows <positive-int32>` and `--buffer-bytes <positive-int64>` configure this ID buffer, not a SQL LIMIT or a partial-delete count. Each retained target is conservatively charged **88 accounted bytes** (`SqlDeleteCommand.AccountedBytesPerTarget`), independent of row payload size. Exact bounds succeed; overflow aborts capture with no deletes and no spilling. The actual charge is not a binary ID format or CLR heap measurement. Plans/parameters, grouping/hash-set metadata, transient decoded rows, a staged page, buffer-pool frames, and caller-retained objects are outside this accounted-ID budget. Non-matching scan work is not capped by it.

Rows are still fully decoded/schema-validated while scanning and evaluating WHERE, one at a time; their payloads are not retained in the ID buffer. A later corrupt row can therefore abort capture before any deletion, even if earlier matches were found. Deleted slots are skipped. Binding/Explain never perform this scan.

After read-scope disposal, `table.ValidateDeletes(targets)` checks mutation ownership, unique/live/owned IDs, current index dirty markers/registered-file presence, and sequential deletion on private per-page snapshots. No staged page is published. Empty targets still check ownership/index health but make no logical writes. One page is staged at a time; grouping costs are not a heap cap. This is not full index-tree validation or a guarantee against future I/O/rebuild failures.

Each captured ID is then passed to the existing single-row table Delete API, including repeated validation, write/flush, and rebuild-based index maintenance. Active managed read cursors block preflight/mutation. The command releases its own cursor/pins on capture failure, preflight failure, completion, or write failure; an unrelated caller-owned read cursor remains the caller's responsibility. Serialized single-connection behavior remains unchanged.

## Outputs

Syntax inspection returns `SqlDeleteStatement` with Table, optional Where, and Span. The AST/parser does not delete rows or produce a deletion count. Successful C# execution returns `SqlDeleteResult` with immutable `RecordIds` and `AffectedRows` in capture order. IDs identify rows whose individual Delete calls returned successfully; they no longer identify readable live records. No old row values are returned.

CLI success prints `{ command: "DELETE", affectedRows, recordIds, plan, cache }`. `--explain` prints `{ plan }` only: `kind: "Delete"`, table identity, `unfiltered`, capture budget, bound source scan/filter/constant-marker projection, `transactional: false`, and failure policy. It does not preview/count targets or certify current ownership/index/I/O success. Predicate plans can reveal captured values and database identity; do not treat Explain as secret-safe output.

```csharp
using ACM.Curio;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

var parsed = SqlParser.Parse("DELETE FROM people WHERE id=@id");
if (!parsed.Success) throw new InvalidOperationException(parsed.Error!.ToString());
var command = SqlDeleteBinder.Bind(connection, parsed.Value,
    new Dictionary<string, CurioValue> { ["id"] = new CurioValue.Int64(1) },
    budget: new CurioQueryBudget(MaxRows: 1000, MaxBytes: 88000));
var plan = command.Explain(); // Metadata only; no target-row reads/deletes.
var result = command.Execute();
```

The caller owns the connection. Parameter values are snapshotted during binding; current target IDs are captured at Execute, so ordinary changes between binding and execution are visible. Existing tombstones are not retried. Commands are **single-use**: any Execute invocation consumes them, including capture/preflight/closed-connection failures. Explain remains inspectable after completion/disposal. Rebind deliberately only after reconciling prior effects; it is not an automatic safe-retry or transaction snapshot API. Unfiltered C# commands do not require a CLI flag—inspect `plan.Unfiltered` in any application UI.

### Failure reporting

`SqlDeleteException` preserves the cause and exposes `Phase` (`capture`, `preflight`, or `delete`), immutable `CompletedRecordIds` / `CompletedRows`, nullable `FailedRecordId`, the statement's source `Span`, and `AttemptedRowMayHaveChanged`.

- Capture/preflight failures have an empty completed prefix and false uncertainty: no table Delete was attempted. A budget failure can identify the next matching target; a source-pull failure before an ID is available and whole-batch preflight failure may have no failed ID. The last successfully captured row is not falsely labeled as a failed read target.
- A failure after entering a single-row Delete call reports its known physical ID and conservative uncertainty, even if that particular failure preceded its heap write. Earlier returned calls form the acknowledged prefix, not an exact final effect count. No tail target is attempted.
- The uncertain row may already be tombstoned/persisted (for example before index rebuilding fails), or dirty in cache and flushed on cleanup/later Flush. There is **no rollback**, automatic retry, power-loss durability certificate, or recovery guarantee. Dirty indexes fail closed until explicit repair; inspect actual rows/tombstones and repair/reconcile before retrying. Process crashes/fatal errors cannot promise a structured report.

CLI execution failures return 1 without success stdout and emit a structured stderr `{ error }` effects report before connection cleanup, including phase/IDs/uncertainty/cause/span and `rollbackPerformed: false`. A secondary cleanup error may append a human-readable line. Binding failures use ordinary source-spanned diagnostics and perform no delete. Capture/preflight are not atomicity substitutes: later I/O/index failures can still leave partial effects.

## Examples

Key-based deletion:

```sql
DELETE FROM people WHERE id = @id;
```

Null-filtered deletion:

```sql
DELETE FROM people
WHERE name IS NULL OR id < 0;
```

Unfiltered valid SQL syntax; CLI execution requires `--all`:

```sql
DELETE FROM people;
```

## Diagnostics

Missing FROM/table/predicate content, unsupported clauses, or extra statements fail parsing. An incomplete `WHERE id =` reports missing content at EOF. Binding checks all references, operand types, literal ranges, parameters, and positive budgets even for empty tables or unreachable predicate branches. Errors use existing half-open UTF-16 identifier/expression spans; external invalid/duplicate/unused bindings and budget errors use the statement span.

CLI syntax/option/non-DELETE errors or missing unfiltered `--all` return 2 before opening storage. Binding/execution failures return 1 with the phased effects contract above. Browser Parse accepts DELETE syntax only; browser Explain accepts SELECT only and rejects DELETE before creating a demo catalog. There is no HTTP DELETE/SQL execution endpoint.

## Compatibility

No target aliases, USING, joins in DELETE, subqueries, RETURNING, ORDER BY, LIMIT, or TRUNCATE. These are not silently ignored. CREATE TABLE uses a separate schema-write route; DROP TABLE has an identity-bound retirement/removal route; transactions remain deferred. This is Curio's explicit bounded, non-transactional delete surface—not PostgreSQL DELETE compatibility.

## See also

[UPDATE](SQL-UPDATE.md) · [DROP TABLE](SQL-DROP-TABLE.md) · [SELECT](SQL-SELECT.md) · [Table deletion contracts](TABLES.md)
