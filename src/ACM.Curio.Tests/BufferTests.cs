using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class BufferTests
{
    sealed class Source(string identity) : ICurioPageSource
    {
        public string Identity => identity;
        internal readonly Dictionary<uint, CurioPage> Pages = new();
        internal int Reads, Writes, Flushes;
        internal bool FailRead, FailWrite, FailFlush;
        public Task<CurioPage> ReadAsync(uint number, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (FailRead) throw new IOException("read failure");
            Reads++;
            if (!Pages.TryGetValue(number, out var page)) page = new CurioPage(number, CurioPage.CreatePageMemory(number));
            return Task.FromResult(new CurioPage(number, page.Mem.ToArray()));
        }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default)
        {
            if (FailWrite) throw new IOException("write failure");
            Writes++; Pages[page.PageNumber] = new CurioPage(page.PageNumber, page.Mem.ToArray());
            return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default)
        { if (FailFlush) throw new IOException("flush failure"); Flushes++; return Task.CompletedTask; }
    }

    [Test]
    public void HitsFileIdentityAndCleanLruEviction()
    {
        using var pool = new CurioBufferPool(2);
        var a = new Source("a"); var b = new Source("b");
        using (pool.Pin(a, 0)) { }
        using (pool.Pin(b, 0)) { }
        using (pool.Pin(a, 0)) { }
        using (pool.Pin(a, 1)) { }
        Assert.That(a.Reads, Is.EqualTo(2)); Assert.That(b.Reads, Is.EqualTo(1));
        Assert.That(pool.Stats.Hits, Is.EqualTo(1)); Assert.That(pool.Stats.Evictions, Is.EqualTo(1));
        Assert.That(pool.Stats.Frames, Is.EqualTo(2)); Assert.That(pool.Stats.Writes, Is.Zero);
    }

    [Test]
    public void PinnedPagesCannotBeEvictedAndCloseCanBeRetried()
    {
        var pool = new CurioBufferPool(1); var source = new Source("a");
        var lease = pool.Pin(source, 0);
        Assert.Throws<CurioException>(() => pool.Pin(source, 1));
        Assert.Throws<CurioException>(() => pool.Dispose());
        lease.Dispose(); lease.Dispose();
        using (pool.Pin(source, 1)) { }
        pool.Dispose();
        Assert.Throws<ObjectDisposedException>(() => pool.Pin(source, 0));
    }

    [Test]
    public void DirtyEvictionWritesAndRetainedViewsStaySafe()
    {
        using var pool = new CurioBufferPool(1); var source = new Source("a");
        ReadOnlyMemory<byte> view;
        using (var lease = pool.Pin(source, 0))
        {
            lease.Page.WriteSlot([1, 2, 3]); lease.MarkDirty(); view = lease.Page.ReadSlot(0);
        }
        using (pool.Pin(source, 1)) { }
        Assert.That(source.Writes, Is.EqualTo(1)); Assert.That(source.Flushes, Is.EqualTo(1));
        Assert.That(view.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
        using var reloaded = pool.Pin(source, 0);
        Assert.That(reloaded.Page.ReadSlot(0).ToArray(), Is.EqualTo(view.ToArray()));
    }

    [TestCase("read")]
    [TestCase("write")]
    [TestCase("flush")]
    public void IoFailuresRetainDirtyDataAndCanBeRetried(string failure)
    {
        using var pool = new CurioBufferPool(1); var source = new Source("a");
        using (var lease = pool.Pin(source, 0)) { lease.Page.WriteSlot([42]); lease.MarkDirty(); }
        source.FailRead = failure == "read"; source.FailWrite = failure == "write"; source.FailFlush = failure == "flush";
        Assert.Throws<IOException>(() => pool.Pin(source, 1));
        Assert.That(pool.Stats.Frames, Is.EqualTo(1)); Assert.That(pool.Stats.DirtyFrames, Is.EqualTo(1));
        source.FailRead = source.FailWrite = source.FailFlush = false;
        using (var lease = pool.Pin(source, 0)) Assert.That(lease.Page.ReadSlot(0).ToArray(), Is.EqualTo(new byte[] { 42 }));
        pool.Flush(); Assert.That(pool.Stats.DirtyFrames, Is.Zero);
    }

    [Test]
    public void StaleLeasesAndUnpublishedChangesCannotOverwriteFrames()
    {
        using var pool = new CurioBufferPool(1); var source = new Source("a");
        using (var first = pool.Pin(source, 0))
        using (var second = pool.Pin(source, 0))
        {
            first.Page.WriteSlot([1]); first.MarkDirty();
            second.Page.WriteSlot([2]); Assert.Throws<CurioException>(() => second.MarkDirty());
        }
        using (var read = pool.Pin(source, 0)) Assert.That(read.Page.ReadSlot(0).ToArray(), Is.EqualTo(new byte[] { 1 }));
        Assert.Throws<CurioException>(() => pool.Clear());
        pool.Flush(); pool.Clear(); Assert.That(pool.Stats.Frames, Is.Zero);
    }

    [Test]
    public async Task CancelledMissDoesNotEvictOrDiscardDirtyData()
    {
        using var pool = new CurioBufferPool(1); var source = new Source("a");
        using (var lease = pool.Pin(source, 0)) { lease.Page.WriteSlot([1]); lease.MarkDirty(); }
        Assert.ThrowsAsync<OperationCanceledException>(async () => await pool.PinAsync(source, 1, new CancellationToken(true)));
        Assert.That(pool.Stats.DirtyFrames, Is.EqualTo(1));
        await pool.FlushAsync();
    }

    [Test]
    public void ConnectionCloseAndAppendRejectPinnedCapacityWithoutLosingThePage()
    {
        var path = Path.Combine(Path.GetTempPath(), "curio-pinned-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var connection = CurioConnection.Open("Data Source=" + path, bufferPages: 1))
            {
                connection.Append();
                using (var lease = connection.PinPage(0))
                {
                    Assert.Throws<CurioException>(() => connection.Dispose());
                    Assert.Throws<CurioException>(() => connection.Append());
                    Assert.That(connection.PageCount, Is.EqualTo(1));
                    lease.Page.WriteSlot([42]); lease.MarkDirty();
                }
            }
            using var reopened = CurioConnection.Open("Data Source=" + path);
            Assert.That(reopened.Read(0).ReadSlot(0).ToArray(), Is.EqualTo(new byte[] { 42 }));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Test]
    public void ConnectionSharesCacheAcrossFilesAndPersistsOnClose()
    {
        var path = Path.Combine(Path.GetTempPath(), "curio-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var connection = CurioConnection.Open("Data Source=" + path, bufferPages: 2))
            {
                var page = connection.Append(); page.WriteSlot([7]); connection.Write(page);
                Assert.That(connection.Read(0).ReadSlot(0).ToArray(), Is.EqualTo(new byte[] { 7 }));
                var table = connection.Catalog.CreateTable(new CurioTableSchema("t", new CurioColumn("n", CurioColumnType.Int64)));
                var id = table.Insert(new CurioRecord(new CurioValue.Int64(9)));
                Assert.That(table.Read(id).Values[0], Is.EqualTo(new CurioValue.Int64(9)));
                Assert.That(connection.BufferPool.Stats.Hits, Is.GreaterThan(0));
                Assert.That(connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(2));
            }
            using var reopened = CurioConnection.Open("Data Source=" + path);
            Assert.That(reopened.Read(0).ReadSlot(0).ToArray(), Is.EqualTo(new byte[] { 7 }));
            Assert.That(reopened.OpenTable("t").Scan().Count, Is.EqualTo(1));
        }
        finally { Directory.Delete(path, true); }
    }
}
