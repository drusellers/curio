# Buffer management

The [future page-LSN/no-steal contract](WAL-PAGES.md) is now documented with an isolated candidate-envelope codec. It is **not an active writeback policy**. This cache still operates on version-2 pages; ordinary dirty eviction has no WAL authorization gate. Do not claim in-place WAL from the candidate format or the commit-time page-delta journal.

Every connection owns a shared, bounded **LRU page cache**, used by primary, catalog, table, index-catalog, and published index reads. Default capacity is **64 frames**. Configure it with `CurioConnection.Open(connectionString, bufferPages: 8)`.

A key is **canonical file path + page number**, not page number alone. Page zero in two table files cannot collide. Symlink aliases and external writers are not supported identity/coherency mechanisms.

## Frames, pins, and snapshots

A frame holds one validated page, pin count, dirty bit, modification version, and LRU timestamp. A pinned frame cannot be evicted. If all frames are pinned, admission fails explicitly rather than exceeding capacity.

`Read` returns an independent page snapshot and releases its internal pin. Changing that snapshot does not publish it until `Write`. Retained pages/record views remain safe after eviction; the cache does not recycle their arrays underneath readers. Capacity bounds **resident frames**, not caller-owned snapshots or all process memory. Admission may temporarily load a candidate before evicting an existing frame so failed reads cannot destroy cached data.

For explicit primary-page access:

```csharp
using (var lease = connection.PinPage(0))
{
    lease.Page.WriteSlot("cached"u8.ToArray());
    lease.MarkDirty();
}
connection.Flush();
```

Leases own snapshots. `MarkDirty` publishes a copy into the frame; unmarked edits are discarded from cache state. A second older lease cannot overwrite a newer published version: it must acquire a fresh lease. After lease disposal, its `Page` getter rejects access, but a page/view already retained by the caller stays independent. Release all leases before closing the connection. Streamed table/index/query cursors also establish read scopes: release explicit page leases before starting them, and dispose cursors before managed mutation or connection close. The read guard is separate from pin counts; page pins are released before a cursor yields. Sort/join buffers use separate row/accounted-byte budgets, not cache frames, and keep read scopes through buffered output after child EOF. See [Relational queries](QUERIES.md).

The low-level public `CurioBufferPool.Pin/PinAsync` also accepts an `ICurioPageSource`, useful for instrumentation and fault tests. Source identities must consistently refer to the same storage. Connection operations remain serialized; this is not a thread-safe concurrent buffer pool or transaction isolation.

## Eviction and persistence

- Least-recently-used **unpinned** frames are eviction candidates.
- Clean eviction does not write.
- Dirty eviction writes a snapshot and flushes its source before removing the frame.
- A failed read does not evict the victim. Failed writeback/flush keeps the dirty frame available for retry.
- `connection.Write` publishes dirty primary pages. `Flush`/`FlushAsync`, successful dirty eviction, and successful connection close persist them.
- Catalog and table commands still flush mutations before returning. Owned file I/O uses short-lived handles; the primary ownership handle remains open for the connection lifetime.
- Async cache misses and writeback use async page I/O; cache hits are in-memory work. Cancellation does not discard dirty data.
- Connection close rejects pinned leases and leaves the connection available for retry. Writeback failure likewise leaves the pool alive; release leases or resolve the I/O problem and retry close/flush.

There is no WAL or crash-atomic commit. Writing/flushing individual pages is not power-loss durability or a multi-file transaction. Index bulk builds write new temporary files directly, then invalidate clean old index frames before publishing replacements; subsequent index reads use the shared cache.

## Diagnostics

```sh
mise cli ./data/cache-demo page append
mise cli ./data/cache-demo cache demo 0 5
mise cli ./data/cache-demo cache stats
```

The demo performs five reads in **one connection**: one miss/read and four hits. Each CLI invocation starts a new cache, so standalone `cache stats` begins cold. Index find/range output also reports cache counters and B+ tree node visits.

Counters include hits/misses, successful physical page reads, completed write-and-flush writebacks, evictions, and current resident/dirty/pinned frame counts. They are not a count of filesystem metadata accesses or all buffer allocations.

`BufferPool.Clear()` discards only clean, unpinned frames; `InvalidateFile(path)` applies that rule to one canonical file identity. Neither may silently drop dirty data. External raw file modifications while a connection is open bypass the cache and are unsupported. Fault-injection tests explicitly discard clean cached snapshots before rereading corrupted bytes; normal applications should close the connection before external file manipulation.
