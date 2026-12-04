# INSERT

Insert one or more VALUES rows into an existing table.

> **Status: explicit non-transactional execution.** `<directory> sql insert "..."` writes rows; `sql execute` remains SELECT-only. `sql parse` and the docs playground never execute INSERT. There is no rollback, all-or-nothing multi-row promise, or power-loss durability guarantee.

[Try INSERT syntax in the playground](/sql/playground?example=insert) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
INSERT INTO table_name [ ( column_name [, ...] ) ]
VALUES ( scalar_expression [, ...] ) [, ...]
[ ; ]
```

## Description

INSERT captures new rows in SQL source order. Without a target list, every row must supply all schema columns in schema order. An explicit list maps values in list order to case-insensitive target names; omitted nullable columns become SQL NULL. Omitting a required column is an error—there are no defaults, identities, or automatic conversions. Each VALUES expression must be an integer/string/NULL literal or typed named parameter. Bare/qualified column references are accepted as syntax but rejected in this VALUES context.

Binding validates **the entire statement before any row is inserted**: names, arity, all literals/parameters, nullability/types, full encoded row sizes, and current index dirty markers/registered-file presence/key-size restrictions (not full tree integrity). A bad later VALUES row cannot leave an earlier inserted prefix during binding. Binding and Explain read schema/index metadata but not heap rows, acquire no lasting read cursor, and make no logical writes. They require mutation ownership (no active managed read cursors), because insert preflight checks the existing table mutation guard.

Execution rechecks every row's preflight before the first insert, since indexes or ownership may have changed after binding. It then calls the existing table Insert method once per row, in order, including that method's write/flush and index rebuild maintenance. An I/O failure, corruption encountered during heap access, or failed post-write index rebuild can still leave partial effects; prevalidation is **not** a transaction or future-I/O guarantee. See [failure reporting](#failure-reporting).

## Parameters

| Part | Accepted syntax and execution meaning |
| --- | --- |
| `table_name` | One unquoted identifier, resolved ordinally ignoring case. Table must exist; no alias/schema qualification or implicit creation. |
| `column_name` | Unqualified identifier, resolved ordinally ignoring case. Duplicate/unknown names fail at their source spans. Explicit lists are non-empty. |
| `scalar_expression` | Exact signed-int64 integer, Unicode string, NULL, or typed named parameter. No column reads, functions, arithmetic, casts, or coercion. |
| VALUES rows | One to 64 non-empty rows, each with exactly the target-list width (or full schema width when omitted). |
| Omitted column | NULL only if nullable; otherwise binding fails at the table reference. No implicit default values. |

Each stored row must fit the existing 4,072-byte encoded record limit, including tags/header—not merely each scalar individually. Schema/target width is at most 64. Duplicate data values/rows are permitted; indexes are non-unique. At most 64 supplied parameters use the same bare ordinal-ignore-case names, duplicate/missing/unused policy, immutable-value snapshot, null, temporal, and Unicode rules as [SELECT parameters](SQL-SELECT.md#typed-parameter-bindings). No SQL text interpolation occurs. Integer signs/zeros are parsed losslessly before exact conversion; temporal values use typed parameters rather than SQL temporal literals.

## Outputs

Syntax inspection returns a `SqlInsertStatement` with Table, ordered Columns, ordered Rows, and Span. An empty AST Columns array means the target list was omitted, not that the schema is empty. Each `SqlValuesRow` has an immutable Values array and a span including its parentheses. The parser does not validate schema/type/range or write anything.

C# execution returns `SqlInsertResult` with `AffectedRows` and immutable `RecordIds` in VALUES order. These are physical table/page/slot IDs, not generated SQL primary-key values. Successful CLI execution prints `{ command: "INSERT", affectedRows, recordIds, plan, cache }`. CLI `--explain` prints only `{ plan }`: `kind: "InsertValues"`, table identity, complete schema/nullable metadata, row count, `transactional: false`, and the failure policy. No VALUES payload or rows are returned in the plan.

## Execution and lifetime

```sh
mise cli ./data/tables-demo sql insert "INSERT INTO people (id, name) VALUES (1, @name), (2, NULL)" --param name 'text:Dru 👋'
mise cli ./data/tables-demo sql insert "INSERT INTO people (id) VALUES (3)" --explain
```

The second command is valid only if every omitted column is nullable. Both use the database you explicitly name; opening can create a missing directory/primary file, even for Explain or a later binding error. This is not a read-only-open mode and does not create a missing table. Repeat `--param name typed-value` flags in any order with `--explain`; sort/join buffer flags are not INSERT options. `sql execute "INSERT ..."` still fails before opening storage.

```csharp
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

var parsed = SqlParser.Parse("INSERT INTO people (id, name) VALUES (1, @name)");
if (!parsed.Success) throw new InvalidOperationException(parsed.Error!.ToString());
var command = SqlInsertBinder.Bind(connection, parsed.Value,
    new Dictionary<string, CurioValue> { ["name"] = new CurioValue.Text("Dru 👋") });
