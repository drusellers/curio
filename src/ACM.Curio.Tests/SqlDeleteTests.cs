using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlDeleteTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _table = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Heap => Path.Combine(_path, "table-00000001.dat");
    string Index => Path.Combine(_path, "index-00000001.dat");
    string Marker => Path.Combine(_path, "table-00000001.index-dirty");
    static CurioRecord Row(long id, long? score, string? name) => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, name is null ? CurioValue.Null : new CurioValue.Text(name));
    static KeyValuePair<string, CurioValue> Param(string name, CurioValue value) => new(name, value);
    static SqlStatement Parse(string sql)
    {
        var parsed = SqlParser.Parse(sql); Assert.That(parsed.Success, Is.True, parsed.Error?.ToString()); return parsed.Value;
    }
    SqlDeleteCommand Bind(string sql, params KeyValuePair<string, CurioValue>[] parameters) => SqlDeleteBinder.Bind(_connection, Parse(sql), parameters);
    SqlDeleteCommand Budget(string sql, CurioQueryBudget budget) => SqlDeleteBinder.Bind(_connection, Parse(sql), budget: budget);
    static (int Code, string Output, string Error) Cli(params string[] args)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(args, output, error); return (code, output.ToString(), error.ToString());
    }
    Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").ToDictionary(path => path, File.ReadAllBytes);
    void Unchanged(Dictionary<string, byte[]> before)
    {
        Assert.That(Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var pair in before) Assert.That(File.ReadAllBytes(pair.Key), Is.EqualTo(pair.Value));
        Assert.That(new FileInfo(Path.Combine(_path, "primary.dat")).Length, Is.Zero);
    }
    [SetUp]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-delete-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(Connection, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text, true)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Reopen(int frames = 1)
    { _connection.Dispose(); _connection = CurioConnection.Open(Connection, frames); _table = _connection.OpenTable("people"); }
    CurioRecordId[] Seed() => new[] { _table.Insert(Row(1, 10, "Ada")), _table.Insert(Row(2, null, "Bob")),
        _table.Insert(Row(3, 10, "Ada")), _table.Insert(Row(4, -5, null)) };

    [Test]
    public void FilteredDeletePreservesSurvivorIdsAndReturnsImmutableDeletedIdsInCaptureOrder()
    {
        var ids = Seed(); var before = Snapshot(); var command = Bind("DELETE FROM PEOPLE WHERE people.score=10");
        Assert.That(command.Explain().Kind, Is.EqualTo("Delete"));
        Assert.That(command.Explain().Unfiltered, Is.False); Assert.That(command.Explain().Transactional, Is.False); Unchanged(before);
        var result = command.Execute();
        Assert.That(result.AffectedRows, Is.EqualTo(2)); Assert.That(result.RecordIds, Is.EqualTo(new[] { ids[0], ids[2] }));
        Assert.That(_table.Scan().Select(row => row.Id), Is.EqualTo(new[] { ids[1], ids[3] }));
        Assert.Throws<CurioException>(() => _table.Read(ids[0]));
        Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)result.RecordIds)[0] = default);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Reopen(); Assert.That(_table.Scan().Select(row => row.Id), Is.EqualTo(new[] { ids[1], ids[3] }));
        Assert.Throws<CurioException>(() => _table.Read(ids[2]));
        Assert.That(command.Explain().Table, Is.EqualTo("people"));
    }
    [Test]
    public void AllRowsBecomePersistentTombstonesWithoutDroppingPagesOrReusingSlotIds()
    {
        var ids = Seed(); var size = new FileInfo(Heap).Length; var command = Bind("DELETE FROM people");
        Assert.That(command.Explain().Unfiltered, Is.True); Assert.That(command.Execute().RecordIds, Is.EqualTo(ids));
        Assert.That(_table.Scan(), Is.Empty); Assert.That(new FileInfo(Heap).Length, Is.EqualTo(size));
        var page = _table.ReadPage(0); Assert.That(page.SlotMeta.Entries.All(entry => entry.IsDeleted), Is.True);
        Reopen(); foreach (var id in ids) Assert.Throws<CurioException>(() => _table.Read(id));
        var fresh = _table.Insert(Row(5, 5, "new")); Assert.That(fresh.Page, Is.Zero); Assert.That(fresh.Slot, Is.EqualTo(4));
        Assert.That(_table.Scan().Single().Id, Is.EqualTo(fresh));
    }
    [Test]
    public void IdOnlyCaptureBudgetIsIndependentOfLargePayloadsAndWorksAcrossPagesWithOneFrame()
    {
        var ids = Enumerable.Range(1, 3).Select(i => _table.Insert(Row(i, null, new string('x', 3000)))).ToArray();
        Assert.That(ids.Select(id => id.Page), Is.EqualTo(new uint[] { 0, 1, 2 }));
        var result = Budget("DELETE FROM people", new CurioQueryBudget(3, 3 * SqlDeleteCommand.AccountedBytesPerTarget)).Execute();
        Assert.That(result.RecordIds, Is.EqualTo(ids));
        Assert.That(_connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(1)); Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        Reopen(); Assert.That(_table.Scan(), Is.Empty); Assert.That(new FileInfo(Heap).Length, Is.EqualTo(3 * CurioPage.PageSize));
    }
    [Test]
    public void TargetSelectionIsAtExecutionAndDoesNotRetainStaleDeletedOrChangedRowsFromBinding()
    {
        var ids = Seed(); var parameters = new Dictionary<string, CurioValue> { ["minimum"] = new CurioValue.Int64(2) };
        var command = SqlDeleteBinder.Bind(_connection, Parse("DELETE FROM people WHERE id>=@MINIMUM"), parameters);
        parameters["minimum"] = new CurioValue.Int64(99); parameters.Clear();
        _table.Delete(ids[1]); _table.Update(ids[2], Row(0, 10, "changed since binding"));
        var added = _table.Insert(Row(5, 5, "new since binding"));
        Assert.That(command.Execute().RecordIds, Is.EqualTo(new[] { ids[3], added }));
        Assert.That(_table.Scan().Select(row => row.Id), Is.EqualTo(new[] { ids[0], ids[2] }));
    }
    [TestCase("score = NULL", 0)]
    [TestCase("NOT (score = NULL)", 0)]
    [TestCase("score IS NULL", 1)]
    [TestCase("score IS NOT NULL", 3)]
    [TestCase("score>=10 OR score IS NULL", 3)]
    [TestCase("NOT (score<0) AND name IS NOT NULL", 2)]
    [TestCase("FALSE", 0)]
    [TestCase("TRUE", 4)]
    public void PredicatesUseExistingThreeValuedLogicAndPreserveDuplicateMatches(string predicate, int expected)
    {
        Seed(); var before = Snapshot(); var result = Bind("DELETE FROM people WHERE " + predicate).Execute();
        Assert.That(result.AffectedRows, Is.EqualTo(expected)); Assert.That(_table.Scan().Count, Is.EqualTo(4 - expected));
        if (expected == 0) Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [TestCase("DELETE FROM missing", "missing", "Unknown table")]
    [TestCase("DELETE FROM people WHERE absent=1", "absent", "Unknown column")]
    [TestCase("DELETE FROM people WHERE FALSE AND name=1", "name=1", "same scalar type")]
    [TestCase("DELETE FROM people WHERE TRUE OR id=@absent", "@absent", "Missing parameter")]
    [TestCase("DELETE FROM people WHERE other.id=1", "other", "Unknown table qualifier")]
    [TestCase("DELETE FROM people WHERE id=9223372036854775808", "9223372036854775808", "int64 range")]
    [TestCase("DELETE FROM people WHERE id=-9223372036854775809", "-9223372036854775809", "int64 range")]
    public void StaticErrorsHaveExactSpansEvenForEmptyTablesAndShortCircuitedPredicates(string sql, string target, string message)
    {
        var before = Snapshot(); var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain(message));
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.LastIndexOf(target, StringComparison.Ordinal), target.Length))); Unchanged(before);
    }
    [Test]
    public void InvalidParametersWrongStatementsAndBudgetsFailWithoutRowsOrWrites()
    {
        var before = Snapshot();
        Assert.Throws<SqlBindingException>(() => Bind("DELETE FROM people", Param("unused", CurioValue.Null)));
        Assert.Throws<SqlBindingException>(() => Bind("DELETE FROM people", Param("x", CurioValue.Null), Param("X", CurioValue.Null)));
        Assert.Throws<SqlBindingException>(() => Bind("DELETE FROM people WHERE id=@x", Param("x", null!)));
        Assert.Throws<SqlBindingException>(() => Bind("DELETE FROM people WHERE id=@x", Param("x", new CurioValue.Text("1"))));
        Assert.Throws<SqlBindingException>(() => Bind("UPDATE people SET id=1"));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT id FROM people"));
        Assert.Throws<SqlBindingException>(() => Budget("DELETE FROM people WHERE FALSE", new CurioQueryBudget(0)));
        Assert.Throws<SqlBindingException>(() => Budget("DELETE FROM people WHERE FALSE", new CurioQueryBudget(MaxBytes: 0))); Unchanged(before);
    }
    [Test]
    public void TypedTemporalAndNullParametersUseSemanticComparisonAndTextIsNeverSql()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("events", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("local", CurioColumnType.DateTime), new CurioColumn("instant", CurioColumnType.DateTimeZ),
            new CurioColumn("elapsed", CurioColumnType.Duration), new CurioColumn("label", CurioColumnType.Text, true)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T00:00:00.0000001");
        var instant = CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45");
        var id = table.Insert(new CurioRecord(new CurioValue.Int64(long.MinValue), local, instant, new CurioValue.Duration(TimeSpan.FromTicks(-1)), new CurioValue.Text("Dru's 👋; DROP TABLE events; --")));
        table.Insert(new CurioRecord(new CurioValue.Int64(long.MaxValue), local, instant, new CurioValue.Duration(TimeSpan.Zero), CurioValue.Null));
        var result = Bind("DELETE FROM events WHERE id=@id AND local=@local AND instant=@instant AND elapsed<@zero AND label=@label",
            Param("id", new CurioValue.Int64(long.MinValue)), Param("local", local), Param("instant", CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00")),
            Param("zero", new CurioValue.Duration(TimeSpan.Zero)), Param("label", new CurioValue.Text("Dru's 👋; DROP TABLE events; --"))).Execute();
        Assert.That(result.RecordIds.Single(), Is.EqualTo(id));
        Assert.That(Bind("DELETE FROM events WHERE label=@nil", Param("nil", CurioValue.Null)).Execute().AffectedRows, Is.Zero);
        Assert.That(Bind("DELETE FROM events WHERE id=9223372036854775807 AND @nil IS NULL AND label IS NULL", Param("nil", CurioValue.Null)).Execute().AffectedRows, Is.EqualTo(1));
        Assert.That(table.Scan(), Is.Empty);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CaptureBudgetBoundsAreInclusiveAndOverflowLeavesAllRowsUntouched(bool bytes)
    {
        var ids = Seed(); var exact = bytes ? new CurioQueryBudget(MaxBytes: 4 * SqlDeleteCommand.AccountedBytesPerTarget) : new CurioQueryBudget(MaxRows: 4);
        var small = bytes ? exact with { MaxBytes = exact.MaxBytes - 1 } : exact with { MaxRows = 3 };
        var before = Snapshot(); var command = Budget("DELETE FROM people", small);
        var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("capture")); Assert.That(error.CompletedRows, Is.Zero);
        Assert.That(error.FailedRecordId, Is.EqualTo(ids[3])); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(Budget("DELETE FROM people", exact).Execute().AffectedRows, Is.EqualTo(4));
        _table.Insert(Row(5, 5, "scope released"));
    }
    [Test]
    public void EmptyTargetsAndExistingTombstonesDoNotWriteAndStillCheckOwnershipHealthAndLifetime()
    {
        var empty = Budget("DELETE FROM people", new CurioQueryBudget(1, 1)); var before = Snapshot();
        Assert.That(empty.Execute().AffectedRows, Is.Zero); Unchanged(before); Assert.Throws<InvalidOperationException>(() => empty.Execute());
        var ids = Seed(); _table.Delete(ids[0]); before = Snapshot();
        Assert.That(Bind("DELETE FROM people WHERE id=1").Execute().AffectedRows, Is.Zero); Unchanged(before);
        var index = _connection.Indexes.Create("ids", _table.Definition.Id, "id");
        File.WriteAllText(Marker, "simulated dirty index"); before = Snapshot();
        var error = Assert.Throws<SqlDeleteException>(() => Bind("DELETE FROM people WHERE FALSE").Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        _connection.Indexes.RebuildTable(_table.Definition.Id); Assert.That(index.Info().Entries, Is.EqualTo(3));
    }
    [Test]
    public void PublicBatchPreflightRejectsDuplicateForeignMissingAndDeletedIdsWithoutPublishing()
    {
        var ids = Seed(); var before = Snapshot();
        Assert.Throws<CurioException>(() => _table.ValidateDeletes(new[] { ids[0], ids[0] }));
        Assert.Throws<CurioException>(() => _table.ValidateDeletes(new[] { new CurioRecordId(ids[0].TableId + 1, 0, 0) }));
        Assert.Throws<CurioException>(() => _table.ValidateDeletes(new[] { new CurioRecordId(ids[0].TableId, 99, 0) }));
        Assert.Throws<CurioException>(() => _table.ValidateDeletes(new[] { ids[0], new CurioRecordId(ids[0].TableId, 0, 99) }));
        Unchanged(before);
        _table.Delete(ids[0]); before = Snapshot();
        Assert.Throws<CurioException>(() => _table.ValidateDeletes(new[] { ids[0] }));
        _table.ValidateDeletes(Array.Empty<CurioRecordId>()); Unchanged(before);
        _table.ValidateDeletes(new[] { ids[1], ids[2] }); Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.DirtyFrames, Is.Zero);
    }
    [Test]
    public void ActiveReadScopesRejectDeletesAfterCaptureWithoutLeakingTheCommandsOwnScope()
    {
        Seed(); var command = Bind("DELETE FROM people"); var before = Snapshot();
        using (var cursor = CurioQuery.TableScan(_table).Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.CompletedRows, Is.Zero); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        }
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(Bind("DELETE FROM people").Execute().AffectedRows, Is.EqualTo(4)); Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void ExplainAndBindingDoNotReadCorruptHeapButExecutionCannotDeleteAPrefixBeforeReadFailure()
    {
        _table.Insert(Row(1, 1, new string('x', 3000))); _table.Insert(Row(2, 2, new string('y', 3000))); _connection.Dispose();
        using (var stream = File.OpenWrite(Heap)) { stream.Position = CurioPage.PageSize; stream.WriteByte(0); }
        _connection = CurioConnection.Open(Connection, 1); _table = _connection.OpenTable("people");
        var before = Snapshot(); var command = Bind("DELETE FROM people"); Assert.That(command.Explain().Unfiltered, Is.True); Unchanged(before);
        var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("capture")); Assert.That(error.CompletedRows, Is.Zero);
        Assert.That(error.FailedRecordId, Is.Null); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _connection.Catalog.CreateTable(new CurioTableSchema("after_error", new CurioColumn("id", CurioColumnType.Int64)));
    }
    [Test]
    public void ClosedConnectionConsumesCommandButDetachedExplainRemainsAvailable()
    {
        var command = Bind("DELETE FROM people"); _connection.Dispose();
        var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
        Assert.That(error.InnerException, Is.TypeOf<ObjectDisposedException>()); Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
        Assert.Throws<InvalidOperationException>(() => command.Execute()); Assert.That(command.Explain().Kind, Is.EqualTo("Delete"));
    }
    [Test]
    public void IndexesAreMaintainedForDuplicateAndNullKeysIncludingIndexesCreatedAfterBinding()
    {
        var ids = Seed(); var command = Bind("DELETE FROM people WHERE score=10");
        var index = _connection.Indexes.Create("scores", _table.Definition.Id, "score");
        Assert.That(command.Execute().RecordIds, Is.EqualTo(new[] { ids[0], ids[2] }));
        Assert.That(index.Find(new CurioValue.Int64(10)), Is.Empty); Assert.That(index.Info().Entries, Is.EqualTo(1));
        Assert.That(Bind("DELETE FROM people").Execute().AffectedRows, Is.EqualTo(2));
        Assert.That(index.Info().Entries, Is.Zero); Assert.That(index.Range(), Is.Empty); Assert.That(File.Exists(Marker), Is.False);
        var id = _table.Insert(Row(5, 50, "after delete")); Assert.That(index.Find(new CurioValue.Int64(50)).Single().Id, Is.EqualTo(id));
    }
    [Test]
    public void IndexStateChangedAfterBindingIsRecheckedBeforeAnyDelete()
    {
        Seed(); _connection.Indexes.Create("ids", _table.Definition.Id, "id");
        var command = Bind("DELETE FROM people"); File.Delete(Index); _connection.BufferPool.Clear(); var before = Snapshot();
        var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.CompletedRows, Is.Zero); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        _connection.Indexes.RebuildTable(_table.Definition.Id);
    }
    [Test]
    public void PostHeapIndexFailureReportsKnownUncertainDeletedIdAndStopsBeforeTailTargets()
    {
        var ids = Seed(); var index = _connection.Indexes.Create("ids", _table.Definition.Id, "id"); var command = Bind("DELETE FROM people");
        var backup = Index + ".backup"; File.Move(Index, backup); Directory.CreateDirectory(Index);
        try
        {
            var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("delete")); Assert.That(error.CompletedRows, Is.Zero);
            Assert.That(error.FailedRecordId, Is.EqualTo(ids[0])); Assert.That(error.AttemptedRowMayHaveChanged, Is.True);
            Assert.Throws<CurioException>(() => _table.Read(ids[0])); Assert.That(_table.Read(ids[1]).Values, Is.EqualTo(Row(2, null, "Bob").Values));
            Assert.That(File.Exists(Marker), Is.True); Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(1)));
        }
        finally { Directory.Delete(Index); File.Move(backup, Index); _connection.Indexes.RebuildTable(_table.Definition.Id); }
        Assert.That(index.Find(new CurioValue.Int64(1)), Is.Empty); Assert.That(index.Find(new CurioValue.Int64(2)).Single().Id, Is.EqualTo(ids[1]));
    }
    sealed class FaultSource(string path) : ICurioPageSource
    {
        int _writes;
        public bool Fail { get; set; } = true;
        public string Identity => path;
        public Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
        { using var file = CurioFile.Open(path); return Task.FromResult(file.Read(page)); }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default)
        {
            if (++_writes >= 2 && Fail) throw new IOException("injected second DELETE heap write failure");
            using var file = CurioFile.Open(path); file.Write(page); file.Flush(); return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [Test]
    public void LaterWriteFailureReportsCompletedPrefixAndKnownUncertainTombstoneThatMayFlushLater()
    {
        Reopen(64); var ids = Seed(); _connection.BufferPool.Clear(); var source = new FaultSource(Heap);
        using (_connection.BufferPool.Pin(source, 0)) { }
        try
        {
            var command = Bind("DELETE FROM people"); var error = Assert.Throws<SqlDeleteException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("delete")); Assert.That(error.CompletedRecordIds, Is.EqualTo(new[] { ids[0] }));
            Assert.That(error.FailedRecordId, Is.EqualTo(ids[1])); Assert.That(error.AttemptedRowMayHaveChanged, Is.True);
            Assert.That(_connection.BufferPool.Stats.DirtyFrames, Is.EqualTo(1));
            Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)error.CompletedRecordIds)[0] = default);
            Assert.Throws<InvalidOperationException>(() => command.Execute());
            source.Fail = false; _connection.Flush();
            Assert.That(_table.Scan().Select(row => row.Id), Is.EqualTo(new[] { ids[2], ids[3] }));
            Assert.Throws<CurioException>(() => _table.Read(ids[1]));
        }
        finally { source.Fail = false; _connection.Flush(); }
    }
    [Test]
    public void CliDeleteIsExplicitFilteredParameterizedAndExplainDoesNotWrite()
    {
        Seed(); _connection.Dispose(); var before = Snapshot();
        var explain = Cli(_path, "sql", "delete", "DELETE FROM people", "--explain"); Assert.That(explain.Code, Is.Zero, explain.Error); Unchanged(before);
        using var plan = JsonDocument.Parse(explain.Output); Assert.That(plan.RootElement.GetProperty("plan").GetProperty("unfiltered").GetBoolean(), Is.True);
        Assert.That(Cli(_path, "sql", "delete", "DELETE FROM people").Code, Is.EqualTo(2)); Unchanged(before);
        var result = Cli(_path, "sql", "delete", "DELETE FROM people WHERE score=@score", "--param", "score", "int64:10", "--buffer-rows", "2", "--buffer-bytes", "176");
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output); Assert.That(json.RootElement.GetProperty("affectedRows").GetInt32(), Is.EqualTo(2));
        Assert.That(json.RootElement.GetProperty("recordIds").GetArrayLength(), Is.EqualTo(2));
        var remaining = Cli(_path, "sql", "delete", "DELETE FROM people", "--all"); Assert.That(remaining.Code, Is.Zero, remaining.Error);
        var unopened = Path.Combine(_path, "never-open");
        Assert.That(Cli(unopened, "sql", "execute", "DELETE FROM people").Code, Is.EqualTo(2));
        Assert.That(Cli(unopened, "sql", "insert", "DELETE FROM people").Code, Is.EqualTo(2));
        Assert.That(Cli(unopened, "sql", "update", "DELETE FROM people", "--all").Code, Is.EqualTo(2)); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [TestCase("DELETE FROM people", "")]
    [TestCase("DELETE FROM people WHERE TRUE", "--all")]
    [TestCase("DELETE FROM people", "--all --all")]
    [TestCase("DELETE FROM people", "--all --buffer-rows 0")]
    [TestCase("DELETE FROM people", "--all --buffer-bytes -1")]
    [TestCase("DELETE FROM people", "--all --buffer-rows 2147483648")]
    [TestCase("DELETE FROM people", "--all --buffer-bytes 9223372036854775808")]
    [TestCase("DELETE FROM people", "--all --buffer-rows 1 --buffer-rows 2")]
    [TestCase("DELETE FROM people WHERE id=@id", "--param id")]
    [TestCase("DELETE FROM people WHERE id=@id", "--param id int64:1 --param ID int64:2")]
    [TestCase("DELETE FROM people", "--all --param x int64:9223372036854775808")]
    [TestCase("UPDATE people SET id=1", "--all")]
    [TestCase("DELETE people", "--all")]
    public void CliUsageFailuresNeverOpenStorage(string sql, string options)
    {
        var unopened = Path.Combine(_path, "never-open");
        var result = Cli([unopened, "sql", "delete", sql, .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [Test]
    public void CliCaptureFailureReportsNoDeleteAndNoStaleFailedIdBeforeCleanup()
    {
        _table.Insert(Row(1, 1, new string('x', 3000))); _table.Insert(Row(2, 2, new string('y', 3000))); _connection.Dispose();
        using (var stream = File.OpenWrite(Heap)) { stream.Position = CurioPage.PageSize; stream.WriteByte(0); }
        var before = Snapshot(); var result = Cli(_path, "sql", "delete", "DELETE FROM people", "--all");
        Assert.That(result.Code, Is.EqualTo(1)); Assert.That(result.Output, Is.Empty); Unchanged(before);
        using var json = JsonDocument.Parse(result.Error); var error = json.RootElement.GetProperty("error");
        Assert.That(error.GetProperty("kind").GetString(), Is.EqualTo("deleteFailure")); Assert.That(error.GetProperty("phase").GetString(), Is.EqualTo("capture"));
        Assert.That(error.GetProperty("completedRows").GetInt32(), Is.Zero); Assert.That(error.GetProperty("failedRecordId").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(error.GetProperty("attemptedRowMayHaveChanged").GetBoolean(), Is.False);
    }
}
