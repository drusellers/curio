# Persistent indexes

Curio supports **single-column, non-unique B+ trees** with equality and inclusive range lookup. Duplicate keys are retained; null values are omitted. This is a correctness-first bulk-built implementation, not incremental split/merge maintenance or transactional indexing.

## CLI

```sh
mise cli ./data/index-demo table create events id:int64 instant:datetimez
mise cli ./data/index-demo table insert events int64:1 datetimez:2026-01-01T09:00:00+01:00
mise cli ./data/index-demo index create by_instant events instant
mise cli ./data/index-demo index list
mise cli ./data/index-demo index inspect by_instant
mise cli ./data/index-demo index find by_instant datetimez:2026-01-01T08:00:00Z
mise cli ./data/index-demo index range by_instant '*' datetimez:2026-01-02T00:00:00Z
mise cli ./data/index-demo index rebuild events
```

Quote `'*'` to request an unbounded endpoint without shell expansion. Explicit null range endpoints are invalid; `index find <name> null` returns no rows. Wrong key types and reversed bounds are rejected. Index names are globally unique case-insensitive identifiers; table/column lookup is also case-insensitive.

`find` and `range` return rows, node visit counts, and cache statistics. They navigate the tree and follow only the relevant leaf chain rather than scanning/decoding the whole table. Returned rows are fetched and schema-validated by ID. The [relational executor](QUERIES.md) can compose explicit index scans with filters/projections/limits; it does not choose indexes automatically. The separate [SQL parser](SQL.md) is syntax-only; SQL binding/execution is not wired yet. `EnumerateRange()` pulls rows lazily and releases its read scope when completed/disposed; `Range()` remains a materialized compatibility API.

## C# namespace and source layout

Index APIs live in `ACM.Curio.Indexes`, under `src/ACM.Curio/Indexes/`: `CurioIndex`, `CurioIndexCatalog`, `CurioIndexDefinition`, and `CurioIndexInfo`. The internal `CurioBPlusTree` and its node/build helper records also live there, with dedicated files for each type. They no longer share files with scalar comparison code.

```csharp
using ACM.Curio;
using ACM.Curio.Types;
using ACM.Curio.Indexes;

using var connection = CurioConnection.Open("Data Source=./data/index-demo");
CurioIndex index = connection.Indexes.Open("by_instant");
var rows = index.Find(CurioTemporal.Parse("datetimez", "2026-01-01T08:00:00Z"));
CurioIndexInfo info = index.Info();
```

Existing callers must update namespace imports and rebuild. `CurioValueComparer` belongs to `ACM.Curio.Types` because predicates and sorting share its semantics; it is not index metadata. Namespace/file moves do not change index encodings, filenames, keys, maintenance, or repair behavior.

## Ordering and key limits

| Type | Ordering |
| --- | --- |
| int64 | signed numeric |
| text | .NET ordinal UTF-16 code-unit order; no culture or normalization |
| datetime | wall-clock ticks |
| datetimez | UTC instant ticks; different retained offsets can have equal keys |
| duration | signed elapsed ticks |

Equal keys are ordered by heap page then slot, preserving duplicates deterministically. Text ordering is not UTF-8 byte ordering or locale collation.

One key's single-value typed record must fit **512 bytes**, including its 7-byte record header. For text this leaves **502 UTF-8 bytes**. This explicit bound guarantees multiple separators fit in a branch. Creating an index over longer existing keys fails before publishing it. Once indexed, over-limit non-null inserts/updates are rejected before heap mutation. There is no silent truncation, prefix index, overflow key storage, or implicit widening. Raw/unindexed text retains its larger record budget.

## Files and metadata

Indexes are lazy, optional database files:

```text
indexes.dat                      # index-definition catalog
index-00000001.dat               # B+ tree for index ID 1
index-build-<guid>.tmp           # only while building a replacement
table-00000001.index-dirty        # only while table 1's indexes need rebuilding
```

All `.dat` files use 4096-byte pages, page version 2, and typed record version 1 payloads. IDs appear as eight lowercase hexadecimal digits in filenames; names never become filesystem paths.

`indexes.dat` page 0 slot 0 is `[text:curio.indexes, int64:1]`. Following slots contain `[int64:index_id, text:name, int64:table_id, int64:column_ordinal]`. IDs are positive uint32 values represented as int64; column ordinals are zero-based. Readers validate shapes, uniqueness, and referenced tables/columns. Definitions are append-only; index drop/rename/schema alteration are not implemented.

## Tree pages

Page 0 of each index file has exactly one descriptor record:

```text
[text:curio.btree, int64:1, index_id, table_id, column_ordinal,
 root_page, height, indexed_entry_count]
```

All unnamed numbers above are int64 values. The descriptor validates ownership/version and root bounds. Nodes begin at page 1. Every node uses slot 0 for `[int64:kind, int64:next_leaf, int64:level]`:

- Leaf: kind `0`, level `0`, next leaf page or `-1`. Remaining slots are `[key, int64:heap_page, int64:heap_slot]`.
- Branch: kind `1`, next leaf `-1`, positive level. Remaining slots are `[minimum_key_of_child, int64:child_page]`.

Bulk construction packs sorted leaf entries, links leaves, and adds branch levels until one root remains. All leaves have the same depth. Branches have at least two children; tail groups can be underfilled rather than enforcing production minimum fill factors. Children are built before parents, so valid child page numbers are less than their parent's page. Leaf links move forward. These invariants bound traversal and reject cycles.

Lookup descends using child minima, including a preceding child when necessary to avoid losing duplicates split across boundaries. Range scans follow linked leaves until the upper bound. Readers validate visited headers, entry shapes, key types/order, pointers, and row references; a full unbounded scan also checks the descriptor's entry count. This is not a checksum-based or database-wide integrity guarantee for unvisited pages or arbitrary out-of-band edits.

## Maintenance and failure behavior

After every successful insert/update/delete on an indexed table, **all its indexes are rebuilt** from live heap rows. This is intentionally expensive: work and temporary memory grow with the table, and each mutation may rewrite complete index files. Builds materialize/sort rows in memory; they are not external-sort builds.

1. Preflight schemas and key sizes.
2. Mark the table's indexes dirty before writing heap changes.
3. Write/flush the heap mutation.
4. Build complete temporary trees, close them, invalidate clean old cached index pages, and rename replacements into place.
5. Remove the dirty marker only after all registered indexes rebuild successfully.

If a post-mutation rebuild fails, **the heap change may already be persisted** even though the command returns an error. The marker remains; indexed queries and further table mutations fail closed rather than use stale results. Heap reads/scans remain available. Release interfering leases or fix the I/O problem, then run `index rebuild <table>` to rebuild all registered indexes and clear the marker. Missing/corrupt registered tree files can be rebuilt this way.

Markers and renames are interruption safeguards, **not WAL, rollback, force ordering, or a power-loss transaction guarantee**. A crash or I/O failure during index creation/metadata publication can leave an unregistered orphan or damaged catalog requiring manual inspection. Rebuild does not guess missing definitions or automatically delete orphan files. External heap writes bypassing the connection/cache/marker protocol are unsupported.

Deferred: incremental insertion splits/deletion merges, uniqueness, composite/expression/prefix indexes, overflow keys, min-fill optimization, concurrent writers, automatic planning, and transactional heap/index commits.
