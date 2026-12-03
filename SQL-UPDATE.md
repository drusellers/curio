# UPDATE

Describe new values for selected columns of existing rows.

> **Status: syntax only.** Nothing is updated. In an executable SQL system, omitting WHERE normally selects every row; the parser preserves that omission without adding a guard or running it.

[Try UPDATE in the playground](/sql/playground?example=update) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
UPDATE table_name
SET column_name = scalar_expression [, ...]
[ WHERE predicate ]
[ ; ]
```

## Description

UPDATE records a target table, a non-empty ordered list of assignments, and an optional predicate. It does not resolve target columns, read old rows, calculate new records, or write pages. Binding and eventual execution must define assignment evaluation, schema checks, and non-transactional failure behavior separately.

WHERE describes the intended row filter. Its absence is represented as null in the AST; it is not an implicit false predicate, an error, or permission to change data. The playground is safe because it does not execute any statement, not because UPDATE is automatically narrowed.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `table_name` | One unqualified identifier. UPDATE target aliases are unsupported. |
| `column_name` | Unqualified target identifier; a qualified assignment target is rejected. Duplicate targets are a future binding check. |
| `scalar_expression` | Column reference, integer/string/NULL literal, or named parameter; no arithmetic or function calls. |
| `predicate` | Comparisons, IS [NOT] NULL, NOT/AND/OR, grouped predicates, or TRUE/FALSE. Predicate typing and name resolution are not checked. |

At most 64 assignments are accepted. Source order is retained without promising left-to-right execution semantics. Shared [lexical rules](SQL.md#expressions-and-lexical-rules), [predicate rules](SQL-SELECT.md#join-and-predicate-structure), and [limits](SQL.md#ast-spans-and-limits) apply.

## Outputs

A `SqlUpdateStatement` with Table, immutable Assignments, optional Where, and Span. Each assignment retains its target identifier, value expression, and span. No old/new rows, affected-row count, constraint result, or writeback status is produced.

## Examples

Describe a parameterized assignment:

```sql
UPDATE people
SET name = @name
WHERE id = @id;
```

Describe multiple changes:

```sql
UPDATE people
SET name = 'Dru', id = +0002
WHERE id = 1 AND name IS NOT NULL;
```

An unfiltered form is valid syntax, but is still only parsed:

```sql
UPDATE people SET name = NULL;
```

## Diagnostics

A missing SET, empty assignment list, missing `=`, missing RHS after `=`, trailing comma, or incomplete WHERE is a syntax failure. Once SET/WHERE or a separator is recognized, malformed content is not treated as absent.

Unknown columns, duplicate assignment targets, incompatible value types, missing parameters, and nullability/range errors require a binder. Even after binding is added, current storage has no WAL/transaction layer; do not infer rollback or atomic multi-row updates from a successful parse.

## Compatibility

No arithmetic such as `SET count = count + 1`, function calls, tuple assignments, DEFAULT, FROM, target aliases, RETURNING, ORDER BY, or LIMIT. PostgreSQL supports a substantially larger UPDATE language; this page documents only Curio's syntax.

## See also

[DELETE](SQL-DELETE.md) · [SELECT](SQL-SELECT.md) · [INSERT](SQL-INSERT.md) · [Table mutation contracts](TABLES.md)
