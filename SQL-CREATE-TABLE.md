# CREATE TABLE

Describe a named table with an ordered list of typed columns and nullability declarations.

> **Status: syntax only.** No table, catalog entry, directory, or page file is created. IF NOT EXISTS is recorded, not checked against a catalog.

[Try CREATE TABLE in the playground](/sql/playground?example=create-table) · [SQL reference](SQL.md)

[Synopsis](#synopsis) · [Description](#description) · [Parameters](#parameters) · [Outputs](#outputs) · [Examples](#examples) · [Diagnostics](#diagnostics) · [Compatibility](#compatibility) · [See also](#see-also)

## Synopsis

```text
CREATE TABLE [ IF NOT EXISTS ] table_name (
    column_name data_type [ NULL | NOT NULL ] [, ...]
)
[ ; ]

data_type = BIGINT | INT64 | INTEGER | TEXT | DATETIME | DATETIMEZ | DURATION
```

## Description

CREATE TABLE specifies a table's shape: its name and ordered column declarations. The parser records this declaration without validating it against existing tables or instantiating the storage schema. A non-empty column list is required.

Nullability is deliberately three-state in the AST: Unspecified, NULL, or NOT NULL. Omitting a declaration does not ask the parser to choose a catalog default. The current table API and a future SQL binder may have different entry-point defaults; SQL binding must settle that policy explicitly.

## Parameters

| Part | Accepted syntax and meaning |
| --- | --- |
| `IF NOT EXISTS` | Sets IfNotExists=true. It does not prove absence, existence, or schema compatibility. |
| `table_name` | One unquoted identifier; no schema qualification. |
| `column_name` | Unqualified identifier. Duplicate names are syntactically accepted and require binding validation. |
| `data_type` | One of the spellings below, without length/precision arguments. |
| `NULL` / `NOT NULL` | Explicit nullability. Primary/foreign/unique/check/default constraints are unsupported. |

### Type spellings

| SQL spelling | AST type | Established storage meaning |
| --- | --- | --- |
| BIGINT, INT64, INTEGER | Int64 | Signed 64-bit integer; INTEGER is not a 32-bit type in Curio. |
| TEXT | Text | UTF-8 text with existing record/page limits, not a varchar declaration. |
| DATETIME | DateTime | Unspecified-kind wall-clock time, 100ns ticks. |
| DATETIMEZ | DateTimeZ | UTC instant retaining its numeric offset; not a named time zone. |
| DURATION | Duration | Signed elapsed TimeSpan ticks, not calendar months. |

The type mapping canonicalizes these syntax spellings only. It does not encode values, change record tags, or add coercions. See [supported types](TYPES.md) for exact current ranges/representation. Char/varchar remain deferred and are rejected rather than treated as TEXT aliases.

At most 64 columns are accepted; identifiers are at most 64 ASCII characters. Independent [resource limits](SQL.md#ast-spans-and-limits) also apply.

## Outputs

A `SqlCreateTableStatement` with Table, IfNotExists, immutable Columns, and Span. Each `SqlColumnDefinition` contains Name, canonical Type, Nullability, and Span. No persisted schema ID, heap file, command tag, or created-table handle is returned.

## Examples

Declare ordinary typed columns:

```sql
CREATE TABLE people (
    id BIGINT NOT NULL,
    name TEXT NULL
);
```

Describe a conditional temporal table:

```sql
CREATE TABLE IF NOT EXISTS events (
    id INTEGER,
    local DATETIME,
    instant DATETIMEZ,
    elapsed DURATION
);
```

These examples are parseable without any existing database. The second example preserves unspecified nullability rather than assuming it.

## Diagnostics

Missing TABLE/name/type, an empty column list, a trailing comma, incomplete NOT NULL/IF NOT EXISTS, or unsupported type/constraint syntax produces a syntax failure. Misspelled or unsupported types are not silently mapped to TEXT.

Object-existence checks, duplicate names, catalog defaults, and ownership/write failure handling belong to binding/execution. Syntax acceptance does not promise a crash-atomic multi-file table creation.

## Compatibility

No quoted/schema-qualified names, CHAR/VARCHAR, BOOLEAN or other unlisted types, size/precision modifiers, defaults, identity/generated columns, constraints, inheritance, partitioning, CREATE TABLE AS, temporary tables, or storage options. PostgreSQL's type system and table DDL are much broader. In particular, Curio's INTEGER mapping and temporal spellings are dialect-specific, not PostgreSQL-compatible aliases.

## See also

[DROP TABLE](SQL-DROP-TABLE.md) · [INSERT](SQL-INSERT.md) · [Supported types](TYPES.md) · [Current table/catalog API](TABLES.md)
