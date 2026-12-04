using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class OwnershipAuditTests
{
    string _path = "";
    CurioConnection _connection = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Owned(string name) => Path.Combine(_path, name);
    const string Heap = "table-00000001.dat", Tree = "index-00000001.dat";
    static string PhysicalTemp()
    {
        var path = Path.GetFullPath(Path.GetTempPath()); var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var info = new DirectoryInfo(Path.Combine(current, part));
            current = info.LinkTarget is null ? info.FullName : info.ResolveLinkTarget(true)!.FullName;
        }
        return current;
    }
    [SetUp]
    public void Setup()
    {
        _path = Path.Combine(PhysicalTemp(), "curio-audit-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(Connection, bufferPages: 1);
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    CurioTable Seed()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64)));
        table.Insert(new CurioRecord(new CurioValue.Int64(1))); _connection.Indexes.Create("ids", table.Definition.Id, "id"); return table;
    }
    void Reopen(int frames = 1) { _connection.Dispose(); _connection = CurioConnection.Open(Connection, frames); }
    Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").ToDictionary(path => path, System.IO.File.ReadAllBytes);
    void Unchanged(Dictionary<string, byte[]> before)
    {
        Assert.That(Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var pair in before) Assert.That(System.IO.File.ReadAllBytes(pair.Key), Is.EqualTo(pair.Value));
        Assert.That(new FileInfo(Owned("primary.dat")).Length, Is.Zero);
    }
    static (int Code, string Output, string Error) Cli(params string[] args)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(args, output, error); return (code, output.ToString(), error.ToString());
    }
    static CurioAuditFile File(CurioOwnershipReport report, string name) => report.Files.Single(file => file.Name == name);
    void Rewrite(string name, ushort slot, Func<CurioValue[], CurioValue[]> rewrite)
    {
        _connection.BufferPool.Clear();
        using var file = CurioFile.Open(Owned(name)); var page = file.Read(0);
        var values = CurioRecordCodec.Decode(page.ReadSlot(slot).Span).Values.ToArray();
        page.UpdateSlot(slot, CurioRecordCodec.Encode(new CurioRecord(rewrite(values)))); file.Write(page); file.Flush();
    }
    [Test]
    public void EmptyPrimaryOnlyAuditDoesNotBootstrapAndStandaloneRequiresExclusiveExistingOwnership()
    {
        var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.Complete, Is.True); Assert.That(report.HasFindings, Is.False); Assert.That(report.TablesCatalog.Status, Is.EqualTo("absent"));
        Assert.That(report.TablesCatalog.HighWaterId, Is.Null); Assert.That(report.Tables, Is.Empty); Unchanged(before);
        Assert.Throws<IOException>(() => CurioOwnershipAudit.Inspect(_path));
        _connection.Dispose(); Assert.That(CurioOwnershipAudit.Inspect(_path).HasFindings, Is.False); Unchanged(before);
    }
    [Test]
    public void LiveCatalogsReturnImmutableDefinitionsAndExactHighWaterWithoutTouchingOneFrameCache()
    {
        Seed(); var stats = _connection.BufferPool.Stats; var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.Complete, Is.True); Assert.That(report.HasFindings, Is.False); Assert.That(report.FullIntegrityChecked, Is.False);
        Assert.That(report.TablesCatalog.Version, Is.EqualTo(1)); Assert.That(report.IndexesCatalog.Version, Is.EqualTo(1));
        Assert.That(report.TablesCatalog.HighWaterId, Is.EqualTo(1)); Assert.That(report.IndexesCatalog.HighWaterId, Is.EqualTo(1));
        Assert.That(File(report, Heap).Ownership, Is.EqualTo("live")); Assert.That(File(report, Tree).Ownership, Is.EqualTo("live"));
        Assert.That(report.CatalogPagesRead, Is.EqualTo(2)); Assert.That(report.EntriesObserved, Is.EqualTo(5));
        Assert.That(_connection.BufferPool.Stats, Is.EqualTo(stats)); Unchanged(before);
        Assert.Throws<NotSupportedException>(() => ((IList<CurioAuditFile>)report.Files)[0] = File(report, Heap));
        Assert.Throws<NotSupportedException>(() => ((IList<CurioAuditTable>)report.Tables).Clear());
        _connection.Dispose(); Assert.That(report.Tables.Single().Definition.Schema.Name, Is.EqualTo("people"));
    }
    [Test]
    public void RetiredHistoryHighWaterAndSameNameReplacementsRemainVisibleAfterReopen()
    {
        Seed(); _connection.Catalog.DropTable("people"); var report = _connection.AuditOwnership();
        Assert.That(report.Complete, Is.True); Assert.That(report.Tables.Single().Retired, Is.True); Assert.That(report.Indexes.Single().Retired, Is.True);
        Assert.That(report.TablesCatalog.Version, Is.EqualTo(2)); Assert.That(report.TablesCatalog.HighWaterId, Is.EqualTo(1));
        Assert.That(report.QuarantinedTableIds, Is.EqualTo(new uint[] { 1 })); Assert.That(report.HasFindings, Is.True);
        Reopen(); report = _connection.AuditOwnership(); Assert.That(report.HasFindings, Is.False); Assert.That(report.QuarantinedTableIds, Is.Empty);
        Seed(); report = _connection.AuditOwnership(); Assert.That(report.Tables.Select(row => row.Retired), Is.EqualTo(new[] { true, false }));
        Assert.That(report.TablesCatalog.HighWaterId, Is.EqualTo(2)); Assert.That(report.IndexesCatalog.HighWaterId, Is.EqualTo(2));
        Assert.That(File(report, "table-00000002.dat").Ownership, Is.EqualTo("live"));
    }
    [Test]
    public void PartialDropLeftoversAreRetiredNotLiveOrAutomaticCleanupCandidates()
    {
        Seed(); _connection.Catalog.DropTable("people");
        System.IO.File.WriteAllBytes(Owned(Heap), []); System.IO.File.WriteAllBytes(Owned(Tree), []);
        System.IO.File.WriteAllText(Owned("table-00000001.index-dirty"), "retired marker");
        var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(File(report, Heap).Ownership, Is.EqualTo("retired")); Assert.That(File(report, Tree).Ownership, Is.EqualTo("retired"));
        Assert.That(report.Issues.Count(issue => issue.Code == "retired-file"), Is.EqualTo(3)); Unchanged(before);
        Assert.That(report.QuarantinedTableIds, Is.EqualTo(new uint[] { 1 }));
    }
    [Test]
    public void OrphanCandidatesMarkersTemporaryBuildsAndUnrelatedEntriesAreNotOpenedOrDeleted()
    {
        Seed(); System.IO.File.WriteAllBytes(Owned("table-00000009.dat"), []); System.IO.File.WriteAllBytes(Owned("index-00000009.dat"), []);
        System.IO.File.WriteAllText(Owned("table-00000001.index-dirty"), "do not open this marker");
        var temp = "index-build-" + Guid.NewGuid().ToString("N") + ".tmp"; System.IO.File.WriteAllText(Owned(temp), "leftover");
        Directory.CreateDirectory(Owned("unrelated")); System.IO.File.WriteAllText(Path.Combine(Owned("unrelated"), "sentinel"), "unread");
        System.IO.File.CreateSymbolicLink(Owned("unrecognized-link"), "/no/such/external/target");
        var report = _connection.AuditOwnership();
        Assert.That(File(report, "table-00000009.dat").Ownership, Is.EqualTo("unregistered")); Assert.That(File(report, temp).Kind, Is.EqualTo("build-temporary"));
        Assert.That(File(report, "unrelated").PathKind, Is.EqualTo("not-inspected")); Assert.That(File(report, "unrecognized-link").PathKind, Is.EqualTo("not-inspected"));
        Assert.That(report.Issues.Any(issue => issue.Code == "dirty-marker"), Is.True); Assert.That(report.Issues.Any(issue => issue.Code == "build-temporary"), Is.True);
        Assert.That(System.IO.File.ReadAllText(Owned(temp)), Is.EqualTo("leftover"));
        Assert.That(System.IO.File.ReadAllText(Path.Combine(Owned("unrelated"), "sentinel")), Is.EqualTo("unread"));
    }
    [TestCase(Heap)]
    [TestCase(Tree)]
    public void MissingRegisteredFilesAreReportedWithoutRecreation(string name)
    {
        Seed(); System.IO.File.Delete(Owned(name)); var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.Complete, Is.True); Assert.That(File(report, name).PathKind, Is.EqualTo("missing"));
        Assert.That(report.Issues.Any(issue => issue.Code == "missing-registered-file" && issue.File == name), Is.True); Unchanged(before);
    }
    [TestCase("catalog.dat", Heap)]
    [TestCase("indexes.dat", Tree)]
    public void LostCatalogPreservesOwnershipAndIdHistoryUncertainty(string catalog, string data)
    {
        Seed(); System.IO.File.Delete(Owned(catalog)); var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(File(report, data).Ownership, Is.EqualTo("unknown")); Assert.That(report.Issues.Any(issue => issue.Code == "missing-catalog"), Is.True);
        Assert.That((catalog == "catalog.dat" ? report.TablesCatalog : report.IndexesCatalog).HighWaterId, Is.Null); Unchanged(before);
    }
    [TestCase("catalog.dat")]
    [TestCase("indexes.dat")]
    public void CorruptCatalogDoesNotPreventIndependentCatalogInspectionOrCertifyOrphans(string catalog)
    {
        Seed(); using (var stream = System.IO.File.OpenWrite(Owned(catalog))) stream.WriteByte(0);
        var before = Snapshot(); var report = _connection.AuditOwnership(); Assert.That(report.Complete, Is.False);
        Assert.That((catalog == "catalog.dat" ? report.TablesCatalog : report.IndexesCatalog).HighWaterId, Is.Null);
        Assert.That((catalog == "catalog.dat" ? report.IndexesCatalog : report.TablesCatalog).Status, Is.EqualTo("complete"));
        Assert.That(File(report, catalog == "catalog.dat" ? Heap : Tree).Ownership, Is.EqualTo("unknown")); Unchanged(before);
    }
    [TestCase("empty")]
    [TestCase("misaligned")]
    [TestCase("version")]
    [TestCase("negative-v1")]
    public void InvalidCatalogShapesReturnFindingsWithoutWrites(string kind)
    {
        Seed();
        if (kind == "empty") System.IO.File.WriteAllBytes(Owned("catalog.dat"), []);
        if (kind == "misaligned") System.IO.File.WriteAllBytes(Owned("catalog.dat"), [1]);
        if (kind == "version") Rewrite("catalog.dat", 0, values => [values[0], new CurioValue.Int64(999)]);
        if (kind == "negative-v1") Rewrite("catalog.dat", 1, values => { values[0] = new CurioValue.Int64(-1); return values; });
        var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.TablesCatalog.Status, Is.EqualTo("invalid")); Assert.That(report.Complete, Is.False); Unchanged(before);
    }
    [TestCase(2, 99)]
    [TestCase(3, 63)]
    public void LiveIndexReferencesAreValidatedWithoutOpeningTableHeaps(int field, long value)
    {
        Seed(); Rewrite("indexes.dat", 1, values => { values[field] = new CurioValue.Int64(value); return values; });
        var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.Issues.Any(issue => issue.Code == "invalid-index-reference"), Is.True); Unchanged(before);
    }
    [Test]
    public void HeapTreeAndMarkerContentsAreNeverReadAndNoFullIntegrityClaimIsMade()
    {
        Seed(); using (var stream = System.IO.File.OpenWrite(Owned(Heap))) stream.WriteByte(0);
        using (var stream = System.IO.File.OpenWrite(Owned(Tree))) stream.WriteByte(0);
        var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.Complete, Is.True); Assert.That(report.HasFindings, Is.False); Assert.That(report.FullIntegrityChecked, Is.False); Unchanged(before);
    }
    [TestCase("catalog.dat")]
    [TestCase("indexes.dat")]
    [TestCase(Heap)]
    [TestCase(Tree)]
    [TestCase("table-00000001.index-dirty")]
    public void OwnedSymlinksAreNotFollowedAndExternalBytesRemainUntouched(string name)
    {
        Seed(); var external = Path.Combine(PhysicalTemp(), Guid.NewGuid().ToString("N")); System.IO.File.WriteAllText(external, "external sentinel");
        try
        {
            if (System.IO.File.Exists(Owned(name))) System.IO.File.Move(Owned(name), Owned(name + ".saved"));
            System.IO.File.CreateSymbolicLink(Owned(name), external); var before = Snapshot(); var report = _connection.AuditOwnership();
            Assert.That(File(report, name).PathKind, Is.EqualTo("symlink")); Assert.That(File(report, name).Length, Is.Null);
            Assert.That(report.Issues.Any(issue => issue.Code == "unsafe-owned-path" && issue.File == name), Is.True); Unchanged(before);
            Assert.That(System.IO.File.ReadAllText(external), Is.EqualTo("external sentinel"));
        }
        finally { System.IO.File.Delete(external); }
    }
    [Test]
    public void OwnedDirectoriesAreClassifiedNotTraversed()
    {
        Seed(); System.IO.File.Move(Owned(Heap), Owned("saved")); Directory.CreateDirectory(Owned(Heap));
        System.IO.File.WriteAllText(Path.Combine(Owned(Heap), "sentinel"), "unread"); var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(File(report, Heap).PathKind, Is.EqualTo("directory")); Unchanged(before);
    }
    [Test]
    public void ExactInclusiveWorkLimitsSucceedAndOverflowNeverCertifiesUnseenAbsence()
    {
        Seed(); var exact = new CurioAuditBudget(5, 2, 2); var before = Snapshot();
        Assert.That(_connection.AuditOwnership(exact).Complete, Is.True);
        var entries = _connection.AuditOwnership(exact with { MaxFiles = 4 }); Assert.That(entries.Complete, Is.False);
        Assert.That(entries.Issues.Any(issue => issue.Code == "missing-registered-file"), Is.False);
        var pages = _connection.AuditOwnership(exact with { MaxCatalogPages = 1 }); Assert.That(pages.Complete, Is.False);
        Assert.That(pages.IndexesCatalog.HighWaterId, Is.Null); Assert.That(File(pages, Tree).Ownership, Is.EqualTo("unknown"));
        var definitions = _connection.AuditOwnership(exact with { MaxDefinitions = 1 }); Assert.That(definitions.Complete, Is.False);
        Assert.That(definitions.IndexesCatalog.HighWaterId, Is.Null); Assert.That(File(definitions, Tree).Ownership, Is.EqualTo("unknown")); Unchanged(before);
    }
    [Test]
    public void ActiveReadCursorRejectsAuditWithoutChangingCacheOrCallerScope()
    {
        var table = Seed(); using var rows = table.EnumerateRows().GetEnumerator(); Assert.That(rows.MoveNext(), Is.True);
        var stats = _connection.BufferPool.Stats; Assert.Throws<CurioException>(() => _connection.AuditOwnership()); Assert.That(_connection.BufferPool.Stats, Is.EqualTo(stats));
        rows.Dispose(); Assert.That(_connection.AuditOwnership().HasFindings, Is.False);
    }
    sealed class Source(string path) : ICurioPageSource
    {
        public int Writes { get; private set; }
        public int FailFrom { get; set; } = int.MaxValue;
        public string Identity => path;
        public Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
        { using var file = CurioFile.Open(path); return Task.FromResult(file.Read(page)); }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default)
        {
            if (++Writes >= FailFrom) throw new IOException("controlled metadata failure");
            using var file = CurioFile.Open(path); file.Write(page); file.Flush(); return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [TestCase(false)]
    [TestCase(true)]
    public void PinnedAndDirtyFramesAreNeverFlushedOrDiscardedByInspection(bool dirty)
    {
        Seed(); var source = new Source(Owned(Heap)); var lease = _connection.BufferPool.Pin(source, 0);
        if (dirty) { lease.MarkDirty(); lease.Dispose(); }
        var before = Snapshot(); var stats = _connection.BufferPool.Stats;
        try
        {
            Assert.Throws<CurioException>(() => _connection.AuditOwnership()); Assert.That(_connection.BufferPool.Stats, Is.EqualTo(stats));
            Assert.That(source.Writes, Is.Zero); Unchanged(before);
        }
        finally { if (!dirty) lease.Dispose(); _connection.Flush(); }
    }
    [Test]
    public void ActualFailedDropIsInspectableOnlyAfterExplicitDirtyReconciliationAndNeverClearsQuarantine()
    {
        Seed(); Reopen(64); _connection.BufferPool.Clear(); var source = new Source(Owned("catalog.dat")) { FailFrom = 2 };
        using (_connection.BufferPool.Pin(source, 0)) { }
        try
        {
            Assert.Throws<CurioDropTableException>(() => _connection.Catalog.DropTable("people"));
            var writes = source.Writes; Assert.Throws<CurioException>(() => _connection.AuditOwnership()); Assert.That(source.Writes, Is.EqualTo(writes));
            source.FailFrom = int.MaxValue; _connection.Flush(); var before = Snapshot(); var report = _connection.AuditOwnership();
            Assert.That(report.QuarantinedTableIds, Is.EqualTo(new uint[] { 1 })); Assert.That(File(report, Heap).Ownership, Is.EqualTo("retired"));
            Assert.That(File(report, Tree).Ownership, Is.EqualTo("retired")); Unchanged(before);
            Assert.Throws<CurioException>(() => _connection.OpenTable("people"));
        }
        finally { source.FailFrom = int.MaxValue; _connection.Flush(); }
    }
    [Test]
    public void ManyCatalogPagesAndMixedVersionsRetainHistoryWithoutUsingTheOneFrameCache()
    {
        Seed(); for (var i = 0; i < 70; i++) _connection.Catalog.CreateTable(new CurioTableSchema("t" + i, new CurioColumn("id", CurioColumnType.Int64)));
        _connection.Catalog.DropTable("t69"); var stats = _connection.BufferPool.Stats; var report = _connection.AuditOwnership();
        Assert.That(report.TablesCatalog.Version, Is.EqualTo(2)); Assert.That(report.IndexesCatalog.Version, Is.EqualTo(1));
        Assert.That(report.TablesCatalog.HighWaterId, Is.EqualTo(71)); Assert.That(report.Tables.Count, Is.EqualTo(71)); Assert.That(report.CatalogPagesRead, Is.GreaterThanOrEqualTo(2));
        Assert.That(_connection.BufferPool.Stats, Is.EqualTo(stats));
    }
    [Test]
    public void PartialDuplicateMetadataRetainsObservationsButNeverCertifiesHighWaterOrOwnership()
    {
        Seed(); _connection.Catalog.CreateTable(new CurioTableSchema("other", new CurioColumn("id", CurioColumnType.Int64)));
        Rewrite("catalog.dat", 2, values => { values[0] = new CurioValue.Int64(1); return values; });
        var before = Snapshot(); var report = _connection.AuditOwnership();
        Assert.That(report.Tables.Count, Is.EqualTo(1)); Assert.That(report.TablesCatalog.Status, Is.EqualTo("invalid"));
        Assert.That(report.TablesCatalog.HighWaterId, Is.Null); Assert.That(File(report, Heap).Ownership, Is.EqualTo("unknown")); Unchanged(before);
    }
    [Test]
    public void NoncanonicalOwnedNamesAreWarningsWithoutOpeningTheirEntries()
    {
        System.IO.File.CreateSymbolicLink(Owned("TABLE-00000001.DAT"), "/no/such/target");
        var report = _connection.AuditOwnership(); Assert.That(report.HasFindings, Is.True);
        Assert.That(File(report, "TABLE-00000001.DAT").PathKind, Is.EqualTo("not-inspected"));
        Assert.That(report.Issues.Single().Code, Is.EqualTo("noncanonical-owned-name"));
    }
    [Test]
    public void BudgetAndDisposedConnectionRejectionsDoNotBootstrapOrRead()
    {
        var before = Snapshot();
        Assert.Throws<ArgumentOutOfRangeException>(() => _connection.AuditOwnership(new(MaxFiles: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => _connection.AuditOwnership(new(MaxCatalogPages: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => _connection.AuditOwnership(new(MaxDefinitions: 0)));
        Unchanged(before); _connection.Dispose(); Assert.Throws<ObjectDisposedException>(() => _connection.AuditOwnership());
    }
    [Test]
    public void ExistingDirectoryPrimaryAndAncestorLinkRulesNeverBootstrapOrTraverseAliases()
    {
        var absent = Owned("absent"); Assert.Throws<DirectoryNotFoundException>(() => CurioOwnershipAudit.Inspect(absent)); Assert.That(Directory.Exists(absent), Is.False);
        var empty = Owned("empty"); Directory.CreateDirectory(empty); Assert.Throws<CurioException>(() => CurioOwnershipAudit.Inspect(empty)); Assert.That(Directory.GetFileSystemEntries(empty), Is.Empty);
        var alias = Owned("alias"); Directory.CreateSymbolicLink(alias, empty); Assert.Throws<CurioException>(() => CurioOwnershipAudit.Inspect(alias));
        Directory.CreateDirectory(Path.Combine(empty, "nested")); Assert.Throws<CurioException>(() => CurioOwnershipAudit.Inspect(Path.Combine(alias, "nested")));
        _connection.Dispose(); System.IO.File.Move(Owned("primary.dat"), Owned("saved-primary")); System.IO.File.CreateSymbolicLink(Owned("primary.dat"), Owned("saved-primary"));
        Assert.Throws<CurioException>(() => CurioOwnershipAudit.Inspect(_path));
    }
    [TestCase("--max-files 0")]
    [TestCase("--max-pages -1")]
    [TestCase("--max-definitions 2147483648")]
    [TestCase("--max-files 1 --max-files 2")]
    [TestCase("--max-files")]
    [TestCase("--repair")]
    public void CliUsageFailuresNeverCreateStorage(string options)
    {
        var absent = Owned("absent"); var result = Cli([absent, "audit", .. options.Split(' ')]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(absent), Is.False);
    }
    [Test]
    public void CliReportsFindingsAndIncompleteAsJsonAndUsesExistingReadOnlyOwnership()
    {
        Seed(); var locked = Cli(_path, "audit"); Assert.That(locked.Code, Is.EqualTo(1)); Assert.That(locked.Output, Is.Empty);
        _connection.Dispose(); var before = Snapshot(); var good = Cli(_path, "audit"); Assert.That(good.Code, Is.Zero, good.Error);
        using var json = JsonDocument.Parse(good.Output); Assert.That(json.RootElement.GetProperty("complete").GetBoolean(), Is.True); Unchanged(before);
        System.IO.File.Delete(Owned(Heap)); before = Snapshot(); var bad = Cli(_path, "audit"); Assert.That(bad.Code, Is.EqualTo(1)); Assert.That(bad.Error, Is.Empty);
        using var findings = JsonDocument.Parse(bad.Output); Assert.That(findings.RootElement.GetProperty("hasFindings").GetBoolean(), Is.True); Unchanged(before);
        var limited = Cli(_path, "audit", "--max-pages", "1"); Assert.That(limited.Code, Is.EqualTo(1));
        var absent = Owned("absent"); Assert.That(Cli(absent, "audit").Code, Is.EqualTo(1)); Assert.That(Directory.Exists(absent), Is.False);
    }
}
