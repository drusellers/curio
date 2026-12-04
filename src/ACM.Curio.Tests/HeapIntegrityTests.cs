using System.Data.Common;
using ACM.Curio.Cli;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class HeapIntegrityTests
{
    string _path = ""; CurioConnection _connection = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Heap => Path.Combine(_path, "table-00000001.dat");
    static string PhysicalTemp()
    {
        var path = Path.GetFullPath(Path.GetTempPath()); var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        { var info = new DirectoryInfo(Path.Combine(current, part)); current = info.LinkTarget is null ? info.FullName : info.ResolveLinkTarget(true)!.FullName; }
        return current;
    }
    [SetUp] public void Setup()
    { _path = Path.Combine(PhysicalTemp(), "curio-heap-check-" + Guid.NewGuid().ToString("N")); _connection = CurioConnection.Open(Connection, 1); }
    [TearDown] public void Cleanup() { _connection.Dispose(); Directory.Delete(_path, true); }
    CurioTable Table() => _connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("id", CurioColumnType.Int64), new CurioColumn("name", CurioColumnType.Text, true)));
    static CurioRecord Row(long id = 1, string? name = "Ada") => new(new CurioValue.Int64(id), name is null ? CurioValue.Null : new CurioValue.Text(name));
    [Test]
    public void EmptyAndMultiPageTombstonesValidateWithoutCacheChangesOrWrites()
    {
        var table = Table(); Assert.That(_connection.CheckHeap("items").Complete, Is.True);
        var id = table.Insert(Row(1, new string('x', 3000))); table.Insert(Row(2, new string('y', 3000))); table.Delete(id);
        var bytes = File.ReadAllBytes(Heap); var stats = _connection.BufferPool.Stats; var report = _connection.CheckHeap("ITEMS");
        Assert.That(report.Complete, Is.True); Assert.That(report.HasFindings, Is.False); Assert.That(report.PagesRead, Is.EqualTo(2));
        Assert.That(report.SlotsChecked, Is.EqualTo(2)); Assert.That(report.DeletedSlots, Is.EqualTo(1)); Assert.That(report.ValidRows, Is.EqualTo(1));
        Assert.That(report.IndexConsistencyChecked, Is.False); Assert.That(_connection.BufferPool.Stats, Is.EqualTo(stats)); Assert.That(File.ReadAllBytes(Heap), Is.EqualTo(bytes));
        _connection.Dispose(); Assert.That(CurioHeapIntegrity.Inspect(_path, "items").ValidRows, Is.EqualTo(1));
    }
    [TestCase("header")]
    [TestCase("slots")]
    [TestCase("record")]
    [TestCase("schema")]
    public void CorruptionHasPhysicalLocationAndDoesNotPreventInspectingLaterPages(string kind)
    {
        var table = Table(); table.Insert(Row(1, new string('x', 3000))); table.Insert(Row(2, new string('y', 3000)));
        _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Heap))
        {
            var page = file.Read(0);
            if (kind == "record") page.UpdateSlot(0, [1, 2, 3]);
            if (kind == "schema") page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("wrong"), CurioValue.Null)));
            if (kind is "record" or "schema") { file.Write(page); file.Flush(); }
        }
        if (kind is "header" or "slots") using (var stream = File.OpenWrite(Heap)) { stream.Position = kind == "header" ? 0 : 18; stream.WriteByte(kind == "header" ? (byte)0 : (byte)1); }
        var bytes = File.ReadAllBytes(Heap); var report = _connection.CheckHeap("items");
        Assert.That(report.Complete, Is.True); Assert.That(report.HasFindings, Is.True); Assert.That(report.ValidRows, Is.EqualTo(1));
        Assert.That(report.Issues.Single().Page, Is.Zero); Assert.That(report.Issues.Single().Slot, kind is "record" or "schema" ? Is.EqualTo((ushort)0) : Is.Null);
        Assert.That(File.ReadAllBytes(Heap), Is.EqualTo(bytes));
    }
    [Test]
    public void InclusivePageSlotByteAndIssueLimitsNeverClaimUncheckedWorkComplete()
    {
        var table = Table(); table.Insert(Row(1, new string('x', 3000))); table.Insert(Row(2, new string('y', 3000)));
        Assert.That(_connection.CheckHeap("items", new(2, 2, 8192, 1)).Complete, Is.True);
        Assert.That(_connection.CheckHeap("items", new(MaxPages: 1)).Complete, Is.False);
        Assert.That(_connection.CheckHeap("items", new(MaxSlots: 1)).Complete, Is.False);
        Assert.That(_connection.CheckHeap("items", new(MaxBytes: 8191)).Complete, Is.False);
        _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Heap)) for (uint p = 0; p < 2; p++) { var page = file.Read(p); page.UpdateSlot(0, [0]); file.Write(page); file.Flush(); }
        var report = _connection.CheckHeap("items", new(MaxIssues: 1)); Assert.That(report.Complete, Is.False); Assert.That(report.Issues.Count, Is.EqualTo(1));
    }
    [Test]
    public void MissingRetiredUntrustedAndLinkedTargetsAreNeverGuessedOrRecreated()
    {
        var table = Table(); Assert.That(_connection.CheckHeap("absent").Complete, Is.False);
        _connection.Catalog.DropTable("items"); Assert.That(_connection.CheckHeap("items").Complete, Is.False); Assert.That(File.Exists(Heap), Is.False);
        Assert.Throws<CurioException>(() => table.Scan());
    }
    [Test]
    public void AllScalarSchemasAndRequiredNullabilityAreValidated()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("events", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("local", CurioColumnType.DateTime), new CurioColumn("instant", CurioColumnType.DateTimeZ), new CurioColumn("elapsed", CurioColumnType.Duration)));
        table.Insert(new CurioRecord(new CurioValue.Int64(long.MinValue), CurioTemporal.Parse("datetime", "2026-01-01T00:00:00.0000001"),
            CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45"), new CurioValue.Duration(TimeSpan.MinValue)));
        Assert.That(_connection.CheckHeap("events").ValidRows, Is.EqualTo(1));
        _connection.BufferPool.Clear(); using (var file = CurioFile.Open(Heap)) { var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(CurioValue.Null, CurioValue.Null, CurioValue.Null, CurioValue.Null))); file.Write(page); file.Flush(); }
        Assert.That(_connection.CheckHeap("events").Issues.Single().Message, Does.Contain("null"));
    }
    [Test]
    public void CliRequiresExistingStorageAndReportsFindingsWithoutSuccessClaims()
    {
        var table = Table(); table.Insert(Row()); _connection.Dispose(); using var output = new StringWriter(); using var error = new StringWriter();
        Assert.That(CliApplication.Run(new[] { _path, "check-heap", "items" }, output, error), Is.Zero, error.ToString());
        Assert.That(output.ToString(), Does.Contain("\"complete\": true"));
        var missing = Path.Combine(_path, "missing"); Assert.That(CliApplication.Run(new[] { missing, "check-heap", "items" }, output, error), Is.EqualTo(1)); Assert.That(Directory.Exists(missing), Is.False);
        Assert.That(CliApplication.Run(new[] { missing, "check-heap", "items", "--max-pages", "0" }, output, error), Is.EqualTo(2)); Assert.That(Directory.Exists(missing), Is.False);
    }
}