var plan = command.Explain(); // Metadata only; no insertion.
var result = command.Execute();
```

The caller owns the connection. Captured records/values do not change when the caller edits the parameter collection. Commands are **single-use**: any Execute invocation consumes the command, including preflight or closed-connection failures. A second invocation throws InvalidOperationException without inserting. Bind a new command deliberately for another attempt—but first reconcile prior effects, because reissuing VALUES can duplicate rows. Explain remains available repeatedly, including after execution or connection disposal; its metadata is not evidence that an insert occurred or that execution will succeed.

`CurioTable.ValidateInsert(record)` is the shared non-writing preflight used by the binder, command, and existing single-row Insert path. It checks ownership/schema/size and current index health/key limits, not heap integrity, future I/O, transactions, or recovery. Active read cursors block insert binding/preflight and execution; errors leave no new cursor/page pins. See [table mutation boundaries](TABLES.md).

### Failure reporting

`SqlInsertException` preserves the operation cause and exposes:

- `CompletedRecordIds` / `CompletedRows`: the immutable acknowledged prefix whose individual Insert calls returned successfully, including index maintenance. This is **not** an exact count of all affected rows or a power-loss durability certificate.
- `FailedRowIndex`: zero-based VALUES row index, with that row's source `Span`.
- `AttemptedRowMayHaveChanged`: false for execute-time preflight failure (no insert attempted, empty prefix); true once the failing single-row Insert call was entered. This is deliberately conservative even if a particular failure happened before its heap write. No later VALUES row is attempted.

The failed attempted row may be persisted despite not returning an ID—for example, heap flush can succeed before index rebuilding fails. It may also remain dirty in cache and reach disk on later Flush/disposal. There is **no rollback**. Dirty index markers retain existing fail-closed behavior; repair with explicit index rebuild and inspect actual rows before retrying. Process crashes/fatal errors cannot promise a structured effects report.

CLI execution failures return code 1, leave stdout without success JSON, and write a structured stderr `{ error }` report containing the acknowledged IDs/count, failed index, source span, conservative uncertainty flag, operation cause, and `rollbackPerformed: false`. This report is emitted before connection cleanup so a cleanup/writeback failure cannot hide it; a secondary cleanup failure may append a human-readable error line. Binding/preflight rejection during Bind has no INSERT effects and uses the usual binding diagnostic instead. Successful output/row IDs do not promise crash-atomic commits or recovery.

## Examples

Supply target names:

```sql
INSERT INTO people (id, name)
VALUES (1, 'Dru');
```

Multiple rows with a captured parameter and null:

```sql
INSERT INTO people (id, name)
VALUES (1, 'Dru'), (2, @name), (3, NULL);
```

Omit the target list (requires a matching two-column schema):

```sql
INSERT INTO people
VALUES (+0004, 'Ada''s notebook');
```

Parsing any example is not evidence of a valid insertion; the named schema, types, nullability, and supplied parameters must satisfy binding.

## Diagnostics

Missing INTO/VALUES, empty rows, a missing value after a comma, unmatched parentheses, or extra statements are syntax failures. A recognized comma requires the following value/row; `VALUES (1,` reports missing content at EOF.

Binding errors use half-open UTF-16 spans: identifiers for target-name mistakes, expressions for value/type/null/range errors, rows for arity/encoded-size/index preflight errors, and the statement span for external duplicate/invalid/unused bindings. A later-row binding error leaves every row uninserted. Metadata I/O failures remain ordinary operation failures without writes by the binder.

CLI syntax/option/non-INSERT errors return 2 before opening storage; binding and execution/storage failures return 1. `--explain` performs full binding/preflight but never calls Execute. Browser Parse stays syntax-only; browser Explain accepts SELECT only and rejects INSERT without executing it. There is no HTTP INSERT/SQL execution endpoint.

## Compatibility

No INSERT SELECT, DEFAULT VALUES, DEFAULT expressions, conflict clauses, RETURNING, identity overrides, table aliases, or batch scripts. UPDATE uses its own separate write route and capture/preflight contract; DELETE also uses a separate bounded-capture write route; CREATE TABLE uses an explicit schema-write route, and DROP TABLE uses a separate identity-bound retirement/removal route. Curio's scalar subset excludes arithmetic/functions and typed temporal SQL literals. This is Curio's existing table mutation mechanism, not PostgreSQL INSERT compatibility or transactional behavior.

## See also

[SELECT](SQL-SELECT.md) · [UPDATE](SQL-UPDATE.md) · [CREATE TABLE](SQL-CREATE-TABLE.md) · [Tables and catalog](TABLES.md) · [Shared lexical rules](SQL.md#expressions-and-lexical-rules)
