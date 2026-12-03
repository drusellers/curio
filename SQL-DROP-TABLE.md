# DROP TABLE

Describe removal of a table object, optionally guarded by IF EXISTS.

> **Status: syntax only.** No table, row, index, catalog entry, or file is removed. Parsing DROP never invokes a destructive storage API.

[Try DROP TABLE in the playground](/sql/playground?example=drop-table) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
DROP TABLE [ IF EXISTS ] table_name
[ ; ]
```

## Description

DROP TABLE concerns the table object, unlike DELETE, which concerns selected rows. Curio records this intended operation in an AST but does not resolve the object or perform any deletion.

A future implementation must define catalog/heap/index cleanup, buffer invalidation, ownership, and failure handling before exposing executable DROP. None of that is implied by grammar support, and the current syntax route has no database connection.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `IF EXISTS` | Records IfExists=true. The parser does not test whether the named table exists, suppress an execution error, or produce a notice. |
| `table_name` | One unquoted, non-reserved identifier, at most 64 ASCII characters. No alias, schema qualification, or list of names. |

Only one table is described per statement. Multiple statements and extra semicolons are rejected. Shared [lexical rules](SQL.md#expressions-and-lexical-rules) and [limits](SQL.md#ast-spans-and-limits) apply.

## Outputs

A `SqlDropTableStatement` with Table, IfExists, and Span. No command tag, notice, deletion count, or filesystem effect is produced. The span includes the optional semicolon but excludes surrounding trivia.

## Examples

Describe an unconditional drop:

```sql
DROP TABLE people;
```

Record an existence guard:

```sql
DROP TABLE IF EXISTS events;
```

Both are safe to inspect in the playground because inspection is non-executing—not because the names are special sandbox tables.

## Diagnostics

Missing TABLE/name or an incomplete IF EXISTS fails syntax inspection. IF NOT EXISTS is a CREATE TABLE construct, not valid DROP syntax. CASCADE/RESTRICT and extra table names are rejected rather than ignored.

A missing table, dependent indexes/objects, active readers, and filesystem/cache ownership cannot be assessed without binding/execution. No rollback or durable atomic deletion behavior is currently provided through SQL.

## Compatibility

No CASCADE/RESTRICT, multiple targets, schema-qualified names, DROP DATABASE/INDEX/VIEW, or IF NOT EXISTS. PostgreSQL performs actual object removal and dependency handling; this Curio statement currently only describes the syntax.

## See also

[CREATE TABLE](SQL-CREATE-TABLE.md) · [DELETE](SQL-DELETE.md) · [Current filesystem ownership](FILESYSTEM.md) · [Roadmap](PLAN.md)
