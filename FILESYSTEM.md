# Filesystem layout

A Curio database is a **directory**, not a single filename supplied by the caller. A new connection creates only `primary.dat`; table creation adds the catalog and table heaps:

```text
my-database/
├── primary.dat          # raw page interface + exclusive connection ownership
├── catalog.dat          # lazy catalog bootstrap and table definitions
├── table-00000001.dat   # table ID 1 (eight hexadecimal digits)
└── table-00000002.dat   # table ID 2, if created
```

![A database directory contains primary.dat plus a lazy catalog and numeric-ID table files; each file contains consecutive 4096-byte pages.](/assets/filesystem.svg)

[Open the SVG at full size](/assets/filesystem.svg).

## Paths and ownership

```csharp
using var connection = CurioConnection.Open("Data Source=./data/my-database");
```

- `Data Source` is a directory path. Relative paths resolve against the working directory when opened.
- `CurioDirectory` resolves/creates the directory and owns database file naming decisions. Opening this abstraction alone does **not** create or lock the primary file.
- `CurioDirectory.OpenPrimaryFile()` creates or opens the file with exclusive access. The caller owns and disposes the returned `CurioFile`.
- `CurioConnection` opens that primary file on connection creation and owns its lifetime. Disposing the connection releases exclusive access.
- Existing content is not truncated. Unrelated files in the directory are left alone.
- A path naming an existing file cannot serve as the database directory.

Only one connection can open the primary file at a time. Operations on one connection must be serialized. The exclusive file handle is the current ownership mechanism; there is no separate lock file.

## Inside each page file

There is **no separate file header** before page zero:

| Page | File byte range | Size |
| --- | --- | --- |
| `0` | `[0, 4096)` | 4096 bytes |
| `1` | `[4096, 8192)` | 4096 bytes |
| `2` | `[8192, 12288)` | 4096 bytes |
| `n` | `[n × 4096, (n + 1) × 4096)` | 4096 bytes |

An empty primary or table heap file has length zero. Every page file's length must be a multiple of 4096; malformed lengths are rejected on open. Individual headers, versions, and slot layouts are checked when pages are read. Version-1 pages are rejected; the current page version is 2.

Appending adds one initialized page at the end. Updating/deleting records rewrites their page, not a separate per-record file. Flush does not yet guarantee survival after power loss, and page writes are not crash-atomic transactions.

## Catalog and table files

`catalog.dat` starts with a typed bootstrap record at page 0 slot 0 and stores table/schema definitions in subsequent slots. Table heaps start empty and grow page-by-page on insert. Page numbers are local to each file; a table row ID includes its table ID, page, and slot. See [Tables and the system catalog](TABLES.md) for the exact bootstrap, naming, ownership, and failure contracts.

## Optional index files and in-memory cache

Creating indexes adds `indexes.dat` (definitions) and `index-<8 hex digits>.dat` (B+ tree pages). Rebuilds use `index-build-<guid>.tmp` and a per-table `table-<id>.index-dirty` marker until successful completion. These are conditional files, not created by an empty connection. See [Indexes](INDEXES.md) for publication and failure rules.

The [buffer pool](BUFFER.md) is in memory per connection and creates no cache file. It distinguishes pages by file identity plus page number.

## What is not on disk yet

Explicit bounded transactions can create transaction.claim/transaction.intent ownership records before transaction-work GUID directories plus transaction.prepare/transaction.redo page-delta journals; normal connection open recovers valid redo decisions. A successful publication persists wal.checkpoint (137-byte global LSN/digest authority); wal.checkpoint-next is its reserved staging file, removable/rewriteable only under eligible v2 redo. Checkpoint metadata remains after transient cleanup and must not be deleted to downgrade/reset history. Read-only diagnostics validate this bounded checkpoint metadata but never recover. No separate lock file is created. See [page redo/checkpoint formats](WAL.md). There is no automatic migration from old standalone files or earlier page versions. Those names should not be inferred from the roadmap as existing features.

## Repository files are not database files

`README.md`, `TYPES.md`, the other documentation sources, and the SVG diagrams belong to the repository/build. They are embedded into the CLI, **not copied into your database directory**. `mise cli docs --serve` opens no database and serves only those bundled assets.

Continue with [Page anatomy](PAGES.md), [How data is stored](STORAGE.md), or the [format reference](FORMAT.md).
