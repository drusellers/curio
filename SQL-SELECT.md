# SELECT

Describe a read query over a table, with optional joins, filtering, projection, ordering, and a limit.

> **Status: syntax only.** Curio builds an AST; it does not resolve tables, bind parameters, produce rows, or execute this statement. Parsing success is not proof that a query is semantically valid.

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

SELECT expresses the desired rows and columns without choosing a storage path. Its clauses describe source tables, matching rows, output expressions, ordering, and an optional count. The [relational executor](QUERIES.md) already has related operators, but SQL binding to those operators is not wired yet.

The parser records clauses in their required order. It does not expand wildcards, resolve aliases, choose indexes, validate comparison types, or infer result-column names. Unknown objects, duplicate output aliases, and ambiguity are deferred to binding.

### Join and predicate structure

A plain JOIN means INNER JOIN in the AST. LEFT and LEFT OUTER produce the same join kind. Every join requires ON. ON expresses matching pairs; WHERE describes a filter after the join. These positions are distinct even if their predicates look alike; moving a condition can change a left join's intended row set.

Precedence is comparisons/IS NULL, then NOT, then AND, then OR. Parentheses group predicates; AND and OR associate left. TRUE/FALSE are predicate constants, not scalar projection values. NULL comparisons are parsed without folding them; the executor's [three-valued semantics](QUERIES.md#expressions-and-nulls) apply only once binding/execution exists.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `select_item` | `*`, `alias.*`, column reference, integer/string/NULL literal, or named parameter. Wildcards cannot have output aliases. |
| `table_name` | One unquoted identifier. No schema-qualified table names or subqueries. |
| `table_alias` | Explicit AS or a bare non-reserved identifier. The parser preserves spelling but does not establish a resolution scope. |
| `column_reference` | `column` or `alias.column`. Longer paths and quoted identifiers are unsupported. |
| `predicate` | Comparisons, IS [NOT] NULL, NOT/AND/OR, groups, and TRUE/FALSE; see [shared syntax](SQL.md#expressions-and-lexical-rules). |
| `output_alias` | Explicit AS or a bare identifier. Later ORDER BY syntax may name it; visibility/type checking awaits the binder. |
| `ORDER BY` | Column/alias references only. Direction and null placement are independently optional. AST null means unspecified, not an execution default. |
| `LIMIT` | Unsigned decimal spelling or `@name`. Numeric range and parameter type are not checked by syntax. No OFFSET. |

At most 64 select items, eight joins, and 64 ORDER BY terms are accepted. Other lexical/predicate/resource caps are in [limits](SQL.md#ast-spans-and-limits). Without a bound sort there is no SQL-level result-order guarantee; physical heap/index order is not ORDER BY.

## Outputs

A `SqlSelectStatement` with Items, From, Joins, optional Where/OrderBy/Limit, and a UTF-16 Span. Select items preserve expressions and aliases; join entries preserve kind, table reference, and ON condition. Optional direction/null policies remain absent in the AST. No rows, command tag, or bound execution plan are returned.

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

Valid syntax can still fail binding later: unknown tables/columns, ambiguous names, incompatible operand types, duplicate aliases, or a LIMIT outside int32 range. Neither the playground nor `sql parse` checks these today.

## Compatibility

No SELECT without FROM, DISTINCT, aggregation, functions, arithmetic, IN/LIKE/BETWEEN, subqueries, CTEs, GROUP/HAVING, set operations, window clauses, positional ORDER BY, OFFSET, USING/NATURAL, right/full/cross-join syntax, or locking clauses. PostgreSQL accepts many of these; Curio does not. `@name` is Curio's parameter syntax, not PostgreSQL's `$1` convention.

## See also

[INSERT](SQL-INSERT.md) · [UPDATE](SQL-UPDATE.md) · [DELETE](SQL-DELETE.md) · [Shared lexical rules](SQL.md#expressions-and-lexical-rules) · [Relational operators](QUERIES.md)
