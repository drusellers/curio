# Persistent indexes

Curio supports **single-column, non-unique B+ trees** with equality and inclusive range lookup. Duplicate keys are retained; null values are omitted. Creation/explicit repair use a correctness-first bulk build; ordinary row changes now use incremental leaf/path maintenance with split/redistribution/merge/root-collapse behavior. [Explicit transactions](TRANSACTIONS.md) can wrap these changes; ordinary writes remain non-transactional.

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

`indexes.dat` page 0 slot 0 is `[text:curio.indexes, int64:1]`. Following slots contain `[int64:index_id, text:name, int64:table_id, int64:column_ordinal]`. IDs are positive uint32 values represented as int64; column ordinals are zero-based. Readers validate shapes, uniqueness, and referenced tables/columns. DROP TABLE retires its registered indexes before retiring their table. Before the first retirement, the index-catalog root is upgraded/flushed to version 2; retired definitions negate only index_id and retain all other fields/slots. Version 1 rejects negatives, version 2 validates absolute IDs, and all consumed IDs remain part of allocation high-water history; only live names must be unique. Retired references are historical and need no live table. Older binaries reject the version-2 root. Standalone index DROP/rename/schema alteration are not implemented.

[DROP TABLE](SQL-DROP-TABLE.md) performs no tree/heap content scan or rebuild. It requires registered files to be present/regular/non-symlink, retires metadata before unlinks, invalidates clean tree frames, and quarantines stale handles. Dirty markers can be dropped with the table rather than repaired. Partial failures can leave retired metadata/orphan trees; there is no automatic cleanup or recovery. Recreating a former index name receives a new ID, including after reopen.

[Ownership audit](AUDIT.md) decodes index history independently of live heap access, checks live references against trusted table metadata, and reports missing/retired/unregistered tree paths or markers without reading tree nodes. It does not rebuild, remove, or clear anything; incomplete catalogs preserve unknown ownership and high-water uncertainty.

## Tree pages

Page 0 of each index file has exactly one descriptor record:

```text
[text:curio.btree, int64:1, index_id, table_id, column_ordinal,
 root_page, height, indexed_entry_count]
```

All unnamed numbers above are int64 values. The descriptor validates ownership/version and root bounds. Nodes begin at page 1. Every node uses slot 0 for `[int64:kind, int64:next_leaf, int64:level]`:

- Leaf: kind `0`, level `0`, next leaf page or `-1`. Remaining slots are `[key, int64:heap_page, int64:heap_slot]`.
- Branch: kind `1`, next leaf `-1`, positive level. Remaining slots are `[minimum_key_of_child, int64:child_page]`.

Bulk construction packs sorted leaf entries, links leaves, and adds branch levels until one root remains. All leaves have the same depth. Branches have at least two children; tail groups can be underfilled rather than enforcing production minimum fill factors. Bulk-built descriptor version 1 places children before parents and leaf links forward. Incremental maintenance publishes descriptor version 2: appended siblings can follow an older parent, and merged leaf links need not increase numerically. Version-2 traversal checks pointer ranges, child uniqueness, bounded levels and visited-node cycles instead of relying on physical ordering. Older binaries reject version 2. Node/entry/page/record layouts are otherwise unchanged.

Lookup descends using child minima, including a preceding child when necessary to avoid losing duplicates split across boundaries. Range scans follow linked leaves until the upper bound. Readers validate visited headers, entry shapes, key types/order, pointers, and row references; a full unbounded scan also checks the descriptor's entry count. This is not a checksum-based or database-wide integrity guarantee for unvisited pages or arbitrary out-of-band edits.

## Maintenance and failure behavior

Ordinary insert/update/delete applies only changed non-null key/physical-ID entries, with no heap rescan or full tree rebuild. A leaf overflow splits by encoded-byte capacity and propagates separators/splits through its ancestry; root growth creates a new root. Deletion merges fitting siblings or redistributes entries, updates separator minima/leaf links, and collapses a unary root. Replacing a short minimum with a longer variable-size key can overflow an ancestor even during deletion; that overflow also splits/propagates. Empty trees retain one root leaf. Unchanged semantic keys cause no tree rewrite, but their registered descriptor must still open/validate. NULL transitions add/remove only actual entries.

Writes are local to changed leaves/siblings/ancestor paths/descriptor. Scalar-only branch minima do not encode row-ID separators: duplicate runs can require leaf-chain scans, and ancestry discovery currently uses a bounded-height DFS that can read many index nodes. This is incremental write maintenance, not an O(log N) read-performance claim. Empty/merged/superseded pages remain unreferenced; there is no free-list, reuse or file truncation. Variable-size keys use byte-balanced splits and half-page underflow repair, not a strict universal min-fill percentage guarantee. Creation and explicit repair still bulk-build/materialize/sort; external-sort builds remain deferred.

1. Preflight schemas and key sizes.
2. Mark the table's indexes dirty before writing heap changes.
3. Write/flush the heap mutation.
4. Invalidate clean cached tree frames, apply old-key removal/new-key insertion and flush local node/descriptor changes. Pinned/dirty tree frames reject invalidation; a failure remains fail-closed.
5. Remove the dirty marker only after every registered index delta/descriptor check returns successfully. Explicit rebuild instead writes complete temporary trees and renames replacements.

If post-mutation index maintenance fails, **the heap change may already be persisted** even though the command returns an error. The marker remains; indexed queries and further table mutations fail closed rather than use stale results. Heap reads/scans remain available. Release interfering leases or fix the I/O problem, then run `index rebuild <table>` to rebuild all registered indexes and clear the marker. Missing/corrupt registered tree files can be rebuilt this way.

Markers and renames are interruption safeguards, **not WAL, rollback, force ordering, or a power-loss transaction guarantee**. A crash or I/O failure during index creation/metadata publication can leave an unregistered orphan or damaged catalog requiring manual inspection. Rebuild does not guess missing definitions or automatically delete orphan files. External heap writes bypassing the connection/cache/marker protocol are unsupported.

Deferred: path-descent optimization for duplicate row-ID separators, free-page reuse, stricter occupancy/min-fill proofs, external-sort builds, uniqueness, composite/expression/prefix indexes, overflow keys, concurrent writers, and automatic planning. Explicit bounded whole-file transactions now cover catalog/heap/index publication, but page-level WAL/checkpoints and power-loss certification remain future work.
