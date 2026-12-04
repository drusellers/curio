using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlDropTableTests
{
    string _path = "";
    CurioConnection _connection = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Owned(string name) => Path.Combine(_path, name);
    const string Heap = "table-00000001.dat", Tree = "index-00000001.dat", Marker = "table-00000001.index-dirty";
    static SqlStatement Parse(string sql)
    {
        var parsed = SqlParser.Parse(sql); Assert.That(parsed.Success, Is.True, parsed.Error?.ToString()); return parsed.Value;
    }
    SqlDropTableCommand Bind(string sql) => SqlDropTableBinder.Bind(_connection, Parse(sql));
    CurioTable Create(string name = "people") => _connection.Catalog.CreateTable(new CurioTableSchema(name,
        new CurioColumn("id", CurioColumnType.Int64), new CurioColumn("name", CurioColumnType.Text, true)));
    static CurioRecord Row(long id = 1) => new(new CurioValue.Int64(id), new CurioValue.Text("Ada"));
    CurioTable Seed(bool index = true)
    {
        var table = Create(); table.Insert(Row());
        if (index) _connection.Indexes.Create("ids", table.Definition.Id, "id");
        return table;
    }
    Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").ToDictionary(path => path, File.ReadAllBytes);
    void Unchanged(Dictionary<string, byte[]> before)
    {
        Assert.That(Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var pair in before) Assert.That(File.ReadAllBytes(pair.Key), Is.EqualTo(pair.Value));
        Assert.That(new FileInfo(Owned("primary.dat")).Length, Is.Zero);
    }
    static (int Code, string Output, string Error) Cli(params string[] args)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(args, output, error); return (code, output.ToString(), error.ToString());
    }
    [SetUp]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-drop-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(Connection, bufferPages: 1);
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Reopen(int frames = 1) { _connection.Dispose(); _connection = CurioConnection.Open(Connection, frames); }
    static long Version(string file)
    {
        using var source = CurioFile.Open(file);
        return ((CurioValue.Int64)CurioRecordCodec.Decode(source.Read(0).ReadSlot(0).Span).Values[1]).Value;
    }

    [Test]
    public void DropRetiresOwnedObjectsOnlyPreservesOtherTablesAndNeverReusesTableOrIndexIds()
    {
        Seed(); File.WriteAllText(Owned(Marker), "dirty indexes can be dropped without rebuilding");
        var other = Create("other"); var otherId = other.Insert(Row(2)); var otherIndex = _connection.Indexes.Create("other_ids", other.Definition.Id, "id");
        File.WriteAllText(Owned("unregistered.txt"), "preserve"); File.WriteAllText(Owned("index-build-abandoned.tmp"), "preserve");
        var preserved = new[] { "table-00000002.dat", "index-00000002.dat", "unregistered.txt", "index-build-abandoned.tmp" }.ToDictionary(name => name, name => File.ReadAllBytes(Owned(name)));
        var command = Bind("DROP TABLE PEOPLE"); var before = Snapshot();
        Assert.That(command.Explain().Kind, Is.EqualTo("DropTable")); Assert.That(command.Explain().Transactional, Is.False);
        Assert.That(command.Explain().Target!.Files, Is.EqualTo(new[] { Tree, Heap, Marker })); Unchanged(before);
        var result = command.Execute(); Assert.That(result.Dropped, Is.True); Assert.That(result.Table!.Id, Is.EqualTo(1));
        Assert.That(result.DeletedFiles, Is.EqualTo(new[] { Tree, Heap, Marker }));
        foreach (var file in result.DeletedFiles) Assert.That(File.Exists(Owned(file)), Is.False);
        foreach (var pair in preserved) Assert.That(File.ReadAllBytes(Owned(pair.Key)), Is.EqualTo(pair.Value));
        Assert.That(other.Read(otherId).Values, Is.EqualTo(Row(2).Values)); Assert.That(otherIndex.Find(new CurioValue.Int64(2)).Single().Id, Is.EqualTo(otherId));
        Assert.That(Version(Owned("catalog.dat")), Is.EqualTo(2)); Assert.That(Version(Owned("indexes.dat")), Is.EqualTo(2));
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.Throws<NotSupportedException>(() => ((IList<string>)result.DeletedFiles)[0] = "other");
        Reopen(); Assert.That(_connection.Catalog.ListTables().Single().Schema.Name, Is.EqualTo("other"));
        var replacement = Create(); Assert.That(replacement.Definition.Id, Is.EqualTo(3)); replacement.Insert(Row(3));
        Assert.That(_connection.Indexes.Create("ids", replacement.Definition.Id, "id").Definition.Id, Is.EqualTo(3));
        _connection.Dispose(); Assert.That(command.Explain().Target!.Table.Id, Is.EqualTo(1));
    }
    [Test]
    public void DroppingHighestAndLastIdsRetainsHighWaterAcrossReopenAndEmptyCatalogs()
    {
        Seed(); Bind("DROP TABLE people").Execute(); Reopen();
        Assert.That(_connection.Catalog.ListTables(), Is.Empty); Assert.That(_connection.Indexes.List(), Is.Empty);
        var replacement = Seed(); Assert.That(replacement.Definition.Id, Is.EqualTo(2)); Assert.That(_connection.Indexes.Open("ids").Definition.Id, Is.EqualTo(2));
        Bind("DROP TABLE people").Execute(); Reopen(); Assert.That(Create().Definition.Id, Is.EqualTo(3));
    }
    [Test]
    public void StaleTableIndexQueryAndBoundDmlCommandsCannotReadOrWriteReplacement()
    {
        var table = Seed(); var id = table.Scan().Single().Id; var index = _connection.Indexes.Open("ids");
        var select = SqlSelectBinder.Bind(_connection, Parse("SELECT * FROM people LIMIT 0"));
        var query = CurioQuery.IndexScan(table, index).Limit(0);
        var insert = SqlInsertBinder.Bind(_connection, Parse("INSERT INTO people VALUES (2,'Bob')"));
        var update = SqlUpdateBinder.Bind(_connection, Parse("UPDATE people SET id=3"));
        var delete = SqlDeleteBinder.Bind(_connection, Parse("DELETE FROM people"));
        var pendingRows = table.EnumerateRows(); var pendingIndex = index.EnumerateRange();
        Bind("DROP TABLE people").Execute(); var replacement = Seed(); var before = Snapshot();
        Assert.Throws<CurioException>(() => table.Read(id)); Assert.Throws<CurioException>(() => table.Insert(Row()));
        Assert.Throws<CurioException>(() => table.Scan()); Assert.Throws<CurioException>(() => table.ReadPage(0));
        Assert.Throws<CurioException>(() => pendingRows.ToArray()); Assert.Throws<CurioException>(() => pendingIndex.ToArray());
        Assert.Throws<CurioException>(() => index.Info()); Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(1)));
        Assert.Throws<CurioException>(() => select.Execute().ToArray()); Assert.Throws<CurioException>(() => query.Execute().ToArray());
        Assert.Throws<SqlInsertException>(() => insert.Execute()); Assert.Throws<SqlUpdateException>(() => update.Execute()); Assert.Throws<SqlDeleteException>(() => delete.Execute());
        Assert.Throws<CurioException>(() => replacement.Read(id)); Unchanged(before);
        Assert.That(select.Explain().Kind, Is.EqualTo("Limit")); Assert.That(table.Schema.Name, Is.EqualTo("people"));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void BoundDropNeverSubstitutesNewSameNameIdentity(bool originallyAbsent)
    {
        if (!originallyAbsent) Seed();
        var command = Bind("DROP TABLE IF EXISTS people");
        if (!originallyAbsent) Bind("DROP TABLE people").Execute();
        Seed(); var before = Snapshot(); var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False);
        Assert.That(error.Message, Does.Contain("identity changed")); Unchanged(before); Assert.Throws<InvalidOperationException>(() => command.Execute());
    }
    [Test]
    public void MissingIfExistsIsNonCreatingSingleUseNoOpAndNotAnOrphanCleanupApi()
    {
        var before = Snapshot(); var command = Bind("DROP TABLE IF EXISTS absent"); Assert.That(command.Explain().Target, Is.Null);
        Assert.That(command.Execute().Dropped, Is.False); Unchanged(before); Assert.That(File.Exists(Owned("catalog.dat")), Is.False);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        var sql = "DROP TABLE absent"; var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.IndexOf("absent", StringComparison.Ordinal), 6))); Unchanged(before);
        Seed(); var pending = Bind("DROP TABLE IF EXISTS people"); Bind("DROP TABLE people").Execute();
        Assert.That(pending.Execute().Dropped, Is.False);
        File.WriteAllText(Owned(Heap), "orphan that must not be deleted"); before = Snapshot();
        Assert.That(Bind("DROP TABLE IF EXISTS people").Execute().Dropped, Is.False); Unchanged(before);
    }
    [Test]
    public void ExplainAndDropDoNotDecodeCorruptHeapOrTreeRows()
    {
        Seed(); Reopen();
        using (var file = File.OpenWrite(Owned(Heap))) file.WriteByte(0);
        using (var file = File.OpenWrite(Owned(Tree))) file.WriteByte(0);
        var before = Snapshot(); var command = Bind("DROP TABLE people"); Unchanged(before);
        Assert.That(command.Execute().Dropped, Is.True); Assert.That(File.Exists(Owned(Heap)), Is.False);
    }
    [TestCase(Heap)]
    [TestCase(Tree)]
    [TestCase("catalog.dat")]
    [TestCase("indexes.dat")]
    public void MissingOwnedFilesAreNeverSilentlyRecreatedOrIgnoredByIfExists(string file)
    {
        Seed(); var command = Bind("DROP TABLE IF EXISTS people"); _connection.BufferPool.Clear(); File.Delete(Owned(file));
        var before = Snapshot(); var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False); Unchanged(before);
    }
    [TestCase(Heap)]
    [TestCase(Tree)]
    [TestCase(Marker)]
    [TestCase("catalog.dat")]
    [TestCase("indexes.dat")]
    public void DirectorySubstitutionFailsBeforeMetadataOrFileChanges(string file)
    {
        Seed(); _connection.BufferPool.Clear();
        if (File.Exists(Owned(file))) File.Move(Owned(file), Owned(file + ".saved"));
        Directory.CreateDirectory(Owned(file)); var before = Snapshot();
        Assert.Throws<SqlBindingException>(() => Bind("DROP TABLE people")); Unchanged(before); Assert.That(Directory.Exists(Owned(file)), Is.True);
    }
    [TestCase(Heap)]
    [TestCase(Tree)]
    [TestCase(Marker)]
    [TestCase("catalog.dat")]
    [TestCase("indexes.dat")]
    public void SymlinkSubstitutionNeverWritesOrDeletesExternalTarget(string file)
    {
        Seed(); _connection.BufferPool.Clear(); var external = Path.GetTempFileName();
        try
        {
            if (File.Exists(Owned(file))) File.Move(Owned(file), Owned(file + ".saved"));
            File.WriteAllText(external, "external sentinel"); File.CreateSymbolicLink(Owned(file), external); var before = Snapshot();
            Assert.Throws<SqlBindingException>(() => Bind("DROP TABLE people")); Unchanged(before);
            Assert.That(File.ReadAllText(external), Is.EqualTo("external sentinel")); Assert.That(new FileInfo(Owned(file)).LinkTarget, Is.Not.Null);
        }
        finally { File.Delete(external); }
    }
    [Test]
    public void ActiveReadBlocksBindAndExecuteWithoutQuarantiningTarget()
    {
        var table = Seed(); var command = Bind("DROP TABLE people"); var before = Snapshot();
        using (var cursor = CurioQuery.TableScan(table).Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True); Assert.Throws<SqlBindingException>(() => Bind("DROP TABLE people"));
            var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False); Unchanged(before);
        }
        table.Insert(Row(2)); Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(Bind("DROP TABLE people").Execute().Dropped, Is.True);
    }
    sealed class FileSource(string path) : ICurioPageSource
    {
        public int Writes { get; private set; }
        public int FailFrom { get; set; } = int.MaxValue;
        public Action<int>? AfterWrite { get; set; }
        public string Identity => path;
        public Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
        { using var file = CurioFile.Open(path); return Task.FromResult(file.Read(page)); }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default)
        {
            if (++Writes >= FailFrom) throw new IOException("injected DROP metadata write failure");
            using (var file = CurioFile.Open(path)) { file.Write(page); file.Flush(); }
            AfterWrite?.Invoke(Writes); return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [TestCase(false)]
    [TestCase(true)]
    public void PinnedOrDirtyCacheRejectsDropWithoutFlushingOrDiscardingFrames(bool dirty)
    {
        Seed(false); var command = Bind("DROP TABLE people"); var source = new FileSource(Owned(Heap));
        var lease = _connection.BufferPool.Pin(source, 0);
        if (dirty) { lease.MarkDirty(); lease.Dispose(); }
        var before = Snapshot();
        try
        {
            var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!;
            Assert.That(error.DatabaseMayHaveChanged, Is.False); Assert.That(error.Phase, Is.EqualTo("preflight"));
            Assert.Throws<SqlBindingException>(() => Bind("DROP TABLE people")); Unchanged(before); Assert.That(source.Writes, Is.Zero);
        }
        finally { if (!dirty) lease.Dispose(); _connection.Flush(); }
        Assert.That(Bind("DROP TABLE people").Execute().Dropped, Is.True);
    }
    [TestCase("catalog.dat", "table-metadata")]
    [TestCase("indexes.dat", "index-metadata")]
    public void MetadataFailureStopsUnlinksQuarantinesHandlesAndMayPublishRetirementOnLaterFlush(string file, string phase)
    {
        var table = Seed(); Reopen(64); table = _connection.OpenTable("people");
        var command = Bind("DROP TABLE people"); _connection.BufferPool.Clear(); var source = new FileSource(Owned(file)) { FailFrom = 2 };
        using (_connection.BufferPool.Pin(source, 0)) { }
        try
        {
            var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo(phase)); Assert.That(error.DatabaseMayHaveChanged, Is.True); Assert.That(error.TableId, Is.EqualTo(1));
            Assert.That(error.DeletedFiles, Is.Empty); Assert.That(error.FailedFile, Is.EqualTo(file)); Assert.That(File.Exists(Owned(Heap)), Is.True);
            Assert.That(File.Exists(Owned(Tree)), Is.True); Assert.That(_connection.BufferPool.Stats.DirtyFrames, Is.EqualTo(1));
            Assert.Throws<CurioException>(() => table.Scan()); Assert.Throws<InvalidOperationException>(() => command.Execute());
            source.FailFrom = int.MaxValue; _connection.Flush(); Reopen();
            if (file == "catalog.dat") Assert.That(_connection.Catalog.ListTables(), Is.Empty);
            else Assert.That(_connection.Catalog.ListTables().Count, Is.EqualTo(1));
            Assert.That(_connection.Indexes.List(), Is.Empty);
            Assert.That(File.Exists(Owned(Heap)), Is.True); Assert.That(File.Exists(Owned(Tree)), Is.True);
        }
        finally { source.FailFrom = int.MaxValue; _connection.Flush(); }
    }
    [Test]
    public void LaterUnlinkFailureReportsDeletedFilePrefixLeavesTailAndDoesNotAutoCleanOrResurrectFiles()
    {
        var table = Seed(); _connection.Indexes.Create("names", 1, "name"); File.WriteAllText(Owned(Marker), "dirty");
        Reopen(64); table = _connection.OpenTable("people");
        var command = Bind("DROP TABLE people"); _connection.BufferPool.Clear(); var source = new FileSource(Owned("catalog.dat"));
        using (_connection.BufferPool.Pin(source, 0)) { }
        source.AfterWrite = count =>
        {
            if (count != 2) return;
            File.Move(Owned("index-00000002.dat"), Owned("index-00000002.saved")); Directory.CreateDirectory(Owned("index-00000002.dat"));
        };
        var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("unlink")); Assert.That(error.DeletedFiles, Is.EqualTo(new[] { Tree }));
        Assert.That(error.FailedFile, Is.EqualTo("index-00000002.dat")); Assert.That(error.DatabaseMayHaveChanged, Is.True);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)error.DeletedFiles)[0] = "other");
        Assert.That(File.Exists(Owned(Heap)), Is.True); Assert.That(File.Exists(Owned(Marker)), Is.True);
        Assert.That(_connection.Catalog.ListTables(), Is.Empty); Assert.That(_connection.Indexes.List(), Is.Empty); Assert.Throws<CurioException>(() => table.Scan());
        _connection.Flush(); Assert.That(File.Exists(Owned(Tree)), Is.False); Reopen();
        var before = Snapshot(); Assert.That(Bind("DROP TABLE IF EXISTS people").Execute().Dropped, Is.False); Unchanged(before);
    }
    [Test]
    public void RetirementSupportsMultipleCatalogPagesWithOneFrameAndNoSchemaGrowth()
    {
        for (var i = 0; i < 70; i++) Create("t" + i);
        var target = _connection.OpenTable("t69"); target.Insert(Row());
        var beforeSize = new FileInfo(Owned("catalog.dat")).Length;
        Assert.That(Bind("DROP TABLE t69").Execute().Dropped, Is.True);
        Assert.That(new FileInfo(Owned("catalog.dat")).Length, Is.EqualTo(beforeSize));
        Assert.That(_connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(1)); Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        Reopen(); Assert.That(_connection.Catalog.ListTables().Count, Is.EqualTo(69)); Assert.That(Create("t69").Definition.Id, Is.EqualTo(71));
    }
    [Test]
    public void RetiredNegativeIdsRequireVersionTwoAndUnknownVersionsFailClosed()
    {
        Seed(false); Bind("DROP TABLE people").Execute(); Reopen(); _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Owned("catalog.dat")))
        {
            var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("curio.catalog"), new CurioValue.Int64(1)))); file.Write(page); file.Flush();
        }
        Assert.Throws<CurioException>(() => _connection.Catalog.ListTables());
        _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Owned("catalog.dat")))
        {
            var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("curio.catalog"), new CurioValue.Int64(3)))); file.Write(page); file.Flush();
        }
        Assert.Throws<CurioException>(() => _connection.Catalog.ListTables());
    }
    [Test]
    public void IndexesAddedAfterBindAreRecollectedForTheSameTableIdentity()
    {
        Seed(); var command = Bind("DROP TABLE people");
        _connection.Indexes.Create("names", 1, "name");
        Assert.That(command.Explain().Target!.Indexes.Count, Is.EqualTo(1));
        var result = command.Execute(); Assert.That(result.DeletedFiles, Is.EqualTo(new[] { Tree, "index-00000002.dat", Heap }));
        Assert.That(_connection.Indexes.List(), Is.Empty);
    }
    [Test]
    public void ManyIndexDefinitionsRetireAcrossPagesWithOneFrameAndPreserveIndexHighWater()
    {
        var table = Seed(false);
        for (var i = 0; i < 110; i++) _connection.Indexes.Create("i" + i, table.Definition.Id, "id");
        var bytes = new FileInfo(Owned("indexes.dat")).Length; Assert.That(bytes, Is.GreaterThan(CurioPage.PageSize));
        Bind("DROP TABLE people").Execute(); Assert.That(new FileInfo(Owned("indexes.dat")).Length, Is.EqualTo(bytes));
        Reopen(); var replacement = Create(); replacement.Insert(Row());
        Assert.That(_connection.Indexes.Create("i0", replacement.Definition.Id, "id").Definition.Id, Is.EqualTo(111));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void RetiredMaximumTableIdIsNeverReallocatedOrWrapped()
    {
        Seed(false); _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Owned("catalog.dat")))
        {
            var page = file.Read(0); var fields = CurioRecordCodec.Decode(page.ReadSlot(1).Span).Values.ToArray();
            fields[0] = new CurioValue.Int64(uint.MaxValue);
            page.UpdateSlot(1, CurioRecordCodec.Encode(new CurioRecord(fields))); file.Write(page); file.Flush();
        }
        File.Move(Owned(Heap), Owned("table-ffffffff.dat")); Bind("DROP TABLE people").Execute(); Reopen();
        Assert.That(_connection.Catalog.ListTables(), Is.Empty); var before = Snapshot();
        Assert.Throws<CurioException>(() => Create()); Unchanged(before);
    }
    [Test]
    public void IndexVersionOneRejectsNegativeRetiredIds()
    {
        Seed(); Bind("DROP TABLE people").Execute(); Reopen(); _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Owned("indexes.dat")))
        {
            var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("curio.indexes"), new CurioValue.Int64(1))));
            file.Write(page); file.Flush();
        }
        Assert.Throws<CurioException>(() => _connection.Indexes.List());
    }
    [Test]
    public void WrongStatementsAndInvalidHandBuiltIdentifiersFailBeforeMutation()
    {
        Seed(); var before = Snapshot();
        Assert.Throws<SqlBindingException>(() => SqlDropTableBinder.Bind(_connection, Parse("DELETE FROM people")));
        var ast = (SqlDropTableStatement)Parse("DROP TABLE people");
        var error = Assert.Throws<SqlBindingException>(() => SqlDropTableBinder.Bind(_connection, ast with { Table = ast.Table with { Text = "../outside" } }))!;
        Assert.That(error.Span, Is.EqualTo(ast.Table.Span)); Unchanged(before);
    }
    [Test]
    public void ClosedConnectionConsumesCommandButDetachedExplainRemainsInspectable()
    {
        Seed(); var command = Bind("DROP TABLE people"); _connection.Dispose();
        var error = Assert.Throws<SqlDropTableException>(() => command.Execute())!; Assert.That(error.DatabaseMayHaveChanged, Is.False);
        Assert.That(error.InnerException, Is.TypeOf<ObjectDisposedException>()); Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(command.Explain().Target!.Table.Id, Is.EqualTo(1));
    }
    [Test]
    public void CliDropIsExplicitExplainDoesNotWriteAndIfExistsDoesNotBootstrap()
    {
        Seed(); _connection.Dispose(); var before = Snapshot();
        var explained = Cli(_path, "sql", "drop", "DROP TABLE people", "--explain"); Assert.That(explained.Code, Is.Zero, explained.Error); Unchanged(before);
        using var plan = JsonDocument.Parse(explained.Output); Assert.That(plan.RootElement.GetProperty("plan").GetProperty("kind").GetString(), Is.EqualTo("DropTable"));
        var dropped = Cli(_path, "sql", "drop", "DROP TABLE people"); Assert.That(dropped.Code, Is.Zero, dropped.Error);
        using var json = JsonDocument.Parse(dropped.Output); Assert.That(json.RootElement.GetProperty("dropped").GetBoolean(), Is.True);
        Assert.That(json.RootElement.GetProperty("deletedFiles").GetArrayLength(), Is.EqualTo(2));
        using var catalog = JsonDocument.Parse(Cli(_path, "catalog").Output);
        Assert.That(catalog.RootElement.GetProperty("catalogVersion").GetInt32(), Is.EqualTo(2));
        Assert.That(Cli(_path, "sql", "drop", "DROP TABLE people").Code, Is.EqualTo(1));
        Assert.That(Cli(_path, "sql", "drop", "DROP TABLE IF EXISTS people").Code, Is.Zero);
        var fresh = Path.Combine(_path, "fresh"); Assert.That(Cli(fresh, "sql", "drop", "DROP TABLE IF EXISTS people").Code, Is.Zero);
        Assert.That(Directory.GetFiles(fresh).Select(Path.GetFileName), Is.EqualTo(new[] { "primary.dat" }));
    }
    [TestCase("DROP TABLE people", "--all")]
    [TestCase("DROP TABLE people", "--explain --explain")]
    [TestCase("DROP TABLE people", "--param x int64:1")]
    [TestCase("DROP TABLE people CASCADE", "")]
    [TestCase("DROP TABLE people, other", "")]
    [TestCase("DROP TABLE people; DELETE FROM people", "")]
    [TestCase("CREATE TABLE people (id BIGINT)", "")]
    [TestCase("DELETE FROM people", "")]
    public void CliUsageErrorsNeverOpenStorage(string sql, string options)
    {
        var fresh = Path.Combine(_path, "never-open");
        var result = Cli([fresh, "sql", "drop", sql, .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(fresh), Is.False);
        Assert.That(Cli(fresh, "sql", "execute", "DROP TABLE people").Code, Is.EqualTo(2)); Assert.That(Directory.Exists(fresh), Is.False);
    }
}
