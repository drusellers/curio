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
public class SqlCreateTableTests
{
    string _path = "";
    CurioConnection _connection = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Catalog => Path.Combine(_path, "catalog.dat");
    string Heap(uint id) => Path.Combine(_path, $"table-{id:x8}.dat");
    static SqlStatement Parse(string sql)
    {
        var parsed = SqlParser.Parse(sql); Assert.That(parsed.Success, Is.True, parsed.Error?.ToString()); return parsed.Value;
    }
    SqlCreateTableCommand Bind(string sql) => SqlCreateTableBinder.Bind(_connection, Parse(sql));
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
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-create-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(Connection, bufferPages: 1);
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Reopen(int frames = 1) { _connection.Dispose(); _connection = CurioConnection.Open(Connection, frames); }
    static string Wide(int extra = 8) => "CREATE TABLE wide (" + string.Join(',', Enumerable.Range(0, 64)
        .Select(i => $"c{i:00}" + new string('x', 39 + (i == 0 ? extra : 0)) + " TEXT")) + ")";

    [Test]
    public void BindAndDetachedExplainDoNotBootstrapReserveIdsOrCreateHeaps()
    {
        var before = Snapshot(); var command = Bind("CREATE TABLE people (id BIGINT NOT NULL, name TEXT)");
        var plan = command.Explain(); Assert.That(plan.Kind, Is.EqualTo("CreateTable")); Assert.That(plan.Transactional, Is.False);
        Assert.That(plan.ExistingTableId, Is.Null); Assert.That(plan.Schema.Columns[1].IsNullable, Is.True); Unchanged(before);
        Assert.That(_connection.Catalog.ListTables(), Is.Empty); Assert.That(File.Exists(Catalog), Is.False);
        var first = Bind("CREATE TABLE other (id INTEGER)").Execute(); Assert.That(first.Table.Id, Is.EqualTo(1));
        var result = command.Execute(); Assert.That(result.Created, Is.True); Assert.That(result.Table.Id, Is.EqualTo(2));
        Assert.That(new FileInfo(Heap(2)).Length, Is.Zero); Assert.That(new FileInfo(Path.Combine(_path, "primary.dat")).Length, Is.Zero);
        Assert.Throws<InvalidOperationException>(() => command.Execute()); Reopen();
        Assert.That(_connection.OpenTable("PEOPLE").Schema.Columns[0].IsNullable, Is.False);
        Assert.That(_connection.OpenTable("people").Schema.Columns[1].IsNullable, Is.True);
        _connection.Dispose(); Assert.That(command.Explain(), Is.SameAs(plan));
        Assert.Throws<NotSupportedException>(() => ((IList<CurioColumn>)plan.Schema.Columns)[0] = new("bad", CurioColumnType.Text));
    }
    [TestCase("BIGINT", CurioColumnType.Int64)]
    [TestCase("INT64", CurioColumnType.Int64)]
    [TestCase("INTEGER", CurioColumnType.Int64)]
    [TestCase("TEXT", CurioColumnType.Text)]
    [TestCase("DATETIME", CurioColumnType.DateTime)]
    [TestCase("DATETIMEZ", CurioColumnType.DateTimeZ)]
    [TestCase("DURATION", CurioColumnType.Duration)]
    public void EverySqlTypeMapsExplicitlyAndAllNullabilityFormsPersist(string sqlType, CurioColumnType expected)
    {
        Bind($"CREATE TABLE types (implicit_value {sqlType}, optional_value {sqlType} NULL, required_value {sqlType} NOT NULL)").Execute();
        Reopen(); var columns = _connection.OpenTable("types").Schema.Columns;
        Assert.That(columns.Select(column => column.Type), Is.All.EqualTo(expected));
        Assert.That(columns.Select(column => column.IsNullable), Is.EqualTo(new[] { true, true, false }));
        Assert.That(new CurioColumn("low_level", expected).IsNullable, Is.False);
    }
    [Test]
    public void AllScalarRowsAndSqlDmlWorkWithCreatedSchemaAndExistingIndexMaintenance()
    {
        Bind("CREATE TABLE events (id BIGINT NOT NULL, name TEXT, local DATETIME, instant DATETIMEZ, elapsed DURATION)").Execute();
        var table = _connection.OpenTable("events");
        var values = new Dictionary<string, CurioValue> { ["id"] = new CurioValue.Int64(long.MinValue), ["name"] = new CurioValue.Text("Dru's 👋; DROP TABLE events; --"),
            ["local"] = CurioTemporal.Parse("datetime", "2026-01-01T00:00:00.0000001"), ["instant"] = CurioTemporal.Parse("datetimez", "2026-01-01T00:00:00+05:45"),
            ["elapsed"] = new CurioValue.Duration(TimeSpan.FromTicks(-1)) };
        var id = SqlInsertBinder.Bind(_connection, Parse("INSERT INTO events VALUES (@id,@name,@local,@instant,@elapsed)"), values).Execute().RecordIds.Single();
        var index = _connection.Indexes.Create("ids", table.Definition.Id, "id");
        SqlUpdateBinder.Bind(_connection, Parse("UPDATE events SET id=9223372036854775807 WHERE id=@id"), new[] { KeyValuePair.Create("id", values["id"]) }).Execute();
        Assert.That(index.Find(new CurioValue.Int64(long.MaxValue)).Single().Id, Is.EqualTo(id));
        Reopen(); var row = SqlSelectBinder.Bind(_connection, Parse("SELECT * FROM events")).Execute().Single();
        Assert.That(row.Record.Values.Skip(1), Is.EqualTo(values.Values.Skip(1)));
        Assert.That(SqlDeleteBinder.Bind(_connection, Parse("DELETE FROM events WHERE id=9223372036854775807")).Execute().RecordIds.Single(), Is.EqualTo(id));
        Assert.That(_connection.OpenTable("events").Scan(), Is.Empty);
    }
    [Test]
    public void IfNotExistsIsCaseInsensitiveNoOpReturnsActualSchemaAndDoesNotInspectHeapRowsOrIndexes()
    {
        var original = Bind("CREATE TABLE People (id BIGINT NOT NULL)").Execute().Table;
        var table = _connection.OpenTable("people"); table.Insert(new CurioRecord(new CurioValue.Int64(1)));
        _connection.Indexes.Create("ids", original.Id, "id"); Reopen();
        using (var file = File.OpenWrite(Heap(1))) file.WriteByte(0);
        File.WriteAllText(Path.Combine(_path, "table-00000001.index-dirty"), "not an integrity certificate");
        var before = Snapshot(); var command = Bind("CREATE TABLE IF NOT EXISTS PEOPLE (different TEXT)");
        Assert.That(command.Explain().ExistingTableId, Is.EqualTo(1));
        Assert.That(command.Explain().Schema.Columns[0].Name, Is.EqualTo("different"));
        var result = command.Execute(); Assert.That(result.Created, Is.False); Assert.That(result.Table.Schema.Name, Is.EqualTo("People"));
        Assert.That(result.Table.Schema.Columns[0].Name, Is.EqualTo("id")); Unchanged(before);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
    }
    [TestCase(false)]
    [TestCase(true)]
    public void ExistenceIsRecheckedAtExecutionNotFrozenAtBind(bool conditional)
    {
        var command = Bind("CREATE TABLE " + (conditional ? "IF NOT EXISTS " : "") + "people (name TEXT)");
        Bind("CREATE TABLE PEOPLE (id BIGINT NOT NULL)").Execute(); var before = Snapshot();
        if (conditional)
        {
            var result = command.Execute(); Assert.That(result.Created, Is.False); Assert.That(result.Table.Schema.Columns.Single().Name, Is.EqualTo("id"));
        }
        else
        {
            var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False); Assert.That(error.CandidateTableId, Is.Null);
        }
        Unchanged(before); Assert.Throws<InvalidOperationException>(() => command.Execute());
    }
    [Test]
    public void DuplicateColumnsAndExistingNamesHaveExactSourceSpansAndNoWrites()
    {
        Bind("CREATE TABLE people (id BIGINT)").Execute(); var before = Snapshot();
        var sql = "CREATE TABLE people (id BIGINT)";
        var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.IndexOf("people", StringComparison.Ordinal), 6)));
        sql = "CREATE TABLE IF NOT EXISTS PEOPLE (id BIGINT, ID TEXT)";
        error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.LastIndexOf("ID", StringComparison.Ordinal), 2))); Unchanged(before);
    }
    [Test]
    public void InclusiveCatalogRecordLimitAnd64ColumnsFitOnNewCatalogPageWithOneFrame()
    {
        var result = Bind(Wide()).Execute(); Assert.That(result.Created, Is.True);
        Assert.That(new FileInfo(Catalog).Length, Is.EqualTo(2 * CurioPage.PageSize));
        Assert.That(result.Table.Schema.Columns.Count, Is.EqualTo(64));
        var bytes = File.ReadAllBytes(Catalog); var page = new CurioPage(1, bytes.AsMemory(CurioPage.PageSize, CurioPage.PageSize));
        Assert.That(page.ReadSlot(0).Length, Is.EqualTo(CurioRecordCodec.MaxEncodedSize));
        var table = _connection.OpenTable("wide"); var id = table.Insert(new CurioRecord(Enumerable.Repeat(CurioValue.Null, 64).ToArray()));
        Assert.That(_connection.BufferPool.Stats.Frames, Is.LessThanOrEqualTo(1)); Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        Reopen(); Assert.That(_connection.OpenTable("wide").Read(id).Values, Is.All.TypeOf<CurioValue.NullValue>());
    }
    [TestCase(false)]
    [TestCase(true)]
    public void OversizedDeclarationFailsBeforeBootstrapOrNoOpEvenIfExisting(bool existing)
    {
        if (existing) Bind("CREATE TABLE wide (id BIGINT)").Execute();
        var before = Snapshot(); var sql = Wide(9).Replace("CREATE TABLE", existing ? "CREATE TABLE IF NOT EXISTS" : "CREATE TABLE");
        var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain("4072")); Assert.That(error.Span, Is.EqualTo(Parse(sql).Span)); Unchanged(before);
        Assert.That(File.Exists(Heap(2)), Is.False);
    }
    [TestCase("table")]
    [TestCase("column")]
    [TestCase("type")]
    [TestCase("nullability")]
    [TestCase("empty")]
    [TestCase("columns")]
    public void HandBuiltAstStillEnforcesSchemaNamesTypesAndCount(string invalid)
    {
        var ast = (SqlCreateTableStatement)Parse("CREATE TABLE people (id BIGINT)");
        if (invalid == "table") ast = ast with { Table = ast.Table with { Text = "../escape" } };
        if (invalid == "column") ast = ast with { Columns = [ast.Columns[0] with { Name = ast.Columns[0].Name with { Text = new string('x', 65) } }] };
        if (invalid == "type") ast = ast with { Columns = [ast.Columns[0] with { Type = (SqlDataType)999 }] };
        if (invalid == "nullability") ast = ast with { Columns = [ast.Columns[0] with { Nullability = (SqlNullability)999 }] };
        if (invalid == "empty") ast = ast with { Columns = [] };
        if (invalid == "columns") ast = ast with { Columns = Enumerable.Repeat(ast.Columns[0], 65).ToImmutableArray() };
        var before = Snapshot(); Assert.Throws<SqlBindingException>(() => SqlCreateTableBinder.Bind(_connection, ast)); Unchanged(before);
    }
    [Test]
    public void WrongStatementsDoNotAcquireOrCreateStorage()
    {
        var before = Snapshot();
        Assert.Throws<SqlBindingException>(() => SqlCreateTableBinder.Bind(_connection, Parse("DROP TABLE people")));
        Assert.Throws<SqlBindingException>(() => SqlCreateTableBinder.Bind(_connection, Parse("SELECT id FROM people"))); Unchanged(before);
    }
    [Test]
    public void PublicPreflightDoesNotReserveIdsOrBootstrapAndChecksDuplicateAndCollisionWithoutTruncation()
    {
        var schema = new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64)); var before = Snapshot();
        Assert.That(_connection.Catalog.ValidateCreateTable(schema).Id, Is.EqualTo(1)); Unchanged(before);
        Bind("CREATE TABLE other (id BIGINT)").Execute(); before = Snapshot();
        Assert.That(_connection.Catalog.ValidateCreateTable(schema).Id, Is.EqualTo(2)); Unchanged(before);
        Assert.Throws<CurioException>(() => _connection.Catalog.ValidateCreateTable(new CurioTableSchema("OTHER", new CurioColumn("id", CurioColumnType.Text))));
        File.WriteAllBytes(Heap(2), [42]); before = Snapshot();
        Assert.Throws<IOException>(() => _connection.Catalog.ValidateCreateTable(schema)); Unchanged(before);
        Assert.That(File.ReadAllBytes(Heap(2)), Is.EqualTo(new byte[] { 42 }));
    }
    [Test]
    public void ActiveReadBlocksBindingAndExecutionIncludingNoOpsWithoutConsumingIds()
    {
        Bind("CREATE TABLE people (id BIGINT)").Execute(); var table = _connection.OpenTable("people"); table.Insert(new CurioRecord(new CurioValue.Int64(1)));
        var command = Bind("CREATE TABLE another (id BIGINT)"); var noOp = Bind("CREATE TABLE IF NOT EXISTS people (name TEXT)"); var before = Snapshot();
        using (var cursor = CurioQuery.TableScan(table).Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.Throws<SqlBindingException>(() => Bind("CREATE TABLE blocked (id BIGINT)"));
            foreach (var candidate in new[] { command, noOp })
            {
                var error = Assert.Throws<SqlCreateTableException>(() => candidate.Execute())!;
                Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False);
            }
            Unchanged(before);
        }
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        Assert.That(Bind("CREATE TABLE after_read (id BIGINT)").Execute().Table.Id, Is.EqualTo(2));
    }
    [Test]
    public void MissingHeapAfterBindingIsNeverRecreatedByIfNotExists()
    {
        Bind("CREATE TABLE people (id BIGINT)").Execute(); var command = Bind("CREATE TABLE IF NOT EXISTS people (name TEXT)");
        File.Delete(Heap(1)); var before = Snapshot();
        var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False); Unchanged(before);
        Assert.Throws<SqlBindingException>(() => Bind("CREATE TABLE IF NOT EXISTS people (name TEXT)"));
    }
    [TestCase("missing")]
    [TestCase("empty")]
    [TestCase("corrupt")]
    public void ChangedCatalogIsNotSilentlyRecreatedOrRepaired(string change)
    {
        Bind("CREATE TABLE people (id BIGINT)").Execute(); var command = Bind("CREATE TABLE another (name TEXT)");
        _connection.BufferPool.Clear();
        if (change == "missing") File.Delete(Catalog);
        if (change == "empty") File.WriteAllBytes(Catalog, []);
        if (change == "corrupt") using (var stream = File.OpenWrite(Catalog)) stream.WriteByte(0);
        var before = Snapshot(); var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False); Unchanged(before);
    }
    [Test]
    public void ClosedConnectionConsumesCommandAndKeepsDetachedPlan()
    {
        var command = Bind("CREATE TABLE people (id BIGINT)"); _connection.Dispose();
        var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
        Assert.That(error.InnerException, Is.TypeOf<ObjectDisposedException>()); Assert.That(error.DatabaseMayHaveChanged, Is.False);
        Assert.Throws<InvalidOperationException>(() => command.Execute()); Assert.That(command.Explain().Schema.Name, Is.EqualTo("people"));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void CandidateFileOrDirectoryCollisionAfterBindingFailsPreflightWithoutTruncation(bool directory)
    {
        Bind("CREATE TABLE anchor (id BIGINT)").Execute();
        var command = Bind("CREATE TABLE pending (id BIGINT)");
        if (directory) Directory.CreateDirectory(Heap(2)); else File.WriteAllBytes(Heap(2), [42]);
        var before = Snapshot(); var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("preflight")); Assert.That(error.DatabaseMayHaveChanged, Is.False);
        Assert.That(error.InnerException, Is.TypeOf<IOException>()); Unchanged(before);
        Assert.Throws<InvalidOperationException>(() => command.Execute());
        if (directory) Assert.That(Directory.Exists(Heap(2)), Is.True);
    }
    [Test]
    public void TableIdExhaustionDoesNotWrapAndStillAllowsValidExistingNoOp()
    {
        Bind("CREATE TABLE last_table (id BIGINT)").Execute(); _connection.BufferPool.Clear();
        using (var file = CurioFile.Open(Catalog))
        {
            var page = file.Read(0); var fields = CurioRecordCodec.Decode(page.ReadSlot(1).Span).Values.ToArray();
            fields[0] = new CurioValue.Int64(uint.MaxValue);
            page.UpdateSlot(1, CurioRecordCodec.Encode(new CurioRecord(fields))); file.Write(page); file.Flush();
        }
        File.Move(Heap(1), Heap(uint.MaxValue)); var before = Snapshot();
        var error = Assert.Throws<SqlBindingException>(() => Bind("CREATE TABLE exhausted (id BIGINT)"))!;
        Assert.That(error.Message, Does.Contain("ID limit")); Unchanged(before);
        var result = Bind("CREATE TABLE IF NOT EXISTS LAST_TABLE (different TEXT)").Execute();
        Assert.That(result.Created, Is.False); Assert.That(result.Table.Id, Is.EqualTo(uint.MaxValue)); Unchanged(before);
    }
    sealed class CatalogSource(string path) : ICurioPageSource
    {
        public bool FailWrites { get; set; }
        public bool SeedEmpty { get; set; }
        public Action? AfterWrite { get; set; }
        public string Identity => path;
        public Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
        {
            if (SeedEmpty && !File.Exists(path)) return Task.FromResult(new CurioPage(page, CurioPage.CreatePageMemory(page)));
            using var file = CurioFile.Open(path); return Task.FromResult(file.Read(page));
        }
        public Task WriteAsync(CurioPage page, CancellationToken ct = default)
        {
            if (FailWrites) throw new IOException("injected catalog write failure");
            using (var file = CurioFile.Open(path)) { file.Write(page); file.Flush(); }
            AfterWrite?.Invoke(); return Task.CompletedTask;
        }
        public Task FlushAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    [Test]
    public void FailedCatalogWriteCanLeaveHeapAndDirtyUnacknowledgedDefinitionThatFlushesLater()
    {
        Reopen(64); Bind("CREATE TABLE anchor (id BIGINT)").Execute(); var command = Bind("CREATE TABLE pending (name TEXT)");
        _connection.BufferPool.Clear(); var source = new CatalogSource(Catalog) { FailWrites = true };
        using (_connection.BufferPool.Pin(source, 0)) { }
        var before = File.ReadAllBytes(Catalog);
        try
        {
            var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
            Assert.That(error.Phase, Is.EqualTo("create")); Assert.That(error.CandidateTableId, Is.EqualTo(2)); Assert.That(error.DatabaseMayHaveChanged, Is.True);
            Assert.That(error.Span, Is.EqualTo(Parse("CREATE TABLE pending (name TEXT)").Span));
            Assert.That(new FileInfo(Heap(2)).Length, Is.Zero); Assert.That(File.ReadAllBytes(Catalog), Is.EqualTo(before));
            Assert.That(_connection.BufferPool.Stats.DirtyFrames, Is.EqualTo(1)); Assert.Throws<InvalidOperationException>(() => command.Execute());
            source.FailWrites = false; _connection.Flush(); Reopen();
            var actual = _connection.OpenTable("pending"); Assert.That(actual.Definition.Id, Is.EqualTo(2));
            Assert.That(Bind("CREATE TABLE IF NOT EXISTS pending (different BIGINT)").Execute().Created, Is.False);
        }
        finally { source.FailWrites = false; _connection.Flush(); }
    }
    [Test]
    public void FailureAfterBootstrapCanLeaveRootButNoTableAndReportsConservativeCandidateIdentity()
    {
        Reopen(64); var source = new CatalogSource(Catalog) { SeedEmpty = true };
        using (_connection.BufferPool.Pin(source, 0)) { }
        source.AfterWrite = () => { source.AfterWrite = null; Directory.CreateDirectory(Heap(1)); };
        var command = Bind("CREATE TABLE people (id BIGINT)");
        var error = Assert.Throws<SqlCreateTableException>(() => command.Execute())!;
        Assert.That(error.Phase, Is.EqualTo("create")); Assert.That(error.DatabaseMayHaveChanged, Is.True); Assert.That(error.CandidateTableId, Is.EqualTo(1));
        Assert.That(new FileInfo(Catalog).Length, Is.EqualTo(CurioPage.PageSize)); Assert.That(_connection.Catalog.ListTables(), Is.Empty);
        Assert.That(Directory.Exists(Heap(1)), Is.True); Assert.Throws<InvalidOperationException>(() => command.Execute());
        Directory.Delete(Heap(1)); Assert.That(Bind("CREATE TABLE people (id BIGINT)").Execute().Created, Is.True);
    }
    [Test]
    public void CliCreateExplainNoOpAndSubsequentDmlUseAnExplicitDatabase()
    {
        _connection.Dispose(); var before = Snapshot();
        var explained = Cli(_path, "sql", "create", "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)", "--explain");
        Assert.That(explained.Code, Is.Zero, explained.Error); Unchanged(before); Assert.That(File.Exists(Catalog), Is.False);
        using var plan = JsonDocument.Parse(explained.Output); Assert.That(plan.RootElement.GetProperty("plan").GetProperty("kind").GetString(), Is.EqualTo("CreateTable"));
        var created = Cli(_path, "sql", "create", "CREATE TABLE people (id BIGINT NOT NULL, name TEXT)"); Assert.That(created.Code, Is.Zero, created.Error);
        using var json = JsonDocument.Parse(created.Output); Assert.That(json.RootElement.GetProperty("created").GetBoolean(), Is.True);
        Assert.That(Cli(_path, "sql", "insert", "INSERT INTO people (id) VALUES (1)").Code, Is.Zero);
        before = Snapshot(); var noop = Cli(_path, "sql", "create", "CREATE TABLE IF NOT EXISTS PEOPLE (different TEXT)"); Assert.That(noop.Code, Is.Zero, noop.Error);
        using var existing = JsonDocument.Parse(noop.Output); Assert.That(existing.RootElement.GetProperty("created").GetBoolean(), Is.False); Unchanged(before);
        Assert.That(Cli(_path, "sql", "create", "CREATE TABLE people (id BIGINT)").Code, Is.EqualTo(1)); Unchanged(before);
        var unopened = Path.Combine(_path, "never-open");
        Assert.That(Cli(unopened, "sql", "execute", "CREATE TABLE people (id BIGINT)").Code, Is.EqualTo(2)); Assert.That(Directory.Exists(unopened), Is.False);
    }
    [TestCase("CREATE TABLE people ()", "")]
    [TestCase("CREATE TABLE people (id VARCHAR)", "")]
    [TestCase("CREATE TABLE people (id CHAR(5))", "")]
    [TestCase("CREATE TABLE people (id BIGINT DEFAULT 1)", "")]
    [TestCase("CREATE TABLE people (id BIGINT)", "--all")]
    [TestCase("CREATE TABLE people (id BIGINT)", "--explain --explain")]
    [TestCase("CREATE TABLE people (id BIGINT)", "--param id int64:1")]
    [TestCase("DROP TABLE people", "")]
    [TestCase("SELECT id FROM people", "")]
    [TestCase("CREATE TABLE people (id BIGINT); DELETE FROM people", "")]
    public void CliSyntaxAndUsageErrorsNeverOpenStorage(string sql, string options)
    {
        var unopened = Path.Combine(_path, "never-open");
        var result = Cli([unopened, "sql", "create", sql, .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty); Assert.That(Directory.Exists(unopened), Is.False);
    }
}
