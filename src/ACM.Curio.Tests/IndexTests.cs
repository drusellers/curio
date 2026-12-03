using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class IndexTests
{
    string _path = "";
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string IndexPath => Path.Combine(_path, "index-00000001.dat");
    string Marker => Path.Combine(_path, "table-00000001.index-dirty");
    [SetUp] public void Setup() => _path = Path.Combine(Path.GetTempPath(), "curio-index-" + Guid.NewGuid().ToString("N"));
    [TearDown] public void Teardown() { if (Directory.Exists(_path)) Directory.Delete(_path, true); }
    static CurioTable Create(CurioConnection connection) => connection.Catalog.CreateTable(new CurioTableSchema("items",
        new CurioColumn("key", CurioColumnType.Int64, true), new CurioColumn("label", CurioColumnType.Text)));
    static CurioRecord Row(long? key, string text = "value") => new(key.HasValue ? new CurioValue.Int64(key.Value) : CurioValue.Null, new CurioValue.Text(text));

    [Test]
    public void DuplicateKeysRangesNullOmissionAndPersistence()
    {
        CurioRecordId first, second;
        using (var connection = CurioConnection.Open(Connection))
        {
            var table = Create(connection);
            first = table.Insert(Row(2)); second = table.Insert(Row(2)); table.Insert(Row(-1)); table.Insert(Row(null));
            var index = connection.Indexes.Create("by_key", 1, "key");
            Assert.That(index.Info().Entries, Is.EqualTo(3));
            Assert.That(index.Find(new CurioValue.Int64(2)).Select(row => row.Id), Is.EqualTo(new[] { first, second }));
            Assert.That(index.Find(CurioValue.Null), Is.Empty);
            Assert.That(index.Range(new CurioValue.Int64(-1), new CurioValue.Int64(2)).Count, Is.EqualTo(3));
            Assert.Throws<CurioException>(() => index.Find(new CurioValue.Text("2")));
            Assert.Throws<CurioException>(() => index.Range(new CurioValue.Int64(5), new CurioValue.Int64(1)));
        }
        using var reopened = CurioConnection.Open(Connection, bufferPages: 4);
        var persisted = reopened.Indexes.Open("BY_KEY");
        Assert.That(persisted.Find(new CurioValue.Int64(2)).Select(row => row.Id), Is.EqualTo(new[] { first, second }));
    }

    [Test]
    public void MutationsRebuildAllIndexesWithoutStaleResults()
    {
        using var connection = CurioConnection.Open(Connection, bufferPages: 1);
        var table = Create(connection);
        var a = table.Insert(Row(1, "a"));
        var numeric = connection.Indexes.Create("numeric", 1, "key");
        var text = connection.Indexes.Create("labels", 1, "label");
        var b = table.Insert(Row(2, "b"));
        Assert.That(numeric.Find(new CurioValue.Int64(2)).Single().Id, Is.EqualTo(b));
        table.Update(a, Row(3, "c"));
        Assert.That(numeric.Find(new CurioValue.Int64(1)), Is.Empty);
        Assert.That(text.Find(new CurioValue.Text("a")), Is.Empty);
        Assert.That(text.Find(new CurioValue.Text("c")).Single().Id, Is.EqualTo(a));
        table.Delete(b);
        Assert.That(numeric.Find(new CurioValue.Int64(2)), Is.Empty);
        Assert.That(File.Exists(Marker), Is.False);
        Assert.That(connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(1));
    }

    [TestCase(65)] // Nine leaves: exercises redistribution of a unary tail branch.
    [TestCase(500)]
    public void MultiLevelBalancedTreeFindsDuplicatesAcrossLeafAndBranchBoundaries(int rowCount)
    {
        using var connection = CurioConnection.Open(Connection);
        var table = connection.Catalog.CreateTable(new CurioTableSchema("large", new CurioColumn("key", CurioColumnType.Text)));
        string Key(int i) => (i % 31).ToString("D3") + new string('x', 440);
        var expected = new List<CurioRecordId>();
        for (var index = 0; index < rowCount; index++)
        { var id = table.Insert(new CurioRecord(new CurioValue.Text(Key(index)))); if (index % 31 == 15) expected.Add(id); }
        var tree = connection.Indexes.Create("large_tree", 1, "key");
        Assert.That(tree.Info().Height, Is.GreaterThanOrEqualTo(3));
        Assert.That(tree.Find(new CurioValue.Text(Key(15))).Select(row => row.Id), Is.EqualTo(expected));
        Assert.That(tree.LastNodeVisits, Is.LessThan(12));
        Assert.That(tree.Range().Count, Is.EqualTo(rowCount));
        var range = tree.Range(new CurioValue.Text(Key(10)), new CurioValue.Text(Key(12)));
        Assert.That(range.Count, Is.EqualTo(Enumerable.Range(0, rowCount).Count(i => i % 31 is >= 10 and <= 12)));
    }

    [Test]
    public void EmptyIndexesRemainUsableAfterInsertAndDelete()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = Create(connection); var index = connection.Indexes.Create("empty_tree", 1, "key");
        Assert.That(index.Info().Height, Is.EqualTo(1)); Assert.That(index.Range(), Is.Empty);
        var id = table.Insert(Row(9)); Assert.That(index.Find(new CurioValue.Int64(9)).Count, Is.EqualTo(1));
        table.Delete(id); Assert.That(index.Info().Entries, Is.Zero); Assert.That(index.Range(), Is.Empty);
    }

    [Test]
    public void DirtyMarkerFailsClosedUntilExplicitRebuildAndMissingFilesCanBeRepaired()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = Create(connection); table.Insert(Row(1)); var index = connection.Indexes.Create("by_key", 1, "key");
        File.WriteAllText(Marker, "simulated interrupted rebuild");
        Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(1)));
        Assert.Throws<CurioException>(() => table.Insert(Row(2)));
        Assert.That(table.Scan().Count, Is.EqualTo(1));
        connection.Indexes.RebuildTable(1);
        Assert.That(index.Find(new CurioValue.Int64(1)).Count, Is.EqualTo(1));
        File.Delete(IndexPath); connection.BufferPool.Clear();
        Assert.Throws<CurioException>(() => index.Info());
        connection.Indexes.RebuildTable(1);
        Assert.That(index.Find(new CurioValue.Int64(1)).Count, Is.EqualTo(1));
    }

    [Test]
    public void KeyLimitsAndDuplicateNamesRejectBeforeHeapMutation()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = Create(connection); table.Insert(Row(1));
        connection.Indexes.Create("labels", 1, "label");
        var before = File.ReadAllBytes(Path.Combine(_path, "table-00000001.dat"));
        var indexBefore = File.ReadAllBytes(IndexPath);
        Assert.Throws<CurioException>(() => table.Insert(Row(2, new string('x', 503))));
        Assert.Throws<CurioException>(() => connection.Indexes.Create("LABELS", 1, "key"));
        Assert.That(File.ReadAllBytes(Path.Combine(_path, "table-00000001.dat")), Is.EqualTo(before));
        Assert.That(File.ReadAllBytes(IndexPath), Is.EqualTo(indexBefore)); Assert.That(File.Exists(Marker), Is.False);
    }

    [Test]
    public void InvalidExistingKeysDoNotPublishAnIndexOrItsCatalog()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = Create(connection); table.Insert(Row(1, new string('x', 1000)));
        Assert.Throws<CurioException>(() => connection.Indexes.Create("too_large", 1, "label"));
        Assert.That(File.Exists(IndexPath), Is.False); Assert.That(File.Exists(Path.Combine(_path, "indexes.dat")), Is.False);
    }

    [Test]
    public void CorruptTreeDescriptorIsRejectedAndRebuildReplacesIt()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = Create(connection); table.Insert(Row(1)); var index = connection.Indexes.Create("keys", 1, "key");
        using (var file = CurioFile.Open(IndexPath))
        { var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("wrong")))); file.Write(page); file.Flush(); }
        connection.BufferPool.Clear();
        Assert.Throws<CurioException>(() => index.Range());
        connection.Indexes.RebuildTable(1); Assert.That(index.Range().Count, Is.EqualTo(1));
    }

    sealed class DiskSource(string path) : ICurioPageSource
    {
        public string Identity => path;
        public Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
        { using var file = CurioFile.Open(path); return Task.FromResult(file.Read(page)); }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected test write.");
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    [Test]
    public void FailedPostMutationRebuildFailsClosedAndCanBeRetried()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = Create(connection); var id = table.Insert(Row(1));
        var index = connection.Indexes.Create("keys", 1, "key"); _ = index.Info();
        using (connection.BufferPool.Pin(new DiskSource(IndexPath), 0))
        {
            // Deliberately prevent replacing the old index after the heap update is flushed.
            Assert.Throws<CurioException>(() => table.Update(id, Row(2)));
            Assert.That(table.Read(id).Values[0], Is.EqualTo(new CurioValue.Int64(2)));
            Assert.That(File.Exists(Marker), Is.True);
            Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(1)));
            Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(2)));
        }
        connection.Indexes.RebuildTable(1);
        Assert.That(index.Find(new CurioValue.Int64(1)), Is.Empty);
        Assert.That(index.Find(new CurioValue.Int64(2)).Single().Id, Is.EqualTo(id));
    }

    [Test]
    public void CyclicBranchPointersAreRejectedWithoutFollowingThem()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = connection.Catalog.CreateTable(new CurioTableSchema("t", new CurioColumn("key", CurioColumnType.Text)));
        for (var i = 0; i < 20; i++) table.Insert(new CurioRecord(new CurioValue.Text(i.ToString("D2") + new string('x', 440))));
        var index = connection.Indexes.Create("keys", 1, "key"); var info = index.Info();
        Assert.That(info.Height, Is.GreaterThan(1));
        using (var file = CurioFile.Open(IndexPath))
        {
            var branch = file.Read(info.RootPage);
            var key = CurioRecordCodec.Decode(branch.ReadSlot(1).Span).Values[0];
            branch.UpdateSlot(1, CurioRecordCodec.Encode(new CurioRecord(key, new CurioValue.Int64(info.RootPage))));
            file.Write(branch); file.Flush();
        }
        connection.BufferPool.Clear();
        Assert.Throws<CurioException>(() => index.Range());
    }

    [Test]
    public void CliExposesCacheCountersAndPersistentIndexOperations()
    {
        JsonDocument Run(params string[] command)
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.That(CliApplication.Run([_path, .. command], output, error), Is.Zero, error.ToString());
            return JsonDocument.Parse(output.ToString());
        }
        using var page = Run("page", "append");
        using var cache = Run("cache", "demo", "0", "3");
        Assert.That(cache.RootElement.GetProperty("hits").GetInt32(), Is.EqualTo(2));
        Assert.That(cache.RootElement.GetProperty("reads").GetInt32(), Is.EqualTo(1));
        using var schema = Run("table", "create", "t", "n:int64", "time:datetimez");
        using var row = Run("table", "insert", "t", "int64:9", "datetimez:2026-01-01T05:45:00+05:45");
        Assert.That(row.RootElement.GetProperty("values")[1].GetProperty("value").GetString(), Does.EndWith("+05:45"));
        using var created = Run("index", "create", "keys", "t", "n");
        using var list = Run("index", "list");
        Assert.That(list.RootElement.GetArrayLength(), Is.EqualTo(1));
        using var info = Run("index", "inspect", "keys");
        Assert.That(info.RootElement.GetProperty("tree").GetProperty("height").GetInt32(), Is.EqualTo(1));
        using var found = Run("index", "find", "keys", "int64:9");
        Assert.That(found.RootElement.GetProperty("rows").GetArrayLength(), Is.EqualTo(1));
        using var range = Run("index", "range", "keys", "*", "int64:9");
        Assert.That(range.RootElement.GetProperty("rows").GetArrayLength(), Is.EqualTo(1));
        using var updated = Run("table", "update", "t", "0", "0", "int64:10", "datetimez:2026-01-01T00:00:00Z");
        using var missing = Run("index", "find", "keys", "int64:9");
        Assert.That(missing.RootElement.GetProperty("rows").GetArrayLength(), Is.Zero);
        using var rebuilt = Run("index", "rebuild", "t");
        using var deleted = Run("table", "delete", "t", "0", "0");
        using var empty = Run("index", "range", "keys", "*", "*");
        Assert.That(empty.RootElement.GetProperty("rows").GetArrayLength(), Is.Zero);
    }

    [Test]
    public void TemporalIndexOrderingUsesInstantsAndSignedElapsedTicks()
    {
        using var connection = CurioConnection.Open(Connection);
        var table = connection.Catalog.CreateTable(new CurioTableSchema("times", new CurioColumn("instant", CurioColumnType.DateTimeZ), new CurioColumn("duration", CurioColumnType.Duration)));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45"), new CurioValue.Duration(TimeSpan.FromTicks(-1))));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00"), new CurioValue.Duration(TimeSpan.FromTicks(1))));
        var instants = connection.Indexes.Create("instants", 1, "instant");
        var durations = connection.Indexes.Create("durations", 1, "duration");
        Assert.That(instants.Find(CurioTemporal.Parse("datetimez", "2026-01-01T00:00:00Z")).Count, Is.EqualTo(2));
        Assert.That(durations.Range(upper: new CurioValue.Duration(TimeSpan.Zero)).Count, Is.EqualTo(1));
    }
}
