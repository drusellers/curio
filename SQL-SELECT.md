# SELECT

Describe a read query over a table, with optional joins, filtering, projection, ordering, and a limit.

> **Status: supported SELECT subset.** The explicit database CLI executes projection, typed named parameters, INNER/LEFT joins, WHERE, ORDER BY, and LIMIT. `sql parse` and the playground's Parse button remain syntax-only; Explain SELECT binds against the playground's demo schema without running the query. Parsing success is not proof of semantic validity.

[Try SELECT in the playground](/sql/playground?example=select) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
SELECT select_item [, ...]
FROM table_name [ [ AS ] table_alias ]
[ { [ INNER ] JOIN | LEFT [ OUTER ] JOIN }
    table_name [ [ AS ] table_alias ] ON predicate ] ...
[ WHERE predicate ]
[ ORDER BY column_reference [ ASC | DESC ] [ NULLS { FIRST | LAST } ] [, ...] ]
[ LIMIT { unsigned_integer | @parameter } ]
[ ; ]

select_item = * | table_alias.* | scalar_expression [ [ AS ] output_alias ]
```

Square brackets mark optional syntax; braces enclose alternatives; `...` means repetition. FROM is required. This is the Curio subset, not the PostgreSQL SELECT grammar.

## Description

SELECT expresses the desired rows and columns without choosing a storage path. Its clauses describe source tables, matching rows, output expressions, ordering, and an optional count. The [relational executor](QUERIES.md) supplies the operators; the separate `ACM.Curio.Sql.Execution` library binds queries to scans → left-to-right joins → filter → sort → projection → limit, omitting absent clauses. Sorting before projection preserves access to non-projected input columns without adding hidden output fields.

The parser records clauses in their required order without resolving names or types. The execution binder resolves tables/aliases/columns case-insensitively (ordinal), rejects ambiguous bare references, expands wildcards in source/schema order, and validates all expressions before reading rows—even on empty tables or unreachable boolean branches. It always uses a table scan, not automatic index selection.

### Join and predicate structure

A plain JOIN means INNER JOIN in the AST. LEFT and LEFT OUTER produce the same join kind. Every join requires ON. ON expresses matching pairs; WHERE describes a filter after the join. These positions are distinct even if their predicates look alike; moving a condition can change a left join's intended row set.

Precedence is comparisons/IS NULL, then NOT, then AND, then OR. Parentheses group predicates; AND and OR associate left. TRUE/FALSE are predicate constants, not scalar projection values. NULL comparisons are parsed without folding them; execution uses the executor's [three-valued semantics](QUERIES.md#expressions-and-nulls): comparisons with null yield unknown, and WHERE keeps only true.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `select_item` | `*`, `alias.*`, column reference, integer/string/NULL literal, or named parameter. Wildcards cannot have output aliases. |
| `table_name` | One unquoted identifier. No schema-qualified table names or subqueries. |
| `table_alias` | Explicit AS or a bare non-reserved identifier. The parser preserves spelling but does not establish a resolution scope. |
| `column_reference` | `column` or `alias.column`. Longer paths and quoted identifiers are unsupported. |
| `predicate` | Comparisons, IS [NOT] NULL, NOT/AND/OR, groups, and TRUE/FALSE; see [shared syntax](SQL.md#expressions-and-lexical-rules). |
| `output_alias` | Explicit AS or a bare identifier. Visible as an unqualified ORDER BY name (ahead of input names), but not in WHERE or sibling select expressions. |
| `ORDER BY` | Column/alias references only. Direction and null placement are independently optional. AST null means unspecified; binding defaults to ASC and NULLS LAST independently for every key. |
| `LIMIT` | Unsigned decimal spelling or `@name`. Syntax preserves spelling; binding requires a non-null int64 parameter or literal in 0..2147483647. No OFFSET. |

At most 64 select items, eight joins, and 64 ORDER BY terms are accepted. Other lexical/predicate/resource caps are in [limits](SQL.md#ast-spans-and-limits). Without a bound sort there is no SQL-level result-order guarantee; physical heap/index order is not ORDER BY.

## Outputs

A `SqlSelectStatement` with Items, From, Joins, optional Where/OrderBy/Limit, and a UTF-16 Span. Select items preserve expressions and aliases; join entries preserve kind, table reference, and ON condition. Optional direction/null policies remain absent in the AST. Syntax inspection returns no rows or bound plan. Explicit execution returns columns, typed rows with source lineage, the bound operator plan, and cache statistics; `--explain` returns only columns and plan.

## Single-table execution

```sh
mise cli ./data/tables-demo sql execute "SELECT p.id, p.name AS person FROM people p WHERE p.id >= 1"
mise cli ./data/tables-demo sql execute "SELECT * FROM people WHERE name IS NULL" --explain
```

- An alias hides the original table qualifier: `people.id` is invalid after `FROM people p`; use `p.id` or `id`. Output aliases are not visible in WHERE.
- Column projections default to the canonical schema column name. Integer/string/NULL and parameter projections require an explicit alias. Output names must be unique ignoring case; use distinct aliases for repeated columns. Expanded output is limited to 64 columns.
- Integers convert exactly to signed int64; text is Unicode; NULL stays untyped. No implicit coercion. Temporal columns and parameters retain their types, including datetimez offsets and 100 ns precision. Comparisons use matching scalar types (datetimez by UTC instant). Temporal SQL literals/casts remain unsupported; supply typed temporal parameters instead.
- `*` and `qualifier.*`, comparisons, IS [NOT] NULL, NOT/AND/OR, groups, and TRUE/FALSE predicates are executable. INNER/LEFT joins, ORDER BY, and LIMIT are executable with the contracts below. Without ORDER BY there is no promised SQL result order.
- Syntax/usage/non-SELECT errors return code 2 before opening storage. Binding/storage/read failures return 1 with no partial JSON. Like other database commands, opening can create the directory and `primary.dat`; this is **not** a read-only-open mode. SELECT itself makes no logical writes.

C# callers parse using `SqlParser.Parse`, then pass a successful statement to `SqlSelectBinder.Bind(connection, statement)` in `ACM.Curio.Sql.Execution`. The returned `CurioQuery` exposes `Columns`, `Explain()`, and streaming `Execute()`. Binding reads metadata but never scans rows. The caller owns the explicitly opened connection and must dispose enumerators when stopping early. Plans are reusable against current rows, not snapshots; execution after connection disposal fails. Active cursors block managed mutation/close and hold no page pins between rows. Sort and join-right buffers are bounded as described below; existing engine predicate-depth and record-size limits still apply.

## Joins and source scopes

```sh
mise cli ./data/query-demo sql execute "SELECT p.id AS person_id, p.name, i.item FROM people p LEFT JOIN items i ON p.id = i.owner ORDER BY person_id, i.item LIMIT 10"
mise cli ./data/query-demo sql execute "SELECT p.id, i.item FROM people p JOIN items i ON p.id=i.owner AND i.owner>=@minimum" --param minimum int64:1 --buffer-rows 1000 --buffer-bytes 1048576 --explain
```

[Explain a left join in the demo playground](/sql/playground?example=select-join).

- JOIN and INNER JOIN are equivalent; LEFT JOIN and LEFT OUTER JOIN are equivalent. Up to eight joins bind left-to-right. Each ON sees only prior sources plus its new right input—not future sources or SELECT output aliases. WHERE sees all joined sources, but not output aliases. ORDER BY retains its output-name-first rule, then resolves a unique input reference.
- A source's visible qualifier is its explicit alias, or its table name if unaliased. Explicit aliases hide original table names. Qualifiers must be distinct ignoring case across the statement; self joins need distinct aliases. Qualified references name exactly one source; bare columns must be unique in the current scope even for empty inputs or LIMIT 0. Diagnostics distinguish unknown names, ambiguous columns, and duplicate aliases.
- `*` expands sources in FROM/join order and columns in schema order. `p.*` expands just p. Default output names remain canonical **bare column names**, not automatically qualified names. Duplicate output names (including wildcard overlaps or self joins) are rejected: select individual columns with distinct output aliases instead. Final output remains capped at 64 columns; full joined inputs are capped at 256 before projection, without pruning unused columns.
- Each join uses the existing nested-loop operator: the full right input is buffered once when the first left row is found, then probed in right-input order for each left row. An empty left never reads the right. Duplicate matches remain duplicate rows; only true ON predicates match, so null comparisons do not match. Runtime is O(left × right), not hash/index-assisted execution.
- LEFT preserves each unmatched left row with null-padded right values. All right columns become nullable in result metadata. WHERE runs **after** all joins; moving a condition from ON to WHERE can remove unmatched rows. Curio performs no predicate pushdown or join reordering. Later ON conditions can use padded earlier sources with normal three-valued semantics.
- Lineage contains matched row IDs in source order; padded right sides add no ID. `SourceId` remains the first contributing ID for compatibility, while `SourceIds` carries all contributors, including repeated IDs in self joins. Projection/order/limit preserve this lineage.
- SQL qualifiers remain flat across multiple joins. The binder maps them to the executor's nested left/right paths rather than leaking nested paths into SQL syntax. Plans show these actual physical paths and each ON predicate; they do not imply an extra SQL qualifier or source.
- Default budgets are 10,000 rows / 16 MiB accounted bytes **per join-right buffer**, independently of other joins and sorting. CLI `--buffer-rows` / `--buffer-bytes` require JOIN or ORDER BY and apply independently to every buffer created by that query, not to total memory or output cardinality. A positive LIMIT can skip later output/left reads but does not bypass right buffering once it starts; LIMIT 0 skips every buffer while still binding all names/types/parameters/budgets.
- In C#, use `SqlSelectBinder.Bind(connection, statement, parameters, sortBudget: null, joinBudget: new CurioQueryBudget(MaxRows: 1000, MaxBytes: 1048576))`. A join budget requires at least one JOIN and applies independently to each right buffer. The preserved four-argument overload still configures sorting only; a supplied sort budget requires ORDER BY. Both limits must be positive; exact limits succeed and overflow fails with cleanup rather than spilling. Existing pipeline (24 operators) and width limits still apply; eight joins plus all other SELECT operators fit within 21 occurrences.
- Active joins hold managed read ownership while yielding buffered matches, without page pins between yields. Caller disposal, completion, and failures release scopes. Plans are reusable against current rows, not snapshots. No logical writes, transactions, SQL mutations, additional join kinds/strategies, or arbitrary database access in the docs are introduced.

## Ordering, limits, and sort budgets

```sh
mise cli ./data/tables-demo sql execute "SELECT name AS person FROM people p ORDER BY p.id DESC, person ASC NULLS LAST LIMIT 2"
mise cli ./data/tables-demo sql execute "SELECT id, name FROM people ORDER BY name LIMIT @count" --param count int64:2 --buffer-rows 1000 --buffer-bytes 1048576 --explain
```

- An unqualified ORDER BY name resolves to a unique output name first, then to an input column. For `SELECT id AS original, score AS id ... ORDER BY id`, the key is the score expression. `ORDER BY p.id` explicitly uses input id, bypassing output aliases. Table aliases still hide the original table qualifier.
- Non-projected input columns are valid keys, including with a full 64-column output. Literal/NULL/parameter output aliases are valid constant keys; the actual scalar expression is bound and constant sorts are not optimized away. Direct ORDER BY literals, parameters, ordinals, functions, and arithmetic remain outside the grammar.
- Each of up to 64 keys defaults to **ASC, NULLS LAST**, regardless of direction. This differs from PostgreSQL's default null policy for DESC. NULLS FIRST/LAST is independent of ASC/DESC. Text sorts ordinally; temporal ordering uses wall-clock datetime, UTC-instant datetimez, and signed duration. Ties across all keys preserve input order—there is no hidden id tie breaker.
- LIMIT accepts unsigned decimal syntax (including leading zeros) or a supplied **non-null int64** parameter in `0..2147483647`. There is no string coercion, null-as-unlimited, negative count, OFFSET, or LIMIT ALL. Missing/type/range errors point at the count expression. A limit parameter counts as used, including when also referenced elsewhere.
- All ON/projection/filter/order names, aliases, values, parameters, and budgets bind even for empty inputs and LIMIT 0. A bound zero limit never pulls the source, sort, or projection and acquires no execution read scope. Binding itself may still read catalog metadata.
- A positive limit does not prefetch an extra output row. Without sorting it can avoid later heap reads. With ORDER BY, sorting consumes the **entire filtered input** before emitting anything, even for LIMIT 1; later corruption or budget overflow is therefore still observable. No top-N rewrite, index-order selection, or spilling is implied.
- Default sort budgets are 10,000 rows / 16 MiB accounted bytes. CLI `--buffer-rows <positive-int32>` and `--buffer-bytes <positive-int64>` require JOIN or ORDER BY and apply independently to every join-right/sort buffer. In C#, use `SqlSelectBinder.Bind(connection, statement, parameters, new CurioQueryBudget(MaxRows: 1000, MaxBytes: 1048576))`; supplying a budget without ORDER BY is an error. Existing two-/three-argument APIs retain default budgets.
- Sorting retains and charges full filtered **input rows**, including unselected columns, not just projected output. Row/byte limits are inclusive and overflow throws rather than spilling. Byte accounting and its limits (not an exact CLR heap cap, not a cap on CLI result materialization) are described in [buffer budgets](QUERIES.md#buffer-budgets).
- The bound plan exposes Sort keys/expressions, direction/null policy, blocking behavior/budgets, projection, and final Limit count. Active buffered cursors keep the managed read scope after the child finishes and release it on completion, error, or early disposal; they hold no page pins between yields. Rows retain their original lineage.
- Demo Explain on the docs site supports the same join, ordering, and literal-limit semantics with default budgets but never executes the query. It still has no parameter-input surface, so `LIMIT @count` reports a missing binding there.

## Typed parameter bindings

```sh
mise cli ./data/tables-demo sql execute "SELECT id, name FROM people WHERE id >= @minimum" --param minimum int64:1
mise cli ./data/tables-demo sql execute "SELECT @label AS label, id FROM people WHERE name = @name" --param label 'text:Matched 👋' --param name text:Dru --explain
```

Repeat `--param <bare-name> <typed-value>` in any order with `--explain`. Values use the existing `null`, `int64:`, `text:`, `datetime:`, `datetimez:`, and `duration:` formats; quote arguments containing spaces or shell metacharacters. Values are data, never interpolated into SQL. CLI numeric conversion is exact, including signed int64 boundaries; overflow or malformed values/options are usage errors (code 2) before database opening. Missing/unused bindings and comparison type mismatches are binding errors (code 1), including in explain mode.

```csharp
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

