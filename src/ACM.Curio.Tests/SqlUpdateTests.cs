using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlUpdateTests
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
    SqlUpdateCommand Bind(string sql, params KeyValuePair<string, CurioValue>[] parameters) => SqlUpdateBinder.Bind(_connection, Parse(sql), parameters);
    SqlUpdateCommand Budget(string sql, CurioQueryBudget budget) => SqlUpdateBinder.Bind(_connection, Parse(sql), budget: budget);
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
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-update-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(Connection, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text, true)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Reopen(int frames = 1)
    { _connection.Dispose(); _connection = CurioConnection.Open(Connection, frames); _table = _connection.OpenTable("people"); }
    void Seed()
    {
        _table.Insert(Row(1, 10, "Ada")); _table.Insert(Row(2, null, "Bob"));
        _table.Insert(Row(3, 20, "Dru")); _table.Insert(Row(4, -5, "Eve"));
    }
    [Test]
    public void AssignmentsAreSimultaneousAndRecordIdsAreStableAndPersisted()
    {
        Seed(); var ids = _table.Scan().Select(row => row.Id).ToArray(); var before = Snapshot();
        var command = Bind("UPDATE PEOPLE SET id=score, score=people.id WHERE score IS NOT NULL");
        Assert.That(command.Explain().Kind, Is.EqualTo("Update"));
        Assert.That(command.Explain().Unfiltered, Is.False); Unchanged(before);
        var result = command.Execute();
        Assert.That(result.AffectedRows, Is.EqualTo(3));
        Assert.That(result.RecordIds, Is.EqualTo(new[] { ids[0], ids[2], ids[3] }));
        Assert.That(_table.Read(ids[0]).Values, Is.EqualTo(Row(10, 1, "Ada").Values));
        Assert.That(_table.Read(ids[1]).Values, Is.EqualTo(Row(2, null, "Bob").Values));
        Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)result.RecordIds)[0] = default);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Reopen(); Assert.That(_table.Read(ids[2]).Values, Is.EqualTo(Row(20, 3, "Dru").Values));
        Assert.That(command.Explain().Table, Is.EqualTo("people"));
    }
    [Test]
    public void MultiPageUpdatesUseOneFramePreserveIdsAndPersistGrowingRecords()
    {
        var ids = Enumerable.Range(1, 3).Select(id => _table.Insert(Row(id, null, new string('x', 3000)))).ToArray();
        Assert.That(ids.Select(id => id.Page), Is.EqualTo(new uint[] { 0, 1, 2 }));
        var result = Bind("UPDATE people SET score=id").Execute();
        Assert.That(result.RecordIds, Is.EqualTo(ids));
        Assert.That(_connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(1));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        Reopen();
        foreach (var id in ids)
        {
            var row = _table.Read(id);
            Assert.That(row.Values[1], Is.EqualTo(row.Values[0]));
            Assert.That(((CurioValue.Text)row.Values[2]).Value, Is.EqualTo(new string('x', 3000)));
        }
    }
    [Test]
    public void TargetsAndReplacementValuesAreCapturedAtExecutionNotBindingAndAreNotRescannedAfterWrites()
    {
        Seed(); var parameters = new Dictionary<string, CurioValue> { ["minimum"] = new CurioValue.Int64(2), ["replacement"] = new CurioValue.Int64(0) };
        var command = SqlUpdateBinder.Bind(_connection, Parse("UPDATE people SET id=@replacement WHERE id>=@minimum"), parameters);
        parameters.Clear(); _table.Insert(Row(5, 1, "new since bind"));
        var result = command.Execute();
        Assert.That(result.AffectedRows, Is.EqualTo(4));
        Assert.That(result.RecordIds.Select(id => id.Slot), Is.EqualTo(new ushort[] { 1, 2, 3, 4 }));
        Assert.That(_table.Scan().Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value), Is.EqualTo(new long[] { 1, 0, 0, 0, 0 }));
    }
    [TestCase("score = NULL", 0)]
    [TestCase("NOT (score = NULL)", 0)]
    [TestCase("score IS NULL", 1)]
    [TestCase("score>=10 OR score IS NULL", 3)]
    [TestCase("NOT (score<0) AND TRUE", 2)]
    [TestCase("FALSE", 0)]
    public void WhereUsesExistingThreeValuedSemanticsAndNoMatchDoesNotWrite(string predicate, int expected)
    {
        Seed(); var before = Snapshot();
        var result = Bind("UPDATE people SET name='matched' WHERE " + predicate).Execute();
        Assert.That(result.AffectedRows, Is.EqualTo(expected));
        if (expected == 0) Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void UnfilteredAndNoOpAssignmentsCountEveryMatchedRow()
    {
        Seed(); var command = Bind("UPDATE people SET id=id");
        Assert.That(command.Explain().Unfiltered, Is.True);
        Assert.That(command.Execute().AffectedRows, Is.EqualTo(4));
        Assert.That(Bind("UPDATE people SET score=NULL WHERE id=1").Execute().AffectedRows, Is.EqualTo(1));
        Assert.That(_table.Scan().First().Record.Values[1], Is.EqualTo(CurioValue.Null));
    }
    [TestCase("UPDATE missing SET id=1", "missing", "Unknown table")]
    [TestCase("UPDATE people SET id=1, ID=2", "ID", "Duplicate assignment")]
    [TestCase("UPDATE people SET missing=1", "missing", "Unknown target column")]
    [TestCase("UPDATE people SET id=missing WHERE FALSE", "missing", "Unknown column")]
    [TestCase("UPDATE people SET id=other.id WHERE FALSE", "other", "Unknown table qualifier")]
    [TestCase("UPDATE people SET id='1' WHERE FALSE", "'1'", "no implicit coercion")]
    [TestCase("UPDATE people SET name=id WHERE FALSE", "id", "no implicit coercion")]
    [TestCase("UPDATE people SET id=NULL WHERE FALSE", "NULL", "does not allow null")]
    [TestCase("UPDATE people SET id=9223372036854775808", "9223372036854775808", "int64 range")]
    [TestCase("UPDATE people SET id=-9223372036854775809", "-9223372036854775809", "int64 range")]
    [TestCase("UPDATE people SET id=@absent WHERE FALSE", "@absent", "Missing parameter")]
    [TestCase("UPDATE people SET id=1 WHERE missing=1", "missing", "Unknown column")]
    [TestCase("UPDATE people SET id=1 WHERE FALSE AND name=1", "name=1", "same scalar type")]
    public void StaticErrorsBindWithExactSpansOnEmptyTablesAndUnreachablePredicates(string sql, string target, string message)
    {
        var before = Snapshot(); var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain(message));
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.LastIndexOf(target, StringComparison.Ordinal), target.Length)));
        Unchanged(before);
    }
    [Test]
    public void NullableColumnAssignmentsValidateActualSelectedValuesBeforeAnyWrite()
    {
        Seed(); var before = Snapshot(); const string sql = "UPDATE people SET id=score";
        var command = Bind(sql); var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("capture")); Assert.That(error.CompletedRows, Is.Zero);
        Assert.That(error.FailedRecordId!.Value.Slot, Is.EqualTo(1)); Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.IndexOf("score", StringComparison.Ordinal), 5)));
        Unchanged(before); Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(Bind(sql + " WHERE score IS NOT NULL").Execute().AffectedRows, Is.EqualTo(3));
    }
    [Test]
    public void PublicBatchPreflightRejectsDuplicateForeignAndDeletedIdsWithoutPublishingPages()
    {
        Seed(); var id = _table.Scan()[0].Id; var before = Snapshot();
        Assert.Throws<CurioException>(() => _table.ValidateUpdates(new[] { new CurioTableRow(id, Row(1, 1, "x")), new CurioTableRow(id, Row(2, 2, "y")) }));
        var foreign = new CurioRecordId(id.TableId + 1, id.Page, id.Slot);
        Assert.Throws<CurioException>(() => _table.ValidateUpdates(new[] { new CurioTableRow(foreign, Row(1, 1, "x")) }));
        Unchanged(before); _table.Delete(id); before = Snapshot();
        Assert.Throws<CurioException>(() => _table.ValidateUpdates(new[] { new CurioTableRow(id, Row(1, 1, "x")) }));
        _table.ValidateUpdates(Array.Empty<CurioTableRow>()); Unchanged(before);
    }
    [Test]
    public void LaterOversizedReplacementIsRejectedDuringCaptureWithAllOriginalRowsUnchanged()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("texts", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("a", CurioColumnType.Text), new CurioColumn("b", CurioColumnType.Text)));
        table.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("small"), new CurioValue.Text("old")));
        table.Insert(new CurioRecord(new CurioValue.Int64(2), new CurioValue.Text(new string('x', 2200)), new CurioValue.Text("old")));
        var before = Snapshot(); var error = Assert.Throws<SqlUpdateException>(() => Bind("UPDATE texts SET b=a").Execute())!;
        Assert.That(error.Phase, Is.EqualTo("capture")); Assert.That(error.CompletedRows, Is.Zero);
        Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
    }
    [Test]
    public void CombinedSamePageGrowthIsPreflightedTogetherRatherThanUpdatingAPrefix()
    {
        _table.Insert(Row(1, 1, new string('x', 1000))); _table.Insert(Row(2, 2, new string('x', 1000)));
        var before = Snapshot(); var command = Bind("UPDATE people SET name=@name", Param("name", new CurioValue.Text(new string('y', 2100))));
        var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.CompletedRows, Is.Zero);
        Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.DirtyFrames, Is.Zero);
    }
    [TestCase(true)]
    [TestCase(false)]
    public void PageSimulationPreservesCapturedOrderIncludingShrinkBeforeGrowth(bool shrinkFirst)
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("texts", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("a", CurioColumnType.Text), new CurioColumn("b", CurioColumnType.Text)));
        CurioRecord Make(long id, bool shrink) => new(new CurioValue.Int64(id), new CurioValue.Text(new string('a', shrink ? 1800 : 10)),
            new CurioValue.Text(new string('b', shrink ? 10 : 1800)));
        var first = table.Insert(Make(1, shrinkFirst)); table.Insert(Make(2, !shrinkFirst));
        var before = Snapshot(); var command = Bind("UPDATE texts SET a=b");
        if (shrinkFirst)
        {
            Assert.That(command.Execute().AffectedRows, Is.EqualTo(2));
            Assert.That(table.Read(first).Values[1], Is.EqualTo(table.Read(first).Values[2]));
        }
        else
        {
            Assert.That(Assert.Throws<SqlUpdateException>(() => command.Execute())!.Phase, Is.EqualTo("preflight"));
            Unchanged(before);
        }
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CaptureBudgetsHaveInclusiveBoundsAndOverflowBeforeAnyWrite(bool byteBudget)
    {
        Seed(); var bytes = _table.Scan().Sum(row =>
        {
            var values = row.Record.Values.ToArray(); values[2] = new CurioValue.Text("done");
            return 64 + 24L + values.Sum(value => 24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) +
                (value is CurioValue.Text text ? 2L * text.Value.Length : 0));
        });
        var exact = byteBudget ? new CurioQueryBudget(MaxBytes: bytes) : new CurioQueryBudget(MaxRows: 4);
        var small = byteBudget ? exact with { MaxBytes = bytes - 1 } : exact with { MaxRows = 3 };
        var before = Snapshot();
        var error = Assert.Throws<SqlUpdateException>(() => Budget("UPDATE people SET name='done'", small).Execute())!;
        Assert.That(error.Phase, Is.EqualTo("capture")); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        Assert.That(Budget("UPDATE people SET name='done'", exact).Execute().AffectedRows, Is.EqualTo(4));
        _table.Insert(Row(5, 5, "scope released"));
    }
    [Test]
    public void InvalidBudgetsParametersAndWrongStatementKindsFailBeforeRowsOrWrites()
    {
        var before = Snapshot();
        Assert.Throws<SqlBindingException>(() => Budget("UPDATE people SET id=1 WHERE FALSE", new CurioQueryBudget(0)));
        Assert.Throws<SqlBindingException>(() => Budget("UPDATE people SET id=1 WHERE FALSE", new CurioQueryBudget(MaxBytes: 0)));
        Assert.Throws<SqlBindingException>(() => Bind("UPDATE people SET id=1", Param("unused", CurioValue.Null)));
        Assert.Throws<SqlBindingException>(() => Bind("UPDATE people SET id=1", Param("x", CurioValue.Null), Param("X", CurioValue.Null)));
        Assert.Throws<SqlBindingException>(() => Bind("UPDATE people SET id=@x", Param("x", CurioValue.Null)));
        Assert.Throws<SqlBindingException>(() => Bind("UPDATE people SET id=@x", Param("x", null!)));
        Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id) VALUES (1)"));
        Unchanged(before);
    }
    [Test]
    public void TypedParametersRetainAllScalarPrecisionAndCanBeSharedWithThePredicate()
    {
        var events = _connection.Catalog.CreateTable(new CurioTableSchema("events", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("local", CurioColumnType.DateTime), new CurioColumn("instant", CurioColumnType.DateTimeZ),
            new CurioColumn("elapsed", CurioColumnType.Duration), new CurioColumn("label", CurioColumnType.Text, true)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T00:00:00");
        var instant = CurioTemporal.Parse("datetimez", "2026-01-01T00:00:00Z");
        var id = events.Insert(new CurioRecord(new CurioValue.Int64(long.MinValue), local, instant, new CurioValue.Duration(TimeSpan.Zero), CurioValue.Null));
        var newLocal = CurioTemporal.Parse("datetime", "2026-01-01T23:59:59.1234567");
        var newInstant = CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00.0000001+05:45");
        var result = Bind("UPDATE events SET id=@maximum, local=@local, instant=@instant, elapsed=@elapsed, label=@label WHERE id=@minimum AND instant=@old",
            Param("maximum", new CurioValue.Int64(long.MaxValue)), Param("minimum", new CurioValue.Int64(long.MinValue)), Param("local", newLocal), Param("instant", newInstant),
            Param("elapsed", new CurioValue.Duration(TimeSpan.MinValue)), Param("label", new CurioValue.Text("Dru's 👋; --")), Param("old", instant)).Execute();
        Assert.That(result.RecordIds.Single(), Is.EqualTo(id));
        Reopen();
        Assert.That(_connection.OpenTable("events").Read(id).Values, Is.EqualTo(new CurioValue[] { new CurioValue.Int64(long.MaxValue), newLocal, newInstant,
            new CurioValue.Duration(TimeSpan.MinValue), new CurioValue.Text("Dru's 👋; --") }));
    }
    [Test]
    public void AllSixtyFourAssignmentsBindAgainstOriginalInputAndExtraAssignmentsAreRejected()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("wide", Enumerable.Range(0, 64).Select(i => new CurioColumn("c" + i, CurioColumnType.Int64)).ToArray()));
        var id = table.Insert(new CurioRecord(Enumerable.Range(0, 64).Select(i => (CurioValue)new CurioValue.Int64(i)).ToArray()));
        var sql = "UPDATE wide SET " + string.Join(',', Enumerable.Range(0, 64).Select(i => $"c{i}=c{63 - i}"));
        Assert.That(Bind(sql).Execute().AffectedRows, Is.EqualTo(1));
        Assert.That(table.Read(id).Values.Select(value => ((CurioValue.Int64)value).Value), Is.EqualTo(Enumerable.Range(0, 64).Reverse().Select(i => (long)i)));
        var parsed = (SqlUpdateStatement)Parse(sql);
        Assert.Throws<SqlBindingException>(() => SqlUpdateBinder.Bind(_connection, parsed with { Assignments = parsed.Assignments.Add(parsed.Assignments[0]) }));
    }
    [Test]
    public void ActiveReadCursorsRejectWritesAfterCaptureWithoutLeakingScopesAndCommandsAreSingleUse()
    {
        Seed(); var command = Bind("UPDATE people SET name='changed'"); var before = Snapshot();
        using (var cursor = CurioQuery.TableScan(_table).Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
            Unchanged(before);
        }
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(Bind("UPDATE people SET name='changed'").Execute().AffectedRows, Is.EqualTo(4));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void ExplainIsMetadataOnlyAndExecutionCaptureCorruptionCannotUpdateAPrefix()
    {
        _table.Insert(Row(1, 1, new string('a', 3000))); _table.Insert(Row(2, 2, new string('b', 3000))); _connection.Dispose();
        using (var stream = File.OpenWrite(Heap)) { stream.Position = CurioPage.PageSize; stream.WriteByte(0); }
        _connection = CurioConnection.Open(Connection, 1); _table = _connection.OpenTable("people");
        var before = Snapshot(); var command = Bind("UPDATE people SET name='done'");
        Assert.That(command.Explain().Unfiltered, Is.True); Unchanged(before);
        var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("capture")); Assert.That(error.FailedRecordId, Is.Null);
        Assert.That(error.CompletedRows, Is.Zero); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void ClosedConnectionFailureConsumesCommandButExplainMetadataSurvives()
    {
        var command = Bind("UPDATE people SET name='done'"); _connection.Dispose();
        var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
        Assert.That(error.InnerException, Is.TypeOf<ObjectDisposedException>()); Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
        Assert.Throws<InvalidOperationException>(() => command.Execute()); Assert.That(command.Explain().Kind, Is.EqualTo("Update"));
    }
    [Test]
    public void SuccessfulUpdatesMaintainIndexesAndNewIndexesBeforeExecutionArePreflightedForEveryTarget()
    {
        Seed(); var index = _connection.Indexes.Create("ids", _table.Definition.Id, "id");
        var result = Bind("UPDATE people SET id=score WHERE score IS NOT NULL").Execute();
        Assert.That(index.Find(new CurioValue.Int64(10)).Single().Id, Is.EqualTo(result.RecordIds[0]));
        Assert.That(index.Find(new CurioValue.Int64(1)), Is.Empty); Assert.That(File.Exists(Marker), Is.False);
        var command = Bind("UPDATE people SET name=@large", Param("large", new CurioValue.Text(new string('x', 503))));
        _connection.Indexes.Create("names", _table.Definition.Id, "name"); var before = Snapshot();
        var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.AttemptedRowMayHaveChanged, Is.False); Unchanged(before);
    }
    [Test]
    public void PostHeapIndexRebuildFailureReportsKnownUncertainTargetAndDirtyMarkerUntilRepair()
    {
        Seed(); var index = _connection.Indexes.Create("ids", _table.Definition.Id, "id");
        var ids = _table.Scan().Select(row => row.Id).ToArray();
        var command = Bind("UPDATE people SET name='changed'");
        var backup = Index + ".backup"; File.Move(Index, backup); Directory.CreateDirectory(Index);
        try
        {
            var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("update")); Assert.That(error.CompletedRows, Is.Zero);
            Assert.That(error.FailedRecordId, Is.EqualTo(ids[0])); Assert.That(error.AttemptedRowMayHaveChanged, Is.True);
            Assert.That(File.Exists(Marker), Is.True);
            Assert.That(_table.Read(ids[0]).Values[2], Is.EqualTo(new CurioValue.Text("changed")));
            Assert.That(_table.Read(ids[1]).Values[2], Is.EqualTo(new CurioValue.Text("Bob")));
            Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(1)));
        }
        finally { Directory.Delete(Index); File.Move(backup, Index); _connection.Indexes.RebuildTable(_table.Definition.Id); }
        Assert.That(index.Find(new CurioValue.Int64(1)).Single().Record.Values[2], Is.EqualTo(new CurioValue.Text("changed")));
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
            if (++_writes >= 2 && Fail) throw new IOException("injected second UPDATE heap write failure");
            using var file = CurioFile.Open(path); file.Write(page); file.Flush(); return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [Test]
    public void LaterWriteFailureReportsAcknowledgedPrefixAndDirtyUncertainRowWithoutUpdatingTheTail()
    {
        Reopen(64); Seed(); var ids = _table.Scan().Select(row => row.Id).ToArray(); _connection.BufferPool.Clear();
        var source = new FaultSource(Heap); using (_connection.BufferPool.Pin(source, 0)) { }
        try
        {
            var command = Bind("UPDATE people SET name='changed'"); var error = Assert.Throws<SqlUpdateException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("update")); Assert.That(error.CompletedRecordIds, Is.EqualTo(new[] { ids[0] }));
            Assert.That(error.FailedRecordId, Is.EqualTo(ids[1])); Assert.That(error.AttemptedRowMayHaveChanged, Is.True);
            Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)error.CompletedRecordIds)[0] = default);
            Assert.Throws<InvalidOperationException>(() => command.Execute());
            Assert.That(_connection.BufferPool.Stats.DirtyFrames, Is.EqualTo(1));
            source.Fail = false; _connection.Flush();
            Assert.That(_table.Scan().Select(row => ((CurioValue.Text)row.Record.Values[2]).Value), Is.EqualTo(new[] { "changed", "changed", "Dru", "Eve" }));
        }
        finally { source.Fail = false; _connection.Flush(); }
    }
    [Test]
    public void CliRequiresExplicitWriteRouteAndUnfilteredOptInWhileExplainNeverReadsOrWritesRows()
    {
        Seed(); _connection.Dispose(); var before = Snapshot();
        var explain = Cli(_path, "sql", "update", "UPDATE people SET name='all rows'", "--explain");
        Assert.That(explain.Code, Is.Zero, explain.Error); Unchanged(before);
        using var plan = JsonDocument.Parse(explain.Output); Assert.That(plan.RootElement.GetProperty("plan").GetProperty("unfiltered").GetBoolean(), Is.True);
        Assert.That(Cli(_path, "sql", "update", "UPDATE people SET name='not permitted'").Code, Is.EqualTo(2)); Unchanged(before);
        var result = Cli(_path, "sql", "update", "UPDATE people SET name=@name WHERE id>=@minimum", "--param", "name", "text:Dru's 👋", "--param", "minimum", "int64:3", "--buffer-rows", "2");
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output); Assert.That(json.RootElement.GetProperty("affectedRows").GetInt32(), Is.EqualTo(2));
        Assert.That(Cli(_path, "sql", "update", "UPDATE people SET name='all'", "--all").Code, Is.Zero);
        var unopened = Path.Combine(_path, "never-open");
        Assert.That(Cli(unopened, "sql", "execute", "UPDATE people SET name='bad'").Code, Is.EqualTo(2));
        Assert.That(Cli(unopened, "sql", "insert", "UPDATE people SET name='bad'").Code, Is.EqualTo(2)); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [TestCase("UPDATE people SET name='x'", "")]
    [TestCase("UPDATE people SET name='x' WHERE TRUE", "--all")]
    [TestCase("UPDATE people SET name='x'", "--all --all")]
    [TestCase("UPDATE people SET name='x'", "--all --buffer-rows 0")]
    [TestCase("UPDATE people SET name='x'", "--all --buffer-bytes -1")]
    [TestCase("UPDATE people SET name='x'", "--all --buffer-rows 1 --buffer-rows 2")]
    [TestCase("UPDATE people SET name=@x", "--all --param x")]
    [TestCase("UPDATE people SET name=@x", "--all --param x text:a --param X text:b")]
    [TestCase("UPDATE people SET name='x'", "--all --param x int64:9223372036854775808")]
    [TestCase("DELETE FROM people", "--all")]
    [TestCase("UPDATE people SET", "--all")]
    public void CliUsageFailuresDoNotOpenStorage(string sql, string options)
    {
        var unopened = Path.Combine(_path, "never-open");
        var result = Cli([unopened, "sql", "update", sql, .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [Test]
    public void CliCaptureFailureReportsNoUpdatesAndNoSuccessJsonBeforeCleanup()
    {
        _table.Insert(Row(1, 1, new string('a', 3000))); _table.Insert(Row(2, 2, new string('b', 3000))); _connection.Dispose();
        using (var stream = File.OpenWrite(Heap)) { stream.Position = CurioPage.PageSize; stream.WriteByte(0); }
        var before = Snapshot();
        var result = Cli(_path, "sql", "update", "UPDATE people SET name='done'", "--all");
        Assert.That(result.Code, Is.EqualTo(1)); Assert.That(result.Output, Is.Empty); Unchanged(before);
        using var json = JsonDocument.Parse(result.Error); var error = json.RootElement.GetProperty("error");
        Assert.That(error.GetProperty("kind").GetString(), Is.EqualTo("updateFailure"));
        Assert.That(error.GetProperty("phase").GetString(), Is.EqualTo("capture"));
        Assert.That(error.GetProperty("completedRows").GetInt32(), Is.Zero);
        Assert.That(error.GetProperty("attemptedRowMayHaveChanged").GetBoolean(), Is.False);
        Assert.That(error.GetProperty("failedRecordId").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }
}
