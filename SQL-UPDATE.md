# UPDATE

Replace selected column values in existing rows, preserving physical record IDs.

> **Status: explicit non-transactional execution.** `<directory> sql update "..."` is the write surface. No WHERE means every live row; the CLI requires `--all` to execute that form. `sql execute` remains SELECT-only. Parse and docs tools never execute UPDATE. There is no rollback or atomic multi-row guarantee.

[Try UPDATE syntax in the playground](/sql/playground?example=update) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
UPDATE table_name
SET column_name = scalar_expression [, ...]
[ WHERE predicate ]
[ ; ]
```

## Description

UPDATE binds one existing table, 1..64 distinct assignments, and an optional WHERE predicate. Names compare ordinally ignoring case. Bare or `table.column` references read the target's input schema; target aliases, joins, FROM, arithmetic, functions, ORDER BY, and LIMIT are unsupported. Duplicate/unknown targets, unknown inputs, missing/unused/duplicate parameters, incompatible scalar types, out-of-range integers, and a definite NULL assigned to a required column fail during binding—even on an empty table or under WHERE FALSE. No coercion is performed.

Assignments are **simultaneous against the original row**, not sequential against earlier SET results: `SET id=score, score=id` swaps original values where both are valid. Unassigned columns retain their original values. WHERE also uses original row values and existing three-valued semantics; only true matches. A nullable column RHS can target a required column if the actually selected values are non-null (for example with `WHERE score IS NOT NULL`); selected NULLs fail during capture before writes rather than being inferred away during binding.

Binding captures immutable parameter values and builds a full-row projection over the existing scan/filter executor. It does not read heap rows or determine the target count. On Execute, current matching IDs and complete replacement records are captured once in physical scan order under a disposable read scope. All assignments use those original input values. The scope is released, then the entire batch is preflighted, then writes occur in captured order. Changing a predicate/key column therefore cannot cause a row to be rescanned, skipped, or updated repeatedly.

## Parameters

| Part | Accepted syntax and execution meaning |
| --- | --- |
| `table_name` | One unqualified identifier, resolved against the open connection. No target alias or implicit creation. |
| `column_name` | Unqualified target name, distinct ignoring case. |
| `scalar_expression` | Column reference, signed-int64/string/NULL literal, or typed `@parameter`. Values are data, never interpolated SQL. |
| `predicate` | Comparisons, IS [NOT] NULL, NOT/AND/OR, grouping, TRUE/FALSE. Uses the SELECT binder's scope/type/null rules. |
| Omitted WHERE | All live rows; represented as absent in the AST. C# Execute allows it; CLI execution requires `--all`. |

[Typed parameter rules](SQL-SELECT.md#typed-parameter-bindings) are shared: up to 64 bare case-insensitive supplied names, repeated references allowed, immutable captured values, no CLR null or implicit conversion. All scalar types—including offset-preserving datetimez and signed durations—are supported. Each replacement must fit the existing 4,072-byte encoded record limit. Growth must fit the original page; no row relocation is introduced.

## Execution, capture budgets, and preflight

```sh
mise cli ./data/tables-demo sql update "UPDATE people SET name=@name WHERE id=@id" --param name 'text:Dru 👋' --param id int64:1
mise cli ./data/tables-demo sql update "UPDATE people SET name=NULL" --all --buffer-rows 1000 --buffer-bytes 1048576
mise cli ./data/tables-demo sql update "UPDATE people SET name=NULL" --explain
```

The nullable-column examples require a compatible schema. `--all` is an explicit opt-in only for a missing WHERE; combining it with a predicate is a usage error. **WHERE TRUE or another broad predicate can still update every row without that flag**—it is not a row-count safety barrier. Review the predicate and plan before any write. Explain does not require `--all` and never calls Execute.

Capture defaults to 10,000 matching rows / 16 MiB accounted bytes. CLI `--buffer-rows <positive-int32>` / `--buffer-bytes <positive-int64>` configure this replacement buffer, not a sort or SQL LIMIT. Exact bounds succeed; overflow aborts capture with no updates and no spilling. Each retained replacement is charged 64 bytes plus 24 for its one physical ID, and per value 24 plus its single-value encoded-record size plus two bytes per text UTF-16 code unit. Shared/repeated values are charged repeatedly. Original rows are evaluated one at a time, not retained as another full buffer. This is not an exact CLR heap cap: parameters/plan metadata, grouping metadata, one staged page/temporary encodings, buffer-pool frames, and caller-retained objects are outside it. The number of scanned non-matching rows is not bounded by this matching-row budget.

After capture and read-scope disposal, `table.ValidateUpdates(replacements)` checks mutation ownership, unique/live/owned IDs, full schemas/sizes, current index markers/file presence/key limits, and **combined page capacity**. It stages one page snapshot at a time, applying that page's replacements in captured order without publishing it. Two individually fitting growing rows can still exceed shared free space; that batch fails before any write. An earlier shrink can make room for later growth, but Curio does not reorder updates to make them fit. Invalid IDs, dynamic nullability/row sizes, index restrictions, corruption, or budget failures encountered before writes leave no UPDATE prefix.

Preflight cannot guarantee future I/O or post-write index rebuild success. Each target is then passed to the existing table Update API, including its repeated checks/write/flush/index maintenance. There are no transactions, rollback, optimizer-driven index selection, predicate pushdown, or concurrent operations on one connection. Existing active read cursors block the mutation preflight, even if the UPDATE's own nested read capture succeeded. Errors release the UPDATE's cursor and leave no page pins/read scopes behind.

## Outputs

Syntax inspection returns `SqlUpdateStatement` with Table, ordered Assignments, optional Where, and source spans; it reads/writes nothing. Successful C# execution returns `SqlUpdateResult` with immutable `RecordIds` and `AffectedRows` in captured order. This count includes matched rows whose assigned values are unchanged; such rows still use normal Update/index maintenance. IDs remain table/page/slot identities even if a stored id/key column changes.

CLI success prints `{ command: "UPDATE", affectedRows, recordIds, plan, cache }`. `--explain` prints `{ plan }` only: `kind: "Update"`, table identity, assigned column names, `unfiltered`, capture budget, the bound source scan/filter/replacement projection, `transactional: false`, and failure policy. It does **not** preview/count targets, read heap rows, or certify dynamic nullability, page growth, or current index/I/O success. Like SELECT plans, bound expressions can reveal captured literal/parameter contents; do not treat Explain as secret-safe output.

```csharp
using ACM.Curio;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

