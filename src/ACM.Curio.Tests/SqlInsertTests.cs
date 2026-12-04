using System.Collections.Immutable;
using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlInsertTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _table = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Heap => Path.Combine(_path, "table-00000001.dat");
    string Index => Path.Combine(_path, "index-00000001.dat");
    string Marker => Path.Combine(_path, "table-00000001.index-dirty");
    static CurioRecord Person(long id, string? name = "Ada") => new(new CurioValue.Int64(id), CurioValue.Null,
        name is null ? CurioValue.Null : new CurioValue.Text(name));
    static KeyValuePair<string, CurioValue> Param(string name, CurioValue value) => new(name, value);
    static SqlStatement Parse(string sql)
    {
        var parsed = SqlParser.Parse(sql); Assert.That(parsed.Success, Is.True, parsed.Error?.ToString()); return parsed.Value;
    }
    SqlInsertCommand Bind(string sql, params KeyValuePair<string, CurioValue>[] parameters) => SqlInsertBinder.Bind(_connection, Parse(sql), parameters);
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
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-insert-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(Connection, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text, true)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Reopen(int frames = 1)
    { _connection.Dispose(); _connection = CurioConnection.Open(Connection, frames); _table = _connection.OpenTable("people"); }

    [Test]
    public void ImplicitOrderMultiRowInsertReturnsImmutableIdsAndPersistsAcrossReopen()
    {
        var before = Snapshot();
        var command = Bind("INSERT INTO people VALUES (1,10,'Ada'), (2,NULL,'Dru''s 👋')");
        Assert.That(command.Explain().RowCount, Is.EqualTo(2));
        Assert.That(command.Explain().Transactional, Is.False);
        Assert.That(command.Explain().Columns.Select(column => column.Name), Is.EqualTo(new[] { "id", "score", "name" }));
        Unchanged(before);
        var result = command.Execute();
        Assert.That(result.AffectedRows, Is.EqualTo(2));
        Assert.That(result.RecordIds.Select(id => id.Slot), Is.EqualTo(new ushort[] { 0, 1 }));
        Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)result.RecordIds)[0] = default);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Reopen();
        Assert.That(_table.Read(result.RecordIds[1]).Values, Is.EqualTo(new CurioValue[] { new CurioValue.Int64(2), CurioValue.Null, new CurioValue.Text("Dru's 👋") }));
        Assert.That(command.Explain().RowCount, Is.EqualTo(2)); // Detached immutable metadata survives disposal.
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void ExactMaximumRowsGrowAcrossPagesWithOneFrameAndOneByteLargerFailsBeforeWrites()
    {
        // Header 7 + int64 9 + null 1 + text prefix 3 = 20 bytes before text payload.
        var text = new string('x', CurioRecordCodec.MaxEncodedSize - 20);
        var result = Bind("INSERT INTO people (id,name) VALUES (1,@name),(2,@name),(3,@name)", Param("name", new CurioValue.Text(text))).Execute();
        Assert.That(result.RecordIds.Select(id => id.Page), Is.EqualTo(new uint[] { 0, 1, 2 }));
        Assert.That(new FileInfo(Heap).Length, Is.EqualTo(3 * CurioPage.PageSize));
        Reopen();
        Assert.That(_table.Scan().Select(row => row.Id), Is.EqualTo(result.RecordIds));
        Assert.That(_table.Read(result.RecordIds[2]).Values[2], Is.EqualTo(new CurioValue.Text(text)));
        var before = Snapshot();
        Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id,name) VALUES (4,@name)", Param("name", new CurioValue.Text(text + "x"))));
        Unchanged(before);
        Assert.That(_connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(1));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void ExplicitColumnsReorderAndOmittedNullableColumnsBecomeNull()
    {
        var first = Bind("INSERT INTO PEOPLE (NAME,ID) VALUES ('first',1)").Execute().RecordIds.Single();
        var second = Bind("INSERT INTO people (id) VALUES (2)").Execute().RecordIds.Single();
        Assert.That(_table.Read(first).Values, Is.EqualTo(Person(1, "first").Values));
        Assert.That(_table.Read(second).Values, Is.EqualTo(Person(2, null).Values));
    }
    [TestCase("INSERT INTO missing VALUES (1)", "missing", "Unknown table")]
    [TestCase("INSERT INTO people (id, ID) VALUES (1,2)", "ID", "Duplicate target column")]
    [TestCase("INSERT INTO people (absent) VALUES (1)", "absent", "Unknown target column")]
    [TestCase("INSERT INTO people (name) VALUES ('Ada')", "people", "Omitted column id")]
    [TestCase("INSERT INTO people VALUES (1,2)", "(1,2)", "exactly 3 values")]
    [TestCase("INSERT INTO people (id) VALUES (1), (2,3)", "(2,3)", "exactly 1 values")]
    [TestCase("INSERT INTO people (id) VALUES (1), ('bad')", "'bad'", "no implicit coercion")]
    [TestCase("INSERT INTO people (id) VALUES (1), (NULL)", "NULL", "does not allow null")]
    [TestCase("INSERT INTO people (id) VALUES (1), (9223372036854775808)", "9223372036854775808", "int64 range")]
    [TestCase("INSERT INTO people (id) VALUES (-9223372036854775809)", "-9223372036854775809", "int64 range")]
    [TestCase("INSERT INTO people (id) VALUES (1), (@missing)", "@missing", "Missing parameter")]
    [TestCase("INSERT INTO people (id) VALUES (id)", "id", "not column references")]
    [TestCase("INSERT INTO people (id) VALUES (people.id)", "people.id", "not column references")]
    public void BindingRejectsAllRowsBeforeWritesWithExactSourceSpans(string sql, string target, string message)
    {
        var before = Snapshot(); var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain(message));
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.LastIndexOf(target, StringComparison.Ordinal), target.Length)));
        Unchanged(before); Assert.That(_table.Scan(), Is.Empty);
    }
    [Test]
    public void WholeRowSizeAndLaterIndexedKeyLimitsArePrevalidatedBeforeAnyWrite()
    {
        var before = Snapshot();
        var large = new CurioValue.Text(new string('x', 4055)); // Fits as one value; not alongside id+score tags.
        Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people VALUES (1,1,'first'),(2,2,@large)", Param("large", large)));
        Unchanged(before);
        _connection.Indexes.Create("names", _table.Definition.Id, "name"); before = Snapshot();
        var error = Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id,name) VALUES (1,'first'),(2,@large)", Param("large", new CurioValue.Text(new string('x', 503)))))!;
        Assert.That(error.Message, Does.Contain("512"));
        Unchanged(before); Assert.That(_table.Scan(), Is.Empty);
    }
    [Test]
    public void ParametersAreTypedCapturedAndCaseInsensitiveAndSupportEveryScalar()
    {
        var events = _connection.Catalog.CreateTable(new CurioTableSchema("events", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("local", CurioColumnType.DateTime), new CurioColumn("instant", CurioColumnType.DateTimeZ),
            new CurioColumn("elapsed", CurioColumnType.Duration), new CurioColumn("note", CurioColumnType.Text, true)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T23:59:59.1234567");
        var instant = CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00.0000001+05:45");
        var parameters = new Dictionary<string, CurioValue>
        {
            ["id"] = new CurioValue.Int64(long.MinValue), ["local"] = local, ["instant"] = instant,
            ["elapsed"] = new CurioValue.Duration(TimeSpan.MinValue), ["note"] = new CurioValue.Text("Dru's 👋\0; DROP TABLE events; --"),
        };
        var command = SqlInsertBinder.Bind(_connection, Parse("INSERT INTO events VALUES (@ID,@local,@instant,@elapsed,@note), (9223372036854775807,@LOCAL,@instant,@elapsed,NULL)"), parameters);
        parameters.Clear();
        var result = command.Execute();
        Assert.That(events.Read(result.RecordIds[0]).Values, Is.EqualTo(new CurioValue[] { new CurioValue.Int64(long.MinValue), local, instant,
            new CurioValue.Duration(TimeSpan.MinValue), new CurioValue.Text("Dru's 👋\0; DROP TABLE events; --") }));
        Assert.That(events.Read(result.RecordIds[1]).Values[0], Is.EqualTo(new CurioValue.Int64(long.MaxValue)));
        Reopen();
        Assert.That(_connection.OpenTable("events").Read(result.RecordIds[0]).Values[2], Is.EqualTo(instant));
    }
    [Test]
    public void InvalidUnusedDuplicateNullAndMismatchedBindingsLeaveStorageUnchanged()
    {
        var before = Snapshot();
        foreach (var parameters in new[]
        {
            new[] { Param("unused", CurioValue.Null) },
            new[] { Param("x", CurioValue.Null), Param("X", CurioValue.Null) },
            new[] { Param("x", null!) }, new[] { Param("@x", CurioValue.Null) },
            new[] { Param("x", new CurioValue.Text("\ud800")) },
        }) Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id) VALUES (1)", parameters));
        Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id) VALUES (@id)", Param("id", CurioValue.Null)));
        Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id) VALUES (@id)", Param("id", new CurioValue.Text("1"))));
        Unchanged(before);
    }
    [Test]
    public void RowAndColumnCapsAreInclusiveAndManuallyConstructedOversizeAstsAreRejected()
    {
        var sql = "INSERT INTO people (id) VALUES " + string.Join(',', Enumerable.Range(0, 64).Select(i => "(" + i + ")"));
        Assert.That(Bind(sql).Execute().AffectedRows, Is.EqualTo(64));
        var parsed = (SqlInsertStatement)Parse(sql);
        Assert.Throws<SqlBindingException>(() => SqlInsertBinder.Bind(_connection, parsed with { Rows = parsed.Rows.Add(parsed.Rows[0]) }));
        _connection.Catalog.CreateTable(new CurioTableSchema("wide", Enumerable.Range(0, 64).Select(i => new CurioColumn("c" + i, CurioColumnType.Int64)).ToArray()));
        var wide = "INSERT INTO wide VALUES (" + string.Join(',', Enumerable.Range(0, 64)) + ")";
        Assert.That(Bind(wide).Execute().AffectedRows, Is.EqualTo(1));
        Assert.Throws<SqlBindingException>(() => SqlInsertBinder.Bind(_connection, parsed with { Rows = ImmutableArray<SqlValuesRow>.Empty }));
    }
    [Test]
    public void CommandsRevalidateAllRowsWhenIndexesChangeBetweenBindingAndExecution()
    {
        var command = Bind("INSERT INTO people (id,name) VALUES (1,'first'),(2,@large)", Param("large", new CurioValue.Text(new string('x', 503))));
        _connection.Indexes.Create("names", _table.Definition.Id, "name");
        var before = Snapshot(); var error = Assert.Throws<SqlInsertException>(() => command.Execute())!;
        Assert.That(error.CompletedRows, Is.Zero); Assert.That(error.FailedRowIndex, Is.EqualTo(1));
        Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
        Assert.Throws<InvalidOperationException>(() => command.Execute()); Unchanged(before);
    }
    [Test]
    public void IndexHealthAndActiveReadOwnershipAreCheckedWithoutWrites()
    {
        _table.Insert(Person(100));
        var command = Bind("INSERT INTO people (id) VALUES (1)");
        var before = Snapshot();
        using (var cursor = CurioQuery.TableScan(_table).Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id) VALUES (2)"));
            var error = Assert.Throws<SqlInsertException>(() => command.Execute())!;
            Assert.That(error.CompletedRows, Is.Zero); Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
        }
        Unchanged(before); Bind("INSERT INTO people (id) VALUES (3)").Execute();
        _connection.Indexes.Create("ids", _table.Definition.Id, "id");
        File.WriteAllText(Marker, "simulated interrupted rebuild"); before = Snapshot();
        Assert.Throws<SqlBindingException>(() => Bind("INSERT INTO people (id) VALUES (4)")); Unchanged(before);
        _connection.Indexes.RebuildTable(_table.Definition.Id);
        var healthy = Bind("INSERT INTO people (id) VALUES (5)"); File.Delete(Index); _connection.BufferPool.Clear();
        var missing = Assert.Throws<SqlInsertException>(() => healthy.Execute())!;
        Assert.That(missing.AttemptedRowMayHaveChanged, Is.False);
        _connection.Indexes.RebuildTable(_table.Definition.Id);
    }
    [Test]
    public void SuccessfulInsertsMaintainIndexesIncludingDuplicatesAndNullOmission()
    {
        var index = _connection.Indexes.Create("names", _table.Definition.Id, "name");
        var result = Bind("INSERT INTO people (id,name) VALUES (1,'same'),(2,'same'),(3,NULL)").Execute();
        Assert.That(index.Find(new CurioValue.Text("same")).Select(row => row.Id), Is.EqualTo(result.RecordIds.Take(2)));
        Assert.That(index.Info().Entries, Is.EqualTo(2)); Assert.That(File.Exists(Marker), Is.False);
    }
    sealed class DiskSource(string path) : ICurioPageSource
    {
        public string Identity => path;
        public Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
        { using var file = CurioFile.Open(path); return Task.FromResult(file.Read(page)); }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected index write");
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [Test]
    public void PostHeapIndexFailureReportsUncertainAttemptAndFailsClosedUntilRepair()
    {
        Reopen(64); _table.Insert(Person(100));
        var index = _connection.Indexes.Create("ids", _table.Definition.Id, "id");
        var command = Bind("INSERT INTO people (id) VALUES (1),(2)");
        SqlInsertException error;
        using (_connection.BufferPool.Pin(new DiskSource(Index), 0))
        {
            error = Assert.Throws<SqlInsertException>(() => command.Execute())!;
            Assert.That(error.CompletedRows, Is.Zero); Assert.That(error.FailedRowIndex, Is.Zero);
            Assert.That(error.AttemptedRowMayHaveChanged, Is.True);
            Assert.That(File.Exists(Marker), Is.True);
            Assert.Throws<CurioException>(() => index.Find(new CurioValue.Int64(1)));
        }
        Assert.That(_table.Scan().Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value), Is.EqualTo(new long[] { 100, 1 }));
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        _connection.Indexes.RebuildTable(_table.Definition.Id);
        Assert.That(index.Find(new CurioValue.Int64(1)), Has.Count.EqualTo(1));
        Assert.That(index.Find(new CurioValue.Int64(2)), Is.Empty);
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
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
            if (++_writes == 2 && Fail) throw new IOException("injected second heap write failure");
            using var file = CurioFile.Open(path); file.Write(page); file.Flush(); return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [Test]
    public void LaterIoFailureReportsCompletedPrefixAndDirtyFailingRowMayPersistOnFlush()
    {
        Reopen(64); _table.Insert(Person(100)); _connection.BufferPool.Clear();
        var source = new FaultSource(Heap);
        using (_connection.BufferPool.Pin(source, 0)) { }
        try
        {
            var command = Bind("INSERT INTO people (id) VALUES (1),(2),(3)");
            var error = Assert.Throws<SqlInsertException>(() => command.Execute())!;
            Assert.That(error.InnerException, Is.TypeOf<IOException>());
            Assert.That(error.CompletedRows, Is.EqualTo(1)); Assert.That(error.FailedRowIndex, Is.EqualTo(1));
            Assert.That(error.AttemptedRowMayHaveChanged, Is.True);
            Assert.That(_table.Read(error.CompletedRecordIds.Single()).Values[0], Is.EqualTo(new CurioValue.Int64(1)));
            Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)error.CompletedRecordIds)[0] = default);
            Assert.Throws<InvalidOperationException>(() => command.Execute());
            source.Fail = false; _connection.Flush();
            Assert.That(_table.Scan().Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value), Is.EqualTo(new long[] { 100, 1, 2 }));
        }
        finally { source.Fail = false; _connection.Flush(); }
    }
    [Test]
    public void ExplainDoesNotReadHeapRowsAndClosedConnectionFailureConsumesTheCommand()
    {
        _table.Insert(Person(100)); _connection.Dispose();
        using (var stream = File.OpenWrite(Heap)) { stream.Position = 0; stream.WriteByte(0); }
        _connection = CurioConnection.Open(Connection, 1); _table = _connection.OpenTable("people");
        var before = Snapshot(); var command = Bind("INSERT INTO people (id) VALUES (1)");
        Assert.That(command.Explain().RowCount, Is.EqualTo(1)); Unchanged(before);
        _connection.Dispose();
        var error = Assert.Throws<SqlInsertException>(() => command.Execute())!;
        Assert.That(error.InnerException, Is.TypeOf<ObjectDisposedException>());
        Assert.That(error.AttemptedRowMayHaveChanged, Is.False);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(command.Explain().RowCount, Is.EqualTo(1));
    }
    [Test]
    public void CliWritesOnlyViaTheExplicitInsertRouteAndExplainNeverWrites()
    {
        _connection.Dispose(); var before = Snapshot();
        const string sql = "INSERT INTO people (name,id) VALUES (@name,1),('Bob',2)";
        var explain = Cli(_path, "sql", "insert", sql, "--param", "name", "text:Dru's 👋", "--explain");
        Assert.That(explain.Code, Is.Zero, explain.Error); Unchanged(before);
        using var plan = JsonDocument.Parse(explain.Output); Assert.That(plan.RootElement.GetProperty("plan").GetProperty("rowCount").GetInt32(), Is.EqualTo(2));
        var result = Cli(_path, "sql", "insert", sql, "--param", "name", "text:Dru's 👋");
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output); Assert.That(json.RootElement.GetProperty("affectedRows").GetInt32(), Is.EqualTo(2));
        Assert.That(json.RootElement.GetProperty("recordIds").GetArrayLength(), Is.EqualTo(2));
        var beforeInvalid = Snapshot();
        var invalid = Cli(_path, "sql", "insert", "INSERT INTO people (id) VALUES (3),('bad')");
        Assert.That(invalid.Code, Is.EqualTo(1)); Assert.That(invalid.Output, Is.Empty); Unchanged(beforeInvalid);
        var unopened = Path.Combine(_path, "never-open");
        Assert.That(Cli(unopened, "sql", "execute", sql).Code, Is.EqualTo(2));
        Assert.That(Directory.Exists(unopened), Is.False);
    }
    [TestCase("SELECT id FROM people")]
    [TestCase("DELETE FROM people")]
    [TestCase("INSERT INTO people VALUES (1,)")]
    public void CliRejectsWrongStatementAndSyntaxBeforeOpeningStorage(string sql)
    {
        var unopened = Path.Combine(_path, "never-open");
        var result = Cli(unopened, "sql", "insert", sql);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [TestCase("--param")]
    [TestCase("--param x")]
    [TestCase("--param x int64:9223372036854775808")]
    [TestCase("--param x int64:1 --param X int64:2")]
    [TestCase("--param @x null")]
    [TestCase("--explain --explain")]
    [TestCase("--buffer-rows 1")]
    public void CliBadInsertOptionsNeverOpenStorage(string options)
    {
        var unopened = Path.Combine(_path, "never-open");
        var result = Cli([unopened, "sql", "insert", "INSERT INTO people (id) VALUES (1)", .. options.Split(' ')]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [TestCase("SELECT id FROM people")]
    [TestCase("DELETE FROM people")]
    public void InsertBinderRejectsOtherStatementFamiliesWithoutWrites(string sql)
    {
        var before = Snapshot();
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind(sql))!.Message, Does.Contain("Only INSERT VALUES"));
        Unchanged(before);
    }
    [Test]
    public void CliParameterCountAndInvalidUnicodeAreRejectedBeforeOpening()
    {
        var unopened = Path.Combine(_path, "never-open");
        var args = new[] { unopened, "sql", "insert", "INSERT INTO people (id) VALUES (1)" }
            .Concat(Enumerable.Range(0, 65).SelectMany(i => new[] { "--param", "p" + i, "null" })).ToArray();
        Assert.That(Cli(args).Code, Is.EqualTo(2));
        Assert.That(Cli(unopened, "sql", "insert", "INSERT INTO people (id) VALUES (1)", "--param", "x", "text:\ud800").Code, Is.EqualTo(2));
        Assert.That(Directory.Exists(unopened), Is.False);
    }
    [Test]
    public void CliFailureEmitsStructuredEffectsNotSuccessJsonForAnInsertedPrefix()
    {
        _table.Insert(Person(100, new string('x', 3000))); _table.Insert(Person(101, new string('y', 3000))); _connection.Dispose();
        var original = File.ReadAllBytes(Heap); using (var stream = File.OpenWrite(Heap)) { stream.Position = CurioPage.PageSize; stream.WriteByte(0); }
        var result = Cli(_path, "sql", "insert", "INSERT INTO people (id,name) VALUES (1,'small'),(2,@large),(3,'tail')", "--param", "large", "text:" + new string('z', 1500));
        Assert.That(result.Code, Is.EqualTo(1)); Assert.That(result.Output, Is.Empty);
        using var json = JsonDocument.Parse(result.Error); var error = json.RootElement.GetProperty("error");
        Assert.That(error.GetProperty("kind").GetString(), Is.EqualTo("insertFailure"));
        Assert.That(error.GetProperty("completedRows").GetInt32(), Is.EqualTo(1));
        Assert.That(error.GetProperty("completedRecordIds").GetArrayLength(), Is.EqualTo(1));
        Assert.That(error.GetProperty("failedRowIndex").GetInt32(), Is.EqualTo(1));
        Assert.That(error.GetProperty("attemptedRowMayHaveChanged").GetBoolean(), Is.True);
        using (var stream = File.OpenWrite(Heap)) { stream.Position = CurioPage.PageSize; stream.WriteByte(original[CurioPage.PageSize]); }
        Reopen(); Assert.That(_table.Scan().Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value), Is.EqualTo(new long[] { 100, 1, 101 }));
    }
}
