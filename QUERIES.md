# Relational queries

Curio has a **pull-based relational executor**, independent of SQL syntax. It composes table/index scans, predicates, named projections, stable ordering, nested-loop inner/left joins, and limits into bound operator pipelines. Aggregation and automatic access-path selection are not implemented yet. The independent [SQL parser](SQL.md) can inspect syntax without executing this pipeline; a separate [SQL binder](SQL-SELECT.md#single-table-execution) now maps SELECT projection, typed parameters, INNER/LEFT joins, WHERE, ORDER BY, and LIMIT into these operators; [SQL scope rules](SQL-SELECT.md#joins-and-source-scopes) are distinct from the API's nested left/right names.

![Left join, blocking sort, and limit with worked rows](/assets/query-flow.svg)

[Open the row-flow diagram at full size](/assets/query-flow.svg).

## CLI

For a fresh directory:

```sh
mise cli ./data/query-demo table create people id:int64 'score:int64?' name:text
mise cli ./data/query-demo table insert people int64:1 null text:Dru
mise cli ./data/query-demo table insert people int64:2 int64:10 text:Ada
mise cli ./data/query-demo table insert people int64:3 int64:20 text:Grace
mise cli ./data/query-demo index create by_score people score

mise cli ./data/query-demo query people --where score ge int64:10 --select id:person_id,name --limit 2
mise cli ./data/query-demo query people --where score is-null --select name
mise cli ./data/query-demo query people --index by_score --lower int64:10 --upper int64:20 --select name,score --limit 1
mise cli ./data/query-demo query people --where score ge int64:10 --select name --explain
```

Options:

| Option | Meaning |
| --- | --- |
| `--where column eq/ne/lt/le/gt/ge value` | Typed literal comparison; repeat for AND filters |
| `--where column is-null/is-not-null` | Explicit null test; no value argument |
| `--index name` | Explicit index scan instead of table scan |
| `--lower value`, `--upper value` | Inclusive index bounds; require `--index`; quote `'*'` for unbounded |
| `--select source[:alias],...` | Ordered named columns; repeat to append projections |
| `--literal alias value` | Append a literal output, including null |
| `--join inner\|left table left-column right-column` | One equality join; output references are `left.name` and `right.name` |
| `--order-by column[:asc\|desc[:first\|last]],...` | Ordered sort keys; repeat to append; defaults ascending/nulls last |
| `--buffer-rows n`, `--buffer-bytes n` | Positive per-buffer budgets; require join or ordering |
| `--limit n` | Non-negative int32 count; zero does not pull the source |
| `--explain` | Bind and print columns/plan without executing rows |

Without projection options, all source columns are returned. Any `--select`/`--literal` options define the complete output in their occurrence order. Duplicate aliases are rejected case-insensitively. Typed values use [the existing scalar syntax](TYPES.md). Single-value options cannot be repeated. CLI pipeline order is always **scan → optional join → repeated filters → projection → optional sort → limit**, regardless of where flags appear. Filters bind before projection; sort keys bind after projection. The CLI supports one table equality join; the API supports nested joins, custom aliases, arbitrary predicates, and query inputs.

Data output includes `plan`, `columns`, `rows`, and cache counters. Each row contains `sourceId` (first contributing table/page/slot), ordered `sourceIds` lineage, and ordered tagged `values`; int64/temporal values remain strings for precision. Explain output has no `rows` field. CLI results are materialized before printing, so bind/read failures do not emit partial JSON; API consumers can stream.

Syntax/payload errors return exit code 2 before opening storage. Schema/access-path binding and execution errors return 1. Like other database CLI commands, connection opening can create a missing database directory/primary file; this is not a read-only-open mode.

## Operators and plans

The API composes immutable pipelines in the order requested:

```csharp
using ACM.Curio;
using ACM.Curio.Types;

var table = connection.OpenTable("people");
var query = CurioQuery.TableScan(table)
    .Where(new CurioPredicate.Compare(
        new CurioScalarExpression.Column("score"), CurioComparison.GreaterOrEqual,
        new CurioScalarExpression.Literal(new CurioValue.Int64(10))))
    .SelectColumns("id", "name")
    .Limit(2);

var plan = query.Explain();
foreach (var row in query.Execute())
{
    // row.Record.Values follows query.Columns; row.SourceId identifies the original row.
}
```

The corresponding physical tree is:

```text
Limit(2)
└── Project(id, name)
    └── Filter(score >= int64:10)
        └── TableScan(people)
```

`CurioQuery.IndexScan(table, index, lower, upper)` selects an index explicitly. Its table ID and database identity must match the table. Plans include source identity, bounds, operator order, predicates, and projection aliases. Explain is a pure inspection of an already bound plan; binding may read catalog metadata, but does not scan heap/tree rows. It does not pre-validate every data page or estimate costs.

There is no optimizer, predicate pushdown, implicit index choice, or limit reordering. `scan.Limit(1).Where(predicate)` can differ from `scan.Where(predicate).Limit(1)`. Table order is physical page/slot order; index order is key then row ID. A limit without a sort therefore depends on the chosen access path.

**An index scan omits null keys**, even with unbounded endpoints. It is an explicitly restricted input, not an interchangeable scan for every predicate. For example, an index on score cannot find `score is-null`; use a table scan. Future automatic planning must prove coverage rather than silently changing the row set.

## Ordering

```sh
mise cli ./data/query-demo query people --select id,score:rank --order-by rank:desc:first,id:asc --limit 2
```

The API uses `query.OrderBy(new CurioSortKey("score", CurioSortDirection.Descending, CurioNullPlacement.First))`. Supply multiple keys in priority order. Each key has an independent direction and null placement; descending does **not** reverse null placement. Defaults are ascending and nulls last. Non-null comparisons use the shared scalar ordering described below. Always-null columns are valid keys. `OrderByExpressions(budget, new CurioSortExpressionKey(expression, direction, nulls), ...)` also binds column/literal scalar expressions against the input schema using the same operator and budgets; `OrderBy` remains the column-name convenience API. SQL uses expression keys to resolve output aliases before projection while retaining non-projected input keys. See [SQL ordering rules](SQL-SELECT.md#ordering-limits-and-sort-budgets).

Ties across all keys preserve **input order**, using an explicit input ordinal as the final comparison key. Results are repeatable for the same input order, not guaranteed identical across different access paths when keys tie. Add a unique key if that matters. There is no hidden primary-key tie breaker.

Sort is a blocking operator: it consumes and validates the entire input before its first result. `OrderBy(...).Limit(1)` still reads all sort input; `Limit(1).OrderBy(...)` sorts only that prefix. Zero limit above sort never pulls it. No top-N rewrite, index-order optimization, or external spilling is implemented. Plans expose `Sort`, keys, directions, null placement, stable ties, and budgets.

## Inner and left joins

Using the people table above, create a fresh items table once:

```sh
mise cli ./data/query-demo table create items owner:int64 item:text
mise cli ./data/query-demo table insert items int64:2 text:book
mise cli ./data/query-demo table insert items int64:2 text:pen
mise cli ./data/query-demo query people --join left items id owner --select left.id:id,left.name:person,right.item:item --order-by id:asc,item:asc:last
mise cli ./data/query-demo query people --join inner items id owner --where right.item eq text:book --explain
```

The CLI join arguments are kind, right table, left input column, and right input column. It binds an equality condition `left.id = right.owner` in this example. All joined column references are qualified, even when names are unique. Neither bare `id` nor bare `item` is a joined input column. Explicit projection aliases can flatten the output for subsequent sorting.

The API joins arbitrary pipelines and supports full predicates:

```csharp
var joined = CurioQuery.TableScan(connection.OpenTable("people"))
    .Join(CurioQuery.TableScan(connection.OpenTable("items")),
        new CurioPredicate.Compare(new CurioScalarExpression.Column("p.id"),
            CurioComparison.Equal, new CurioScalarExpression.Column("i.owner")),
        CurioJoinKind.Left, leftAlias: "p", rightAlias: "i")
    .SelectColumns("p.id", "i.item")
    .OrderBy(new CurioSortKey("p.id"));
```

- Inputs must belong to the same live database connection. Inner and left joins are supported; right/full/semi/anti joins are not.
- The operator first pulls one left row; an empty left never pulls the right. It then buffers the right input **once**, in order, and probes every right row for each left row. Runtime is O(left × right); this operator retains the bounded right buffer plus current rows, in addition to any child-operator buffers. No hash/index-assisted strategy is chosen automatically.
- True ON predicates match; False/Unknown do not. Null equality keys therefore never match each other. Duplicate matches are preserved. A constant-true API predicate expresses a cross product.
- Inner joins emit matching pairs only. Left joins emit matching pairs, or one null-padded right side if no pair matches. All right output columns become nullable for left joins. A WHERE after the join filters its output, including padded nulls; it is not an ON condition.
- Results follow left input order, then right input order. An empty buffered right makes inner join stop after the first left pull; left join emits all left rows with padding.
- Each join prefixes every current input name with its alias. Nested joins can create paths such as `j.p.id`; bind the complete path. Aliases themselves are distinct plain identifiers. Qualified references and projection names consist of identifier segments separated by dots; this does not extend persistent table/column naming rules.
- Join output is capped at 256 columns. Total pipeline occurrences, counting both join branches (including reused subqueries), remain capped at 24 operators. There is no implicit pruning of unused columns.

Plans expose `NestedLoopJoin`, join kind, ON condition, both input plans, and the blocking right-buffer budget. A parent limit can avoid later left pulls, but not right buffering once a non-empty left is found. Partial scans still do not certify unvisited data integrity.

## Buffer budgets

`CurioQueryBudget(MaxRows: 10_000, MaxBytes: 16 * 1024 * 1024)` is the default **per sort or join-right buffer**. Customize with `OrderBy(budget, keys)` or `Join(..., budget: budget)`. CLI budget flags apply independently to every buffer it creates, not as a total query-memory budget.

Both limits must be positive and bind even for empty inputs/zero limits. Exactly MaxRows succeeds; attempting to retain another row throws a clear operation error. Byte accounting charges 64 per row, 24 per contributing ID, and per value 24 plus its single-value encoded-record size, plus two bytes per text UTF-16 code unit. Repeated/shared values are charged repeatedly, conservatively. This is an **accounted-payload budget, not an exact CLR heap or buffer-pool limit**; metadata, allocator overhead, caller-retained rows, and CLI result materialization are not capped by it.

Overflow or input failure releases cursors/scopes and never writes logical data or spills temporary files. Sort emits nothing until buffering succeeds; a join can fail later while streaming left rows after earlier matches. CLI materialization prevents partial data JSON in either case. Use limits for potentially large join outputs; output cardinality itself is not capped by the right-buffer budget.

## Expressions and nulls

Scalar expressions are column references and typed literals. API predicates support comparisons, `IsNull` (optionally negated), `And`, `Or`, `Not`, and constant truth values. Column-to-column comparisons and logical combinations are available through the API; the first CLI accepts literal RHS comparisons and repeated AND filters, not a text expression language.

Binding checks all columns, aliases, operator values, and compatible operand types before reading rows—even on empty tables, with limit zero, or in a branch that can short-circuit. There are no implicit casts. Literal null has no declared scalar type; comparing it to anything produces unknown.

- Comparisons involving null, including null equal to null and null not-equal to a value, produce **Unknown**.
- Filters retain **True** only; False and Unknown are both removed.
- `IsNull`/`IsNotNull` always produce True/False.
- False AND anything is False; True OR anything is True.
- Unknown AND True is Unknown; Unknown OR False is Unknown.
- Unknown AND False is False; Unknown OR True is True.
- NOT Unknown remains Unknown; NOT swaps True/False.

These are explicit three-valued predicate semantics, not a new persisted boolean scalar type or a claim of full SQL support. Non-null comparisons use the same ordering as indexes: signed int64/duration, wall-clock datetime ticks, datetimez UTC instants, and ordinal UTF-16 text. Different retained datetimez offsets can compare equal by instant while remaining distinct value representations.

## Projection and row ownership

`Select` accepts `CurioProjection(alias, expression)` entries; `SelectColumns` is a shortcut. Projections preserve requested order, can repeat an input under different aliases, and can contain constants. Later operators bind against the projected aliases, not removed source names. Names are plain identifiers or dot-separated qualified paths; every segment shares the table identifier rules. Aliases are case-insensitively unique.

`query.Columns` describes name, optional scalar type, and nullability. A constant-null projection has `Type = null` and `IsNullable = true`; this is not a declared table null type. Outputs and metadata are immutable snapshots. `row.SourceIds` lists real contributing IDs in left-to-right order, preserving duplicates for self-joins and carrying no fabricated ID for an unmatched right side. Projection, sort, and limit retain this list. `row.SourceId` remains the first contributing ID for single-source compatibility; it is not the whole lineage of a joined row. Lineage is flat ordered IDs, not an alias-to-row map. Source IDs are diagnostic lineage, **not permission to write a projected/joined record back as a full source row**.

A projection may produce an in-memory row larger than the 4072-byte storage-record budget by repeating fields. Persisting it still requires normal schema/encoding limits. Individual literals use the single-value codec limit; projection count is 1..64. Pipelines are bounded to 24 operators and predicate depth to 32 to keep execution/plan recursion bounded.

## Pulling, disposal, and consistency

`Execute`, `CurioTable.EnumerateRows`, and `CurioIndex.EnumerateRange` are lazy `IEnumerable` sources. Table `Scan` and index `Range` retain their materialized compatibility APIs. Table scans hold one page snapshot; index scans hold visited node contents and fetch matching heap rows on demand. Limits do not prefetch an extra input row. Zero limit checks the owning connection's lifetime but never opens the input cursor.

From the first source pull until completion/disposal, a managed read scope blocks connection/table/catalog/index mutations and connection close. Multiple read cursors can coexist; this is not thread safety or MVCC. Release manual page leases before starting a streamed scan, and dispose cursors before mutation/close. Primary `PinPage` is also blocked during a read cursor. Raw cache-source/direct-file writes can bypass the protocol and are unsupported interleavings.

Sort and join also own scopes around buffering and output, so source EOF does not accidentally permit mutation while buffered results are still being yielded. Blocking buffers are independent of the page cache and work with a one-frame pool.

Page pins are released **before yielding**; retained row/value snapshots stay valid through cache eviction. Use `foreach`, LINQ terminal operations, or `using` on a manual enumerator so early termination and exceptions release the read scope. A rejected close leaves the connection usable; dispose the cursor and retry. An unstarted enumerator holds no scope.

Plans are reusable, not transaction snapshots. A new execution can observe mutations made after an earlier cursor was disposed. A disposed connection rejects execution; immutable plan metadata remains inspectable. Dirty-index health is rechecked when the source is pulled, so a failed index rebuild between binding and execution cannot serve stale rows.

Whole visited pages/nodes are validated when loaded, even if only one row is requested. A partial scan does not validate unvisited heap rows/pages or finish an index's full entry-count check. API consumers may receive a prefix then a read error; iterator cleanup releases resources. Queries perform no logical mutations, but normal dirty-cache writeback is allowed. The executor adds no new on-disk encoding, persisted query format, transaction, or snapshot isolation. SQL syntax inspection is a separate layer; it is not yet bound to execution.