var parsed = SqlParser.Parse("UPDATE people SET name=@name WHERE id=@id");
if (!parsed.Success) throw new InvalidOperationException(parsed.Error!.ToString());
var command = SqlUpdateBinder.Bind(connection, parsed.Value,
    new Dictionary<string, CurioValue> { ["name"] = new CurioValue.Text("Dru 👋"), ["id"] = new CurioValue.Int64(1) },
    budget: new CurioQueryBudget(MaxRows: 1000, MaxBytes: 1048576));
var plan = command.Explain(); // Metadata only; no target-row reads or writes.
var result = command.Execute();
```

The caller owns the connection. Parameters are captured during binding, while targets/replacement values are captured at Execute; intervening ordinary mutations before execution are therefore visible. Commands are **single-use**: any Execute invocation consumes the command, including capture/preflight/closed-connection failure. Repeated Explain remains available after completion or disposal. Rebind deliberately for another attempt, after inspecting/reconciling earlier effects. An unfiltered C# command is executable without a separate flag; inspect `plan.Unfiltered` in any application UI.

### Failure reporting

`SqlUpdateException` preserves the cause and exposes `Phase` (`capture`, `preflight`, or `update`), immutable `CompletedRecordIds` / `CompletedRows`, nullable `FailedRecordId`, a source `Span`, and `AttemptedRowMayHaveChanged`.

- Capture/preflight failures have an empty completed prefix and false uncertainty: no table Update was attempted. Dynamic RHS-null failures identify the target and expression span; read failures before a row ID is available and whole-batch preflight failures may have no failed ID. General size/budget/preflight failures use the statement span.
- Once a single-row Update call is entered, a failure reports that target ID and conservative uncertainty, even if a particular error occurred before its write. Earlier returned Update calls form the acknowledged prefix; no tail target is attempted.
- The failed row may already be persisted (for example before index rebuilding fails), or dirty in cache and flushed during cleanup/later Flush. Acknowledged IDs are not an exact final effects count or a power-loss durability certificate. There is **no rollback**; inspect actual rows and repair dirty indexes explicitly before retrying. Process crashes/fatal errors cannot promise a structured report.

CLI execution errors return 1 without success stdout and emit a structured stderr `{ error }` effects report before connection cleanup, including phase/IDs/uncertainty/cause/span and `rollbackPerformed: false`. Secondary cleanup failure may append a human-readable line. Binding errors remain ordinary source-spanned diagnostics. Opening a database can create its directory/primary file even for Explain or a later error; this is not a read-only-open mode.

## Examples

Parameterized assignment:

```sql
UPDATE people
SET name = @name
WHERE id = @id;
```

Simultaneous old-row assignments:

```sql
UPDATE people
SET id = score, score = id
WHERE score IS NOT NULL;
```

An unfiltered form is valid SQL syntax; CLI execution needs `--all`:

```sql
UPDATE people SET name = NULL;
```

## Diagnostics

Missing SET, empty assignment lists, missing `=`, missing RHS, trailing commas, and incomplete WHERE are syntax errors. Introduced clauses/separators are never silently ignored. Unknown/duplicate targets and invalid input references use identifier spans; assignment type/null/range errors use RHS spans. All predicate branches and parameters bind even with WHERE FALSE/empty tables. Runtime selected-row/schema/page/index/budget failures follow the phased effects contract above, without pretending to be syntax errors.

CLI syntax/option/non-UPDATE errors and a missing unfiltered `--all` return 2 before opening storage. Binding/execution failures return 1. `sql execute` and `sql insert` reject UPDATE. Browser Parse accepts UPDATE syntax only; browser Explain rejects it and there is no HTTP UPDATE/SQL execution endpoint.

## Compatibility

No arithmetic such as `SET count=count+1`, function calls, tuple assignments, DEFAULT, FROM, target aliases, RETURNING, ORDER BY, or LIMIT. DELETE has its own separate bounded ID-capture write route; CREATE TABLE uses a separate schema-write route; DROP TABLE uses its own identity-bound retirement/removal route; transactional semantics remain deferred. PostgreSQL supports a substantially larger UPDATE language; this is Curio's explicit bounded, non-transactional subset.

## See also

[DELETE](SQL-DELETE.md) · [SELECT](SQL-SELECT.md) · [INSERT](SQL-INSERT.md) · [Table mutation contracts](TABLES.md)
