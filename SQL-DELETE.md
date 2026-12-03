# DELETE

Describe removal of rows from one table, optionally restricted by a predicate.

> **Status: syntax only.** No rows are deleted. Omitting WHERE is represented as an unfiltered statement; it does not execute, request confirmation, or acquire a database connection.

[Try DELETE in the playground](/sql/playground?example=delete) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
DELETE FROM table_name
[ WHERE predicate ]
[ ; ]
```

## Description

DELETE describes a target table and the intended row-selection predicate. It differs from DROP TABLE: DELETE concerns rows; DROP concerns the table object itself. Neither operation is currently executed through SQL.

A future bound DELETE would use predicate evaluation to select rows. The parser does not resolve names, bind parameters, validate predicate types, scan data, or perform deletion. A WHERE omission remains visible as a null Where field rather than an inserted safety condition.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `table_name` | One unquoted identifier; no alias or schema qualification. |
| `predicate` | Comparisons, IS [NOT] NULL, NOT/AND/OR, groups, or TRUE/FALSE. |
| `@parameter` | Named parameter in a predicate; no values or types are supplied to the parser/playground. |

Identifiers, literals, comments, and resource budgets follow [shared syntax](SQL.md#expressions-and-lexical-rules). Comparisons involving null are not evaluated during parsing; see the executor's [null semantics](QUERIES.md#expressions-and-nulls) for the established underlying contract.

## Outputs

A `SqlDeleteStatement` with Table, optional Where, and Span. No rows, deletion count, tombstones, constraint checks, or command tag are returned. `success: true` in the playground means syntax acceptance only.

## Examples

Describe a key-based deletion:

```sql
DELETE FROM people WHERE id = @id;
```

Describe a null-filtered deletion:

```sql
DELETE FROM people
WHERE name IS NULL OR id < 0;
```

An unfiltered form is valid syntax and remains non-executing:

```sql
DELETE FROM people;
```

## Diagnostics

Missing FROM/table/predicate content, unsupported clauses, or extra statements fail parsing. An incomplete `WHERE id =` reports missing content at EOF. Missing tables, unknown columns, parameter problems, and predicate type errors are deferred to binding.

No transaction or rollback guarantee follows from syntax inspection. When SQL execution is added, its row-selection and failure contracts must be stated explicitly rather than inferred from this grammar.

## Compatibility

No table aliases, USING, joins in DELETE, subqueries, RETURNING, ORDER BY, LIMIT, or TRUNCATE. These are not silently ignored. PostgreSQL DELETE has broader syntax and actual command effects; Curio's current route only constructs an AST.

## See also

[UPDATE](SQL-UPDATE.md) · [DROP TABLE](SQL-DROP-TABLE.md) · [SELECT](SQL-SELECT.md) · [Table deletion contracts](TABLES.md)