var parsed = SqlParser.Parse("SELECT id, @label AS label FROM people WHERE id >= @minimum");
if (!parsed.Success) throw new InvalidOperationException(parsed.Error!.ToString());
var parameters = new Dictionary<string, CurioValue>
{
    ["minimum"] = new CurioValue.Int64(1),
    ["label"] = new CurioValue.Text("Matched 👋"),
};
var query = SqlSelectBinder.Bind(connection, parsed.Value, parameters);
foreach (var row in query.Execute()) { /* consume the row */ }
```

- The API accepts an `IEnumerable<KeyValuePair<string, CurioValue>>` (including dictionaries), enumerated once during binding, with at most 64 entries. Omitted/null collections mean no bindings. Values are the engine's immutable scalar variants; no CLR numeric/string conversions or SQL type inference occur here.
- Keys are bare 1..64-character ASCII identifiers without `@`, matched ordinally ignoring case regardless of the collection comparer. Reserved-word names such as `select` are allowed (`@select` in SQL). Repeated references share one supplied value; duplicate supplied names, missing references, and unused supplied bindings are errors. All predicate branches bind, even when runtime evaluation would short-circuit or the table is empty.
- Supply `CurioValue.Null`, not CLR null. It is an untyped SQL null, not a typed-null declaration or coercion. Its projection type is null/nullable; comparisons yield unknown against any scalar type and `IS NULL` is true. There is no inference that changes a parameter's supplied type from context.
- Each supplied value is validated using the existing one-value record limits/Unicode rules, including unused values. The collection is copied, so subsequent caller edits/removal cannot change the bound plan. Rebind to change values or types; repeated execution still sees current table rows, not a transaction snapshot.
- Missing bindings point at the parameter's source span; type errors point at the comparison. Duplicate/invalid/unused supplied bindings and count overflow use the statement span because the supplied collection has no SQL source location. The existing two-argument Bind API remains available.
- Bound plans inline captured values like literals. CLI JSON/Explain can therefore reveal parameter contents; do not treat plans or command-line arguments as secret-safe output.
- The docs playground still accepts SQL text only, not parameter values. Parse accepts parameter syntax; demo Explain reports missing bindings for referenced parameters. Use the C# API or CLI for parameterized queries.

## Examples

Read a named projection:

```sql
SELECT id, name AS person
FROM people;
```

Keep ON and WHERE visible in a left join:

```sql
SELECT p.id AS person_id, i.item
FROM people AS p
LEFT JOIN items AS i ON p.id = i.owner
WHERE p.id >= @minimum
ORDER BY person_id DESC NULLS LAST
LIMIT @count;
```

Group predicates explicitly:

```sql
SELECT p.*, 'Dru''s 👋' AS label, NULL AS absent
FROM people p
WHERE NOT (p.id < 0 OR p.name IS NULL) AND TRUE;
```

The sample names and parameters need not exist to parse. That is a syntax property, not a successful query against a database.

## Diagnostics

An introduced FROM/JOIN/ON/WHERE/ORDER BY/LIMIT clause requires its remaining content. A comma requires another item; a trailing comma is not ignored. Error offsets are UTF-16 units, with one-based line/column. For example, an incomplete `WHERE id =` reports missing content at EOF.

Explicit execution reports unknown tables/columns/qualifiers, ambiguous columns, duplicate table aliases, incompatible operand types, duplicate output names, out-of-int64 literals, and unsupported execution clauses as binding errors with half-open UTF-16 spans. The playground's Explain SELECT button performs these checks against its fixed demo schema; its Parse button and `sql parse` do not.

## Compatibility

No SELECT without FROM, DISTINCT, aggregation, functions, arithmetic, IN/LIKE/BETWEEN, subqueries, CTEs, GROUP/HAVING, set operations, window clauses, positional ORDER BY, OFFSET, USING/NATURAL, right/full/cross-join syntax, or locking clauses. PostgreSQL accepts many of these; Curio does not. `@name` is Curio's parameter syntax, not PostgreSQL's `$1` convention.

## See also

[INSERT](SQL-INSERT.md) · [UPDATE](SQL-UPDATE.md) · [DELETE](SQL-DELETE.md) · [Shared lexical rules](SQL.md#expressions-and-lexical-rules) · [Relational operators](QUERIES.md)
