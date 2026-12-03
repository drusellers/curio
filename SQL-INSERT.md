# INSERT

Describe one or more VALUES rows for insertion into a table.

> **Status: syntax only.** No rows are inserted. Parsing does not open a database, validate a schema, bind parameters, or provide transaction guarantees.

[Try INSERT in the playground](/sql/playground?example=insert) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
INSERT INTO table_name [ ( column_name [, ...] ) ]
VALUES ( scalar_expression [, ...] ) [, ...]
[ ; ]
```

## Description

INSERT describes new row values and, optionally, their target columns. The AST preserves the supplied column and row order. Each VALUES row must be non-empty; explicit empty column lists are not accepted.

Without a column list the AST Columns array is empty. This records omission, not a schema-derived column expansion. A future binder must determine the target order and validate each row against it. The parser deliberately accepts duplicate target names, differing row widths, nonexistent tables, and incompatible value types as syntax; these are not evidence of a valid insertion.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `table_name` | One unquoted, non-reserved identifier; no alias or schema qualification. |
| `column_name` | Unqualified identifier. An explicit list must be non-empty and is kept in source order. |
| `scalar_expression` | Integer/string/NULL literal, named `@parameter`, or column reference. A column reference is only syntax here; whether it is legal in a VALUES context is a future binding question. |
| VALUES rows | One to 64 rows; each has one to 64 values. Width equality and schema matching are not grammar checks. |

Identifiers are limited to 64 ASCII characters. Integer tokens preserve sign, zeros, and digits rather than converting them to int64. Strings use doubled quotes, not backslash escaping. See [shared syntax](SQL.md#expressions-and-lexical-rules) and [resource limits](SQL.md#ast-spans-and-limits).

## Outputs

A `SqlInsertStatement` with Table, ordered Columns, ordered Rows, and Span. Each `SqlValuesRow` has an immutable Values array and a span including its parentheses. The AST contains no generated row IDs, affected-row count, defaults, converted scalar values, or committed data.

## Examples

Supply target names:

```sql
INSERT INTO people (id, name)
VALUES (1, 'Dru');
```

Describe multiple rows with a parameter and null:

```sql
INSERT INTO people (id, name)
VALUES (1, 'Dru'), (2, @name), (3, NULL);
```

Omit the target list:

```sql
INSERT INTO people
VALUES (+0004, 'Ada''s notebook');
```

The last example preserves `+0004` as integer token text. It is not a statement that target-schema conversion has succeeded.

## Diagnostics

Missing INTO/VALUES, empty rows, a missing value after a comma, unmatched parentheses, or extra statements are syntax failures. A recognized comma requires the following value/row; `VALUES (1,` reports missing content at EOF.

Duplicate columns, unequal row widths, missing parameters, nullability violations, and integer overflow are deferred to binding. A future executable multi-row INSERT must separately define failure/atomicity behavior; parsing supplies no all-or-nothing promise.

## Compatibility

No INSERT SELECT, DEFAULT VALUES, DEFAULT expressions, conflict clauses, RETURNING, identity overrides, table aliases, or batch scripts. Curio's scalar subset excludes arithmetic/functions and typed temporal literals. SQL syntax acceptance must not be confused with PostgreSQL INSERT execution or transaction behavior.

## See also

[SELECT](SQL-SELECT.md) · [UPDATE](SQL-UPDATE.md) · [CREATE TABLE](SQL-CREATE-TABLE.md) · [Shared lexical rules](SQL.md#expressions-and-lexical-rules)
