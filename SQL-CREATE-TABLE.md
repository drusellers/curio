# CREATE TABLE

Create a named heap table with an ordered list of typed columns and nullability declarations.

> **Status: explicit non-transactional execution.** `<directory> sql create "..."` creates the table. Parse/playground tools never execute DDL; `sql execute` remains SELECT-only. Creation spans catalog/heap files with no rollback or crash-atomic guarantee.

[Try CREATE TABLE syntax in the playground](/sql/playground?example=create-table) · [SQL reference](SQL.md)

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

CREATE TABLE binds an immutable schema and creates it through the existing engine catalog/table API. Names compare ordinally ignoring case, while persisted spelling and column order are retained. Columns must be unique ignoring case. No schema-qualified/quoted names or table aliases are supported.

**Omitted nullability means nullable in SQL**, just like explicit NULL. NOT NULL means required. The parser still records the three distinct AST states (Unspecified, Null, NotNull) without choosing a default. This SQL default is intentionally different from `new CurioColumn(...)` and low-level `table create`, which remain NOT NULL unless explicitly made nullable. No persisted format or existing schema changes.

The complete requested declaration—including names, supported types/nullability, column count, and encoded catalog-record size—is validated even with IF NOT EXISTS and an existing target. If the name already exists:

- Without IF NOT EXISTS, binding fails at the table identifier (or execution preflight fails if it appeared after binding).
- With IF NOT EXISTS, a valid declaration is a no-op: it neither compares nor changes the existing schema, values, indexes, spelling, or ID. The result contains the **actual existing definition**, which may differ from the requested plan schema. An existing heap must open without recreation; this checks presence/file framing, not row contents, index health, schema compatibility, or whole-database integrity.

Existence and candidate IDs are rechecked at Execute; binding does not reserve a name or ID. Multiple differently named commands bound against an empty catalog receive successive IDs when executed, not a shared reserved ID. Binding reads/validates catalog metadata but never heap rows, creates no catalog/heap, and excludes active managed read cursors even for Explain/no-op requests.

## Parameters

| Part | Accepted syntax and execution meaning |
| --- | --- |
| `IF NOT EXISTS` | Validate the complete requested declaration, then return an existing definition unchanged if the name exists at execution. No compatibility assertion or repair. |
| `table_name` | One unquoted identifier; no schema qualification, path, or implicit replacement. |
| `column_name` | Unqualified identifier; duplicates ignoring case are rejected before creation. |
| `data_type` | One of the spellings below, without length/precision arguments. |
| `NULL` / `NOT NULL` | Nullable/required. Omitting either is nullable in the SQL binder. |

There are no value parameters or `--param` options for this DDL surface. Names/types cannot be supplied as scalar parameters. Primary/foreign/unique/check/default constraints are unsupported.

### Type spellings

| SQL spelling | AST type | Storage meaning |
| --- | --- | --- |
| BIGINT, INT64, INTEGER | Int64 | Signed 64-bit integer; INTEGER is not a 32-bit type in Curio. |
| TEXT | Text | UTF-8 text with existing record/page limits, not varchar. |
| DATETIME | DateTime | Unspecified-kind wall-clock time, 100ns ticks. |
| DATETIMEZ | DateTimeZ | UTC instant retaining its numeric offset; not a named time zone. |
| DURATION | Duration | Signed elapsed TimeSpan ticks, not calendar months. |

Mapping is explicit rather than relying on enum numeric identity. It changes no value tags/coercion rules. See [supported types](TYPES.md). Char/varchar are rejected, not treated as TEXT aliases.

### Limits and storage preflight

