using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlSelectTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _table = null!;
    static CurioRecord Row(long id, long? score, string name = "Ada") => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, new CurioValue.Text(name));
    static SqlStatement Parse(string sql)
    {
        var result = SqlParser.Parse(sql);
        Assert.That(result.Success, Is.True, result.Error?.ToString());
        return result.Value;
    }
    CurioQuery Bind(string sql) => SqlSelectBinder.Bind(_connection, Parse(sql));
    static long[] Ids(CurioQuery query) => query.Execute().Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value).ToArray();
    static (int Code, string Output, string Error) Cli(params string[] args)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }
    [SetUp]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), "curio-select-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Seed()
    {
        _table.Insert(Row(1, 10)); _table.Insert(Row(2, null, "Bob"));
        _table.Insert(Row(3, 20, "Dru's 👋")); _table.Insert(Row(4, 10));
    }

    [Test]
    public void SingleTableProjectionPreservesDuplicatesSchemaNullabilityAndLineage()
    {
        Seed();
        var query = Bind("SELECT P.score AS points, p.name AS person FROM PEOPLE AS p WHERE p.score = 10");
        Assert.That(query.Columns.Select(column => column.Name), Is.EqualTo(new[] { "points", "person" }));
        Assert.That(query.Columns.Select(column => column.Type), Is.EqualTo(new[] { CurioColumnType.Int64, CurioColumnType.Text }));
        Assert.That(query.Columns.Select(column => column.IsNullable), Is.EqualTo(new[] { true, false }));
        var rows = query.Execute().ToArray();
        Assert.That(rows, Has.Length.EqualTo(2));
        Assert.That(rows[0].Record.Values, Is.EqualTo(rows[1].Record.Values));
        Assert.That(rows.Select(row => row.SourceId), Is.EqualTo(_table.Scan().Where(row => row.Record.Values[0] is CurioValue.Int64 { Value: 1 or 4 }).Select(row => row.Id)));
        foreach (var row in rows) Assert.That(row.SourceIds, Is.EqualTo(new[] { row.SourceId }));
        var plan = query.Explain();
        Assert.That(plan.Kind, Is.EqualTo("Project"));
        Assert.That(plan.Inputs.Single().Kind, Is.EqualTo("Filter"));
        Assert.That(plan.Inputs.Single().Inputs.Single().Kind, Is.EqualTo("TableScan"));
        Assert.That(plan.Description, Does.Contain("points"));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }

    [TestCase("id = 1", new long[] { 1 })]
    [TestCase("id != 2", new long[] { 1, 3, 4 })]
    [TestCase("id <> 2", new long[] { 1, 3, 4 })]
    [TestCase("id < 3", new long[] { 1, 2 })]
    [TestCase("id <= 3", new long[] { 1, 2, 3 })]
    [TestCase("id > 3", new long[] { 4 })]
    [TestCase("id >= 3", new long[] { 3, 4 })]
    [TestCase("score = NULL", new long[] { })]
    [TestCase("NOT (score = NULL)", new long[] { })]
    [TestCase("score IS NULL", new long[] { 2 })]
    [TestCase("score IS NOT NULL", new long[] { 1, 3, 4 })]
    [TestCase("score = 10 OR score IS NULL AND id = 3", new long[] { 1, 4 })]
    [TestCase("(score = 10 OR score IS NULL) AND id < 3", new long[] { 1, 2 })]
    [TestCase("score = NULL OR id = 2", new long[] { 2 })]
    [TestCase("score = NULL AND FALSE", new long[] { })]
    [TestCase("NOT (score < 20) AND TRUE", new long[] { 3 })]
    [TestCase("name = 'Dru''s 👋'", new long[] { 3 })]
    [TestCase("id = id", new long[] { 1, 2, 3, 4 })]
    [TestCase("NULL IS NULL", new long[] { 1, 2, 3, 4 })]
    public void WhereUsesExecutorComparisonAndThreeValuedBooleanSemantics(string predicate, long[] expected)
    {
        Seed(); Assert.That(Ids(Bind("SELECT id FROM people WHERE " + predicate)), Is.EqualTo(expected));
    }

    [TestCase("*")]
    [TestCase("people.*")]
    [TestCase("people.id, people.score, people.name")]
    public void WildcardsAndUnaliasedQualifiedColumnsUseSchemaOrderAndCanonicalNames(string projection)
    {
        Seed(); var query = Bind("SELECT " + projection + " FROM people");
        Assert.That(query.Columns.Select(column => column.Name), Is.EqualTo(new[] { "id", "score", "name" }));
        Assert.That(query.Execute().Select(row => row.Record.Values), Is.EqualTo(_table.Scan().Select(row => row.Record.Values)));
        Assert.That(Bind("SELECT p.* FROM people p").Columns, Is.EqualTo(query.Columns));
    }

    [Test]
    public void LiteralProjectionIsExplicitlyNamedAndConvertsIntegersExactly()
    {
        Seed(); var query = Bind("SELECT -9223372036854775808 AS low, +09223372036854775807 AS high, '👋' AS label, NULL AS absent FROM people");
        var values = query.Execute().First().Record.Values;
        Assert.That(values, Is.EqualTo(new CurioValue[] { new CurioValue.Int64(long.MinValue), new CurioValue.Int64(long.MaxValue), new CurioValue.Text("👋"), CurioValue.Null }));
        Assert.That(query.Columns.Select(column => column.IsNullable), Is.EqualTo(new[] { false, false, false, true }));
        Assert.That(query.Columns[3].Type, Is.Null);
    }

    [TestCase("SELECT missing FROM people", "missing", "Unknown column")]
    [TestCase("SELECT id FROM missing", "missing", "Unknown table")]
    [TestCase("SELECT x.id FROM people p", "x", "Unknown table qualifier")]
    [TestCase("SELECT people.id FROM PEOPLE p", "people", "Unknown table qualifier")]
    [TestCase("SELECT x.* FROM people", "x", "Unknown table qualifier")]
    [TestCase("SELECT id AS x, score AS X FROM people", "X", "Duplicate output name")]
    [TestCase("SELECT *, id FROM people", "id", "Duplicate output name")]
    [TestCase("SELECT 1 FROM people", "1", "explicit output alias")]
    [TestCase("SELECT id FROM people WHERE FALSE AND missing = 1", "missing", "Unknown column")]
    [TestCase("SELECT id FROM people WHERE TRUE OR id = '1'", "id = '1'", "same scalar type")]
    [TestCase("SELECT id AS person FROM people WHERE person = 1", "person", "Unknown column")]
    [TestCase("SELECT 9223372036854775808 AS big FROM people", "9223372036854775808", "int64 range")]
    [TestCase("SELECT -9223372036854775809 AS big FROM people", "-9223372036854775809", "int64 range")]
    [TestCase("SELECT id FROM people WHERE id = 9223372036854775808", "9223372036854775808", "int64 range")]
    [TestCase("SELECT @value AS value FROM people", "@value", "Missing parameter binding")]
    [TestCase("SELECT id FROM people WHERE id = @id", "@id", "Missing parameter binding")]
    [TestCase("SELECT id FROM people LIMIT 2147483648", "2147483648", "LIMIT must")]
    [TestCase("SELECT id FROM people ORDER BY missing LIMIT 0", "missing", "Unknown column")]
    [TestCase("SELECT id FROM people p JOIN people q ON TRUE", "id", "Ambiguous column")]
    [TestCase("DELETE FROM people", "DELETE FROM people", "Only SELECT")]
    public void BindingFailsBeforeRowsEvenForEmptyTablesWithExactUtf16Spans(string sql, string target, string message)
    {
        var exception = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(exception.Message, Does.Contain(message));
        Assert.That(exception.Span, Is.EqualTo(new PegSpan(sql.LastIndexOf(target, StringComparison.Ordinal), target.Length)));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _table.Insert(Row(1, 10)); // A binding failure cannot leave an active read scope.
    }

    [Test]
    public void ExpandedProjectionAndPredicateDepthAreBounded()
    {
        var wide = _connection.Catalog.CreateTable(new CurioTableSchema("wide", Enumerable.Range(0, 64)
            .Select(i => new CurioColumn("c" + i, CurioColumnType.Int64)).ToArray()));
        Assert.That(Bind("SELECT * FROM wide").Columns, Has.Count.EqualTo(64));
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT *, 1 AS extra FROM wide"))!.Message, Does.Contain("64"));
        // Legal parser input, but the executor's predicate-tree depth budget still applies.
        var deep = "SELECT id FROM people WHERE NOT (" + string.Join(" OR ", Enumerable.Repeat("id=1", 32)) + ")";
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind(deep))!.Message, Does.Contain("depth"));
    }

    [Test]
    public void TemporalColumnsRetainTypesAndCompareUsingEngineSemantics()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("times",
            new CurioColumn("local_a", CurioColumnType.DateTime), new CurioColumn("local_b", CurioColumnType.DateTime),
            new CurioColumn("zone_a", CurioColumnType.DateTimeZ), new CurioColumn("zone_b", CurioColumnType.DateTimeZ),
            new CurioColumn("elapsed_a", CurioColumnType.Duration), new CurioColumn("elapsed_b", CurioColumnType.Duration)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T00:00:00");
        table.Insert(new CurioRecord(local, local, CurioTemporal.Parse("datetimez", "2026-01-01T00:00:00Z"),
            CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00"), new CurioValue.Duration(TimeSpan.FromTicks(-1)), new CurioValue.Duration(TimeSpan.Zero)));
        var query = Bind("SELECT * FROM times WHERE local_a=local_b AND zone_a=zone_b AND elapsed_a<elapsed_b");
        Assert.That(query.Execute().Single().Record.Values, Is.EqualTo(table.Scan().Single().Record.Values));
        Assert.That(query.Columns.Select(column => column.Type), Is.EqualTo(table.Schema.Columns.Select(column => (CurioColumnType?)column.Type)));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT * FROM times WHERE local_a=zone_a"));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT * FROM times WHERE elapsed_a=0"));
    }

    [Test]
    public void BoundPlansAreReusableNotSnapshotsAndInheritCursorOwnership()
    {
        Seed(); var query = Bind("SELECT id FROM people p WHERE p.score IS NOT NULL");
        Assert.That(Ids(query), Is.EqualTo(new long[] { 1, 3, 4 }));
        var cursor = query.Execute().GetEnumerator();
        try
        {
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _table.Insert(Row(5, 1)));
            Assert.Throws<CurioException>(() => _connection.Dispose());
        }
        finally { cursor.Dispose(); }
        _table.Insert(Row(5, 1));
        Assert.That(Ids(query), Is.EqualTo(new long[] { 1, 3, 4, 5 }));
        _connection.Dispose();
        Assert.That(query.Explain().Kind, Is.EqualTo("Project"));
        Assert.Throws<ObjectDisposedException>(() => query.Execute().ToArray());
    }

    [Test]
    public void BindingAndExplainNeverReadRowsAndReadFailuresReleaseScopesWithoutPartialCliJson()
    {
        _table.Insert(Row(1, 1, new string('x', 3000))); _table.Insert(Row(2, 2, new string('y', 3000)));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        {
            var page = file.Read(1); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush();
        }
        _connection.BufferPool.Clear();
        var query = Bind("SELECT id FROM people");
        Assert.That(query.Explain().Kind, Is.EqualTo("Project"));
        foreach (var row in query.Execute()) { Assert.That(row.SourceId.Page, Is.Zero); break; }
        Assert.Throws<CurioException>(() => query.Execute().ToArray());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _connection.Catalog.CreateTable(new CurioTableSchema("after_error", new CurioColumn("id", CurioColumnType.Int64)));
        _connection.Dispose();
        Assert.That(Cli(_path, "sql", "execute", "SELECT id FROM people", "--explain").Code, Is.Zero);
        var failed = Cli(_path, "sql", "execute", "SELECT id FROM people");
        Assert.That(failed.Code, Is.EqualTo(1)); Assert.That(failed.Output, Is.Empty);
    }

    [Test]
    public void CliExecutesAndExplainsWithoutChangingAnyDatabaseBytes()
    {
        Seed(); _connection.Dispose();
        var before = Directory.GetFiles(_path).ToDictionary(path => path, File.ReadAllBytes);
        var sql = "SELECT name AS person, id FROM people WHERE score = 10";
        var result = Cli(_path, "sql", "execute", sql);
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.That(json.RootElement.GetProperty("rows").GetArrayLength(), Is.EqualTo(2));
        Assert.That(json.RootElement.GetProperty("rows")[0].GetProperty("values")[1].GetProperty("value").GetString(), Is.EqualTo("1"));
        Assert.That(json.RootElement.GetProperty("columns")[0].GetProperty("name").GetString(), Is.EqualTo("person"));
        var explain = Cli(_path, "sql", "execute", sql, "--explain");
        Assert.That(explain.Code, Is.Zero, explain.Error);
        using var plan = JsonDocument.Parse(explain.Output);
        Assert.That(plan.RootElement.TryGetProperty("rows", out _), Is.False);
        var invalid = Cli(_path, "sql", "execute", "SELECT missing FROM people");
        Assert.That(invalid.Code, Is.EqualTo(1)); Assert.That(invalid.Output, Is.Empty); Assert.That(invalid.Error, Does.Contain("offset"));
        Assert.That(Directory.GetFiles(_path).Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
    }

    [TestCase("SELECT id FROM people WHERE")]
    [TestCase("DELETE FROM people")]
    [TestCase("DROP TABLE people")]
    public void CliRejectsSyntaxAndMutationsBeforeOpeningDirectory(string sql)
    {
        var unopened = Path.Combine(_path, "not-opened");
        var result = Cli(unopened, "sql", "execute", sql);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty);
        Assert.That(Directory.Exists(unopened), Is.False);
        Assert.That(Cli(unopened, "sql", "execute", "SELECT id FROM people", "--bad").Code, Is.EqualTo(2));
        Assert.That(Directory.Exists(unopened), Is.False);
    }

    [Test]
    public void BindingNamesAreOrdinalIgnoreCaseNotCurrentCultureAndParserRemainsIndependent()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Seed(); Assert.That(Ids(Bind("SELECT ID FROM PEOPLE WHERE ID=1")), Is.EqualTo(new long[] { 1 }));
        }
        finally { CultureInfo.CurrentCulture = prior; }
        Assert.That(typeof(SqlParser).Assembly.GetReferencedAssemblies().Any(name => name.Name == "ACM.Curio"), Is.False);
        Assert.That(typeof(CurioConnection).Assembly.GetReferencedAssemblies().Any(name => name.Name!.StartsWith("ACM.Curio.Sql", StringComparison.Ordinal)), Is.False);
    }
}
