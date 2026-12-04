using System.Data.Common;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class IncrementalIndexTests
{
    string _path = ""; CurioConnection _connection = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    [SetUp] public void Setup()
    { _path = Path.Combine(Path.GetTempPath(), "curio-incremental-" + Guid.NewGuid().ToString("N")); _connection = CurioConnection.Open(Connection, 1); }
    [TearDown] public void Cleanup() { _connection.Dispose(); Directory.Delete(_path, true); }
    static CurioRecord Row(int key, int payload = 0) => new(key < 0 ? CurioValue.Null : new CurioValue.Text($"{key:0000}" + new string('x', 390)), new CurioValue.Int64(payload));
    CurioTable Table() => _connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("key", CurioColumnType.Text, true), new CurioColumn("payload", CurioColumnType.Int64)));
    static IEnumerable<CurioRecordId> Expected(Dictionary<CurioRecordId, CurioRecord> rows) => rows.Where(row => row.Value.Values[0] is not CurioValue.NullValue)
        .OrderBy(row => row.Value.Values[0], CurioValueComparer.Instance).ThenBy(row => row.Key.Page).ThenBy(row => row.Key.Slot).Select(row => row.Key);
    [TestCase(123)] [TestCase(482)] [TestCase(987)]
    public void RandomizedDuplicateNullInsertUpdateDeleteMatchesHeapReferenceAcrossReopen(int seed)
    {
        var random = new Random(seed); var table = Table(); var rows = new Dictionary<CurioRecordId, CurioRecord>();
        for (var i = 0; i < 240; i++) { var row = Row(random.Next(24)); rows.Add(table.Insert(row), row); }
        var index = _connection.Indexes.Create("keys", table.Definition.Id, "key");
        for (var i = 0; i < 650; i++)
        {
            var kind = random.Next(3);
            if (rows.Count == 0 || kind == 0)
            { var row = Row(random.Next(-2, 35), i); rows.Add(table.Insert(row), row); }
            else
            {
                var id = rows.Keys.ElementAt(random.Next(rows.Count));
                if (kind == 1)
                {
                    var row = Row(random.Next(-2, 35), i);
                    try { table.ValidateUpdates(new[] { new CurioTableRow(id, row) }); }
                    catch (CurioException ex) when (ex.Message.Contains("does not fit", StringComparison.Ordinal)) { continue; }
                    table.Update(id, row); rows[id] = row;
                }
                else { table.Delete(id); rows.Remove(id); }
            }
            if (i % 17 != 0) continue;
            Assert.That(index.Range().Select(row => row.Id), Is.EqualTo(Expected(rows)), $"seed={seed}, operation={i}");
            _connection.Dispose(); _connection = CurioConnection.Open(Connection, 1); table = _connection.OpenTable("items"); index = _connection.Indexes.Open("keys");
        }
        Assert.That(index.Range().Select(row => row.Id), Is.EqualTo(Expected(rows)));
        Assert.That(Directory.GetFiles(_path, "index-build-*.tmp"), Is.Empty);
    }
    [Test]
    public void RepeatedSplitsMergesRootGrowthAndShrinkPreserveLeafOrderAndEmptyTree()
    {
        var table = Table(); var index = _connection.Indexes.Create("keys", table.Definition.Id, "key");
        var ids = new List<CurioRecordId>();
        for (var i = 0; i < 450; i++) ids.Add(table.Insert(Row(i % 91)));
        Assert.That(index.Info().Height, Is.GreaterThanOrEqualTo(3));
        var pages = index.Info().Pages;
        var random = new Random(832); foreach (var id in ids.OrderBy(_ => random.Next()).ToArray()) table.Delete(id);
        Assert.That(index.Info().Height, Is.EqualTo(1)); Assert.That(index.Range(), Is.Empty); Assert.That(index.Info().Entries, Is.Zero);
        Assert.That(index.Info().Pages, Is.EqualTo(pages), "Retired tree pages remain unreferenced; no free-list/truncation.");
        var fresh = table.Insert(Row(4)); Assert.That(index.Find(Row(4).Values[0]).Single().Id, Is.EqualTo(fresh));
    }
    [TestCase(125)] [TestCase(991)]
    public void VariableSizeSeparatorsAndDuplicateRunsSurviveMixedChanges(int seed)
    {
        var random = new Random(seed); var table = Table(); var rows = new Dictionary<CurioRecordId, CurioRecord>();
        CurioRecord Variable(int key) => new(new CurioValue.Text($"{key:0000}" + new string('x', key * 73 % 470)), new CurioValue.Int64(key));
        for (var i = 0; i < 650; i++) { var row = Variable(random.Next(80)); rows.Add(table.Insert(row), row); }
        var index = _connection.Indexes.Create("keys", table.Definition.Id, "key");
        for (var i = 0; i < 1000; i++)
        {
            if (random.Next(3) == 0)
            { var row = Variable(random.Next(100)); rows.Add(table.Insert(row), row); }
            else
            {
                var id = rows.Keys.ElementAt(random.Next(rows.Count));
                if (random.Next(2) == 0) { table.Delete(id); rows.Remove(id); }
                else
                {
                    var row = Variable(random.Next(100));
                    try { table.ValidateUpdates(new[] { new CurioTableRow(id, row) }); }
                    catch (CurioException ex) when (ex.Message.Contains("does not fit", StringComparison.Ordinal)) { continue; }
                    table.Update(id, row); rows[id] = row;
                }
            }
            if (i % 53 == 0) Assert.That(index.Range().Select(row => row.Id), Is.EqualTo(Expected(rows)), $"seed={seed}; op={i}");
        }
        Assert.That(index.Range().Select(row => row.Id), Is.EqualTo(Expected(rows)));
    }
    [Test]
    public void UnchangedIndexKeyDoesNotRewriteTreeAndLocalInsertDoesNotRewriteUnrelatedPages()
    {
        var table = Table(); var ids = new List<CurioRecordId>(); for (var i = 0; i < 180; i++) ids.Add(table.Insert(Row(i)));
        var index = _connection.Indexes.Create("keys", table.Definition.Id, "key"); var path = Path.Combine(_path, "index-00000001.dat");
        var before = File.ReadAllBytes(path); table.Update(ids[20], Row(20, 999)); Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
        table.Insert(Row(5)); var after = File.ReadAllBytes(path);
        var changed = Enumerable.Range(0, before.Length / CurioPage.PageSize).Count(page => !before.AsSpan(page * CurioPage.PageSize, CurioPage.PageSize).SequenceEqual(after.AsSpan(page * CurioPage.PageSize, CurioPage.PageSize)));
        Assert.That(changed, Is.LessThanOrEqualTo(2 * index.Info().Height + 1));
        Assert.That(index.Info().Entries, Is.EqualTo(181));
    }
}