At most 64 ordered columns, at least one; names are 1..64 ASCII letters/digits/underscores starting with a letter/underscore. Existing [parser resource limits](SQL.md#ast-spans-and-limits) also apply. The complete encoded catalog definition must fit the existing 4,072-byte record limit, so valid names and 64 columns do not alone guarantee a storable schema. Exact bounds succeed; one byte too many fails before catalog bootstrap or heap creation, including conditional no-ops. Candidate IDs are max persisted ID plus one, bounded by uint.MaxValue; exhaustion never wraps. A valid existing no-op does not allocate an ID.

`catalog.ValidateCreateTable(schema, ifNotExists: false)` is the shared non-creating engine preflight. It checks connection/mutation ownership, requested schema encoding, catalog integrity/existence policy, candidate ID and known candidate-path collisions. Conditional existing targets return their actual definition after opening the existing heap. No ID is reserved. Public engine CreateTable revalidates through it before its existing write sequence. The helper does not provide a SQL default: its supplied schema already contains explicit nullability flags.

## Execution and failure boundaries

```sh
mise cli ./data/tables-demo sql create "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)" --explain
mise cli ./data/tables-demo sql create "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)"
mise cli ./data/tables-demo sql create "CREATE TABLE IF NOT EXISTS people (id BIGINT NOT NULL, name TEXT)"
```

Explain never creates the table/catalog/heap or scans data. The explicitly named connection can still create a missing directory/empty primary.dat before binding/Explain; this is not a read-only-open mode. Once bound, Explain is detached and remains available after disposal. Its bind-time `ExistingTableId` is historical metadata, not a reserved candidate or a prediction of Execute.

Commands are **single-use**: any Execute consumes them, including no-op, preflight/closed-connection failure, or I/O failure. Rebinding requires deliberate reconciliation of prior effects. Serialized single-connection/no-concurrent-operations behavior remains unchanged, and no connection ownership transfers to the command/result.

Execution preflights current state, then either returns the existing definition unchanged or calls engine CreateTable. The existing non-transactional write order is retained:

1. Lazily create/bootstrap and flush catalog.dat if absent.
2. Create the numeric-ID heap exclusively without truncating a collision.
3. Append the encoded definition to a suitable catalog page (or append a new page), then write/flush it.

There is no multi-file atomicity, reservation journal, rollback, automatic orphan removal, automatic retry, or recovery implementation. A failure (including cache admission or I/O failure during bootstrap) can leave an empty/root-only catalog, an extra/empty catalog page, an orphan heap, or a catalog definition already persisted or dirty for later flush. The original operation may not have acknowledged success despite these effects. Preflight catches known collisions but cannot certify future filesystem/rebuild/durability success. Previously dirty frames can also flush during ordinary file-scope cleanup; “non-creating preflight” is not a guarantee that unrelated prior dirty state never writes back. Inspect actual files/catalog/cache effects before retrying; do not treat IF NOT EXISTS as recovery or schema migration.

## Outputs

Parsing returns `SqlCreateTableStatement` with Table, IfNotExists, immutable Columns, and Span; each column contains Name, canonical Type, Nullability, and Span. Parsing alone returns no persisted ID or effects.

C# `SqlCreateTableBinder.Bind(connection, statement)` returns a single-use command. `Explain()` returns `SqlCreateTablePlan` with `Kind = "CreateTable"`, the requested immutable `Schema`, `IfNotExists`, nullable bind-time `ExistingTableId`, `Transactional = false`, and failure policy. No table handle, candidate-ID reservation, row count, or current integrity certificate is embedded.

`Execute()` returns `SqlCreateTableResult` with `Created` and the actual `Table` definition (ID/schema). Created=false means an acknowledged IF NOT EXISTS no-op, not an existing-schema match. Neither outcome adds data rows. Open a table through the caller-owned connection when a handle is needed.

```csharp
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;

var parsed = SqlParser.Parse("CREATE TABLE people (id BIGINT NOT NULL, name TEXT)");
if (!parsed.Success) throw new InvalidOperationException(parsed.Error!.ToString());
var command = SqlCreateTableBinder.Bind(connection, parsed.Value);
var plan = command.Explain(); // No creation, heap rows, or reserved ID.
var result = command.Execute();
var table = connection.OpenTable(result.Table.Schema.Name);
```

CLI success emits `{ command: "CREATE TABLE", created, table, plan, cache }`; --explain emits `{ plan }` only. The plan describes the requested declaration, while table describes the actual result. SQL data-modification routes and SELECT-only sql execute reject CREATE TABLE; sql create rejects every other statement.

## Examples

Create required ID and nullable name columns:

```sql
CREATE TABLE people (
    id BIGINT NOT NULL,
    name TEXT NULL
);
```

Conditionally create a table with all columns nullable by SQL default:

```sql
CREATE TABLE IF NOT EXISTS events (
    id INTEGER,
    local DATETIME,
    instant DATETIMEZ,
    elapsed DURATION
);
```

These examples remain parseable without a database; the browser Parse button never executes them.

## Diagnostics

Missing TABLE/name/type, empty columns, trailing comma, incomplete NOT NULL/IF NOT EXISTS, or unsupported syntax fail parsing. Misspelled/unlisted types are not silently mapped to TEXT. Duplicate columns use the duplicate identifier span; an existing nonconditional table uses the table identifier; invalid manually constructed type/nullability nodes use the column span. Encoding/ownership/catalog/ID/path preflight failures use the statement span. All use the established half-open UTF-16 positions. Binding performs no creation.

`SqlCreateTableException` preserves the cause and provides `Phase` (`preflight` or `create`), requested `Table`, nullable `CandidateTableId`, `DatabaseMayHaveChanged`, and source `Span`. Preflight failures report false uncertainty and no candidate reservation; no CreateTable call was entered. Once creation is attempted, uncertainty is conservatively true—even if a particular failure preceded its first write. Candidate identity is diagnostic, not proof of a published definition. No tail operations, rollback, or implicit retry follow. Fatal/process-crash failures cannot promise a report, and Flush is not a power-loss certificate.

CLI syntax/option/non-CREATE errors return 2 before opening storage; binding/operation failures return 1. Execution errors emit structured stderr `{ error }` with `kind: "createTableFailure"`, phase/table/candidate/uncertainty/cause/span and `rollbackPerformed: false` before connection cleanup, with no success stdout. A secondary cleanup failure can append a human-readable error. Browser Explain accepts SELECT only and rejects CREATE TABLE before building a demo catalog. No HTTP table-creation/execution endpoint was added.

## Compatibility

No quoted/schema-qualified names, CHAR/VARCHAR, BOOLEAN or other unlisted types, size/precision modifiers, defaults, identity/generated columns, constraints, inheritance, partitioning, CREATE TABLE AS, temporary tables, or storage options. DROP TABLE uses a separate identity-bound schema/file removal route; transactions remain deferred. PostgreSQL's type system/table DDL are much broader; Curio's INTEGER mapping and temporal spellings are dialect-specific.

The [ownership audit](AUDIT.md) can inspect metadata/file leftovers without bootstrap or repair. It cannot reconstruct whether a currently coherent definition was previously acknowledged or merely flushed after an error.

## See also

[DROP TABLE](SQL-DROP-TABLE.md) · [INSERT](SQL-INSERT.md) · [Supported types](TYPES.md) · [Current table/catalog API](TABLES.md)
