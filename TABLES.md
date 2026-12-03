# Tables and the system catalog

Tables give ordered typed records a persistent schema and a separate heap file. The system catalog records table IDs, names, ordered columns, declared types, and nullability; it is not yet a SQL-queryable system table.

## CLI quick start

```sh
mise cli ./data/tables-demo table create people id:int64 'name:text?'
mise cli ./data/tables-demo table list
mise cli ./data/tables-demo catalog
mise cli ./data/tables-demo table describe people
mise cli ./data/tables-demo table insert people int64:1 'text:Dru'
mise cli ./data/tables-demo table insert people int64:2 null
mise cli ./data/tables-demo table scan people
mise cli ./data/tables-demo table read people 0 0
mise cli ./data/tables-demo table update people 0 0 int64:1 'text:Dru Sellers'
mise cli ./data/tables-demo table inspect people 0
mise cli ./data/tables-demo table delete people 0 1
```

Use a fresh directory for the zero-based page/slot examples. A column uses `name:<type>` with one of the declared types below; append `?` to allow nulls. Quote `?` in shells that treat it as a glob. Without `?`, a column is non-nullable. Row values use the typed syntax in [Supported types](TYPES.md), including temporal prefixes. Integer JSON output remains tagged and string-valued to preserve precision.

`table list` returns a JSON array of definitions. `catalog` returns the catalog version and those definitions. `table describe` returns a table ID and its ordered columns. Row commands return table/page/slot IDs and values; scans omit deleted slots. `table inspect` shows a table heap page, whereas the existing `page`, `slot`, and `record` commands still address **primary.dat only**. `info` reports that primary file's page count and byte length, not aggregate table storage.

## Schema contract

- Names contain 1..64 ASCII letters/digits/underscores and begin with a letter or underscore.
- Table and column name identity is case-insensitive (`OrdinalIgnoreCase`); original spelling is preserved for display.
- A schema has 1..64 ordered columns with unique names. Its complete catalog definition must also fit the 4072-byte record limit; long names can make a 64-column definition too large.
- Declared types are `int64`, `text`, `datetime`, `datetimez`, and `duration`. Explicit null is accepted only in nullable columns; there is no declared `null` column type.
- Field count and non-null types must match exactly. There are no implicit conversions, defaults, length constraints, uniqueness checks, or primary keys.
- Schema definitions, columns, and records are immutable snapshots. Both incoming rows and decoded persisted rows are validated.

Temporal types use the contracts in [Supported types](TYPES.md). Candidate `char(n)`/`varchar(n)` declarations remain deferred; their length/padding semantics are undecided.

## Files and catalog bootstrap

```text
my-database/
├── primary.dat          # existing raw page interface and connection ownership lock
├── catalog.dat          # created lazily by the first table creation
├── table-00000001.dat   # table ID 1, initially empty
└── table-00000002.dat   # table ID 2, if a second table is created
```

All files use the existing 4096-byte page format, version 2. Catalog/row payloads reuse typed record version 1. A table filename uses its uint32 ID as eight lowercase hexadecimal digits; user names never become paths.

Opening a connection still opens only `primary.dat`. Listing an absent catalog returns no tables without creating it, unless table files exist—in that case it reports a missing catalog rather than silently rebuilding it. Existing empty or malformed catalog files are errors, not new catalogs.

On first table creation, page 0 slot 0 of `catalog.dat` is initialized with the typed record `[text:curio.catalog, int64:1]`. This is the catalog's bootstrap identity/version. Following live slots contain table-definition records; definitions can span multiple catalog pages, but a single definition cannot span slots. Catalog schemas are bootstrapped by this fixed documented descriptor layout, not by recursively opening a user table. Catalog tombstones are not supported yet.

A definition contains:

```text
int64:table_id, text:table_name, int64:column_count,
    text:column_name, int64:type_code, int64:nullable,
    ... repeated in column order ...
```

Type codes are `1` int64, `2` text, `3` datetime, `4` datetimez, and `5` duration; nullable is exactly `0` or `1`. Table IDs are positive uint32 values represented in an int64 field. They increase monotonically from 1. Readers reject malformed shapes, unknown type codes, invalid nullability/names, and duplicate names or IDs. There is no schema alteration, table rename/drop, or catalog-record deletion yet.

## Heap rows and record IDs

Each table has an independent page sequence starting at zero. Insert scans its pages for enough contiguous free space and appends an initialized page if necessary. Records remain whole inside one slot. A new table heap is zero bytes until its first insertion.

A `CurioRecordId` contains **TableId, Page, Slot**. Table methods reject IDs belonging to another table. CLI row commands use the selected table name plus page and slot; their output includes the table ID. Slot IDs are never reused. Scan order is physical page number followed by slot number, not a SQL ordering or a guarantee of logical insertion order after space reuse.

`Update` preserves the ID and requires the replacement to fit on the **original page** after reclaiming its old record bytes. It does not move a growing row to a different page, even if another page has room. Failure leaves the heap unchanged. `Delete` creates a tombstone and reclaims record bytes; neither operation removes directory entries or truncates empty pages.

Table APIs are synchronous. `Scan()` materializes a read-only list; `EnumerateRows()` pulls rows lazily with a disposable read scope. [Relational queries](QUERIES.md) compose that source with filters/projections/limits. Active read cursors block managed mutations and close without retaining page pins across yields. Primary, catalog, table, and index reads share the connection's [buffer cache](BUFFER.md). Physical heap I/O uses short-lived handles; table mutations publish dirty pages and flush before returning. Registered [indexes](INDEXES.md) are then rebuilt before reporting success. Handles are tied to the owning connection and reject use after its disposal. Returned row values are independent snapshots.

## C# usage

```csharp
using ACM.Curio;
using ACM.Curio.Types;

using var connection = CurioConnection.Open("Data Source=./data/tables-demo");
var schema = new CurioTableSchema("people",
    new CurioColumn("id", CurioColumnType.Int64),
    new CurioColumn("name", CurioColumnType.Text, isNullable: true));
var table = connection.Catalog.CreateTable(schema);
var id = table.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("Dru")));
var row = table.Read(id);
var rows = table.Scan();
```

Use `connection.OpenTable("people")` after reopening instead of creating the table again. `connection.Catalog.ListTables()` reads definitions from disk rather than guessing schemas from rows.

## Failure boundaries

Schema/size validation and duplicate-name checks precede catalog/heap mutation. Indexed columns also enforce a 512-byte encoded-key limit. Dirty index markers block further mutations until an explicit successful rebuild; reads/scans remain available. Missing table files are not recreated by table access; orphan filename collisions are never truncated or silently registered. Catalog/heap corruption is rejected rather than automatically repaired.

**This is not transaction support.** Creating a table touches multiple files, so an I/O failure or crash can leave an orphan heap or incomplete catalog/page write. There is no rollback, recovery, WAL, or power-loss guarantee. The catalog does not automatically reconcile orphan files. It detects missing catalog/table files on the relevant accesses, but it is not a database-wide integrity checker.

Keep the single exclusive connection policy and serialize operations. A post-heap index rebuild failure can return an error after the row is already persisted; indexed queries fail closed until repaired. See [Indexes](INDEXES.md) for the marker protocol and non-transactional boundaries. Advanced concurrency, migrations, schema changes, incremental index maintenance, and row relocation remain future work.
