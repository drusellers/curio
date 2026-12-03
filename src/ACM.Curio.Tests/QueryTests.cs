using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class QueryTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _table = null!;
    static CurioScalarExpression.Column Col(string name) => new(name);
    static CurioScalarExpression.Literal Lit(CurioValue value) => new(value);
    static CurioPredicate Compare(string name, CurioComparison op, long value) => new CurioPredicate.Compare(Col(name), op, Lit(new CurioValue.Int64(value)));
    static CurioRecord Row(long id, long? score, string name = "value") => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, new CurioValue.Text(name));
    static CurioTableSchema Schema(string name) => new(name, new CurioColumn("id", CurioColumnType.Int64),
        new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text));
    [SetUp]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), "curio-query-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(Schema("people"));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Seed() { _table.Insert(Row(1, null, "first")); _table.Insert(Row(2, 10, "second")); _table.Insert(Row(3, 20, "third")); }
    static long[] Ids(IEnumerable<CurioQueryRow> rows) => rows.Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value).ToArray();

    [TestCase(CurioComparison.Equal, "2")]
    [TestCase(CurioComparison.NotEqual, "3")]
    [TestCase(CurioComparison.Less, "")]
    [TestCase(CurioComparison.LessOrEqual, "2")]
    [TestCase(CurioComparison.Greater, "3")]
    [TestCase(CurioComparison.GreaterOrEqual, "2,3")]
    public void ComparisonsExcludeUnknownAndUseTheSelectedOperator(CurioComparison op, string expected)
    {
        Seed();
        var ids = Ids(CurioQuery.TableScan(_table).Where(Compare("score", op, 10)).Execute());
        Assert.That(ids, Is.EqualTo(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(value => long.Parse(value, System.Globalization.CultureInfo.InvariantCulture))));
        Assert.That(ids, Does.Not.Contain(1L));
    }

    [Test]
    public void ColumnComparisonsAndOrdinalTextDoNotUseClrRepresentationEquality()
    {
        _table.Insert(Row(1, null, "Z")); _table.Insert(Row(2, 10, "a")); _table.Insert(Row(3, 20, "é"));
        var source = CurioQuery.TableScan(_table);
        var columns = new CurioPredicate.Compare(Col("score"), CurioComparison.Greater, Col("id"));
        Assert.That(Ids(source.Where(columns).Execute()), Is.EqualTo(new long[] { 2, 3 }));
        var ordinal = new CurioPredicate.Compare(Col("name"), CurioComparison.Less, Lit(new CurioValue.Text("a")));
        Assert.That(Ids(source.Where(ordinal).Execute()), Is.EqualTo(new long[] { 1 }));
    }

    [Test]
    public void NullComparisonsAreUnknownAndIsNullIsExplicit()
    {
        Seed(); var query = CurioQuery.TableScan(_table);
        var equalNull = new CurioPredicate.Compare(Col("score"), CurioComparison.Equal, Lit(CurioValue.Null));
        Assert.That(query.Where(equalNull).Execute(), Is.Empty);
        Assert.That(query.Where(new CurioPredicate.Not(equalNull)).Execute(), Is.Empty);
        Assert.That(Ids(query.Where(new CurioPredicate.IsNull(Col("SCORE"))).Execute()), Is.EqualTo(new long[] { 1 }));
        Assert.That(Ids(query.Where(new CurioPredicate.IsNull(Col("score"), true)).Execute()), Is.EqualTo(new long[] { 2, 3 }));
    }

    [TestCase(CurioTruth.False, CurioTruth.False, CurioTruth.False, CurioTruth.False)]
    [TestCase(CurioTruth.False, CurioTruth.True, CurioTruth.False, CurioTruth.True)]
    [TestCase(CurioTruth.False, CurioTruth.Unknown, CurioTruth.False, CurioTruth.Unknown)]
    [TestCase(CurioTruth.True, CurioTruth.False, CurioTruth.False, CurioTruth.True)]
    [TestCase(CurioTruth.True, CurioTruth.True, CurioTruth.True, CurioTruth.True)]
    [TestCase(CurioTruth.True, CurioTruth.Unknown, CurioTruth.Unknown, CurioTruth.True)]
    [TestCase(CurioTruth.Unknown, CurioTruth.False, CurioTruth.False, CurioTruth.Unknown)]
    [TestCase(CurioTruth.Unknown, CurioTruth.True, CurioTruth.Unknown, CurioTruth.True)]
    [TestCase(CurioTruth.Unknown, CurioTruth.Unknown, CurioTruth.Unknown, CurioTruth.Unknown)]
    public void ThreeValuedAndOrNotAreExplicit(CurioTruth left, CurioTruth right, CurioTruth andExpected, CurioTruth orExpected)
    {
        _table.Insert(Row(1, null)); var query = CurioQuery.TableScan(_table);
        CurioTruth Evaluate(CurioPredicate expression)
        {
            if (query.Where(expression).Execute().Any()) return CurioTruth.True;
            return query.Where(new CurioPredicate.Not(expression)).Execute().Any() ? CurioTruth.False : CurioTruth.Unknown;
        }
        var a = new CurioPredicate.Constant(left); var b = new CurioPredicate.Constant(right);
        Assert.That(Evaluate(new CurioPredicate.And(a, b)), Is.EqualTo(andExpected));
        Assert.That(Evaluate(new CurioPredicate.Or(a, b)), Is.EqualTo(orExpected));
    }

    [Test]
    public void BindingRejectsInvalidTypesNamesAliasesAndLimitsEvenWithNoRows()
    {
        var query = CurioQuery.TableScan(_table);
        var mismatch = new CurioPredicate.Compare(Col("score"), CurioComparison.Equal, Lit(new CurioValue.Text("10")));
        Assert.Throws<CurioException>(() => query.Limit(0).Where(mismatch));
        Assert.Throws<CurioException>(() => query.Where(new CurioPredicate.And(new CurioPredicate.Constant(CurioTruth.False), mismatch)));
        Assert.Throws<CurioException>(() => query.SelectColumns("missing"));
        Assert.Throws<CurioException>(() => query.Select(new CurioProjection("x", Col("id")), new CurioProjection("X", Col("name"))));
        Assert.Throws<CurioException>(() => query.Select());
        Assert.Throws<CurioException>(() => query.Limit(-1));
        Assert.Throws<CurioException>(() => query.Where(new CurioPredicate.Compare(Col("id"), (CurioComparison)99, Lit(CurioValue.Null))));
        Assert.Throws<ArgumentNullException>(() => query.Where(null!));
        Assert.Throws<ArgumentNullException>(() => query.Select(new CurioProjection("bad", Lit(null!))));
    }

    [Test]
    public void ProjectionIsOrderedImmutableAndPreservesSourceIdentity()
    {
        var id = _table.Insert(Row(1, 10, "original"));
        var original = CurioQuery.TableScan(_table);
        CurioProjection[] projection = [new("label", Col("name")), new("empty", Lit(CurioValue.Null)), new("number", Lit(new CurioValue.Int64(7)))];
        var query = original.Select(projection).Where(Compare("NUMBER", CurioComparison.Equal, 7));
        projection[0] = new CurioProjection("changed", Col("id"));
        Assert.That(original.Columns.Count, Is.EqualTo(3));
        Assert.That(query.Columns.Select(column => column.Name), Is.EqualTo(new[] { "label", "empty", "number" }));
        Assert.That(query.Columns[1].Type, Is.Null); Assert.That(query.Columns[1].IsNullable, Is.True);
        var result = query.Execute().Single();
        Assert.That(result.SourceId, Is.EqualTo(id));
        Assert.That(result.Record.Values, Is.EqualTo(new CurioRecord(new CurioValue.Text("original"), CurioValue.Null, new CurioValue.Int64(7)).Values));
        _table.Update(id, Row(2, null, "changed later"));
        Assert.That(result.Record.Values[0], Is.EqualTo(new CurioValue.Text("original")));
        Assert.Throws<CurioException>(() => query.Where(Compare("id", CurioComparison.Equal, 1)));
    }

    [Test]
    public void OperatorOrderIsNotSilentlyRewrittenAndExplainDoesNotScan()
    {
        Seed(); var source = CurioQuery.TableScan(_table);
        var condition = Compare("score", CurioComparison.Greater, 5);
        Assert.That(source.Limit(1).Where(condition).Execute(), Is.Empty);
        Assert.That(Ids(source.Where(condition).Limit(1).Execute()), Is.EqualTo(new long[] { 2 }));
        var query = source.Where(condition).SelectColumns("name").Limit(2);
        var before = _connection.BufferPool.Stats.Reads;
        var plan = query.Explain();
        Assert.That(plan.Kind, Is.EqualTo("Limit")); Assert.That(plan.Inputs[0].Kind, Is.EqualTo("Project"));
        Assert.That(plan.Inputs[0].Inputs[0].Kind, Is.EqualTo("Filter"));
        Assert.That(plan.Inputs[0].Inputs[0].Inputs[0].Kind, Is.EqualTo("TableScan"));
        Assert.That(_connection.BufferPool.Stats.Reads, Is.EqualTo(before));
    }

    [Test]
    public void TableLimitDoesNotPrefetchNextPageAndZeroDoesNotPullInput()
    {
        for (var i = 0; i < 5; i++) _table.Insert(Row(i, i, new string('x', 3000)));
        var query = CurioQuery.TableScan(_table); _connection.BufferPool.Clear();
        var before = _connection.BufferPool.Stats.Reads;
        Assert.That(query.Limit(0).Execute(), Is.Empty);
        Assert.That(_connection.BufferPool.Stats.Reads, Is.EqualTo(before));
        Assert.That(query.Limit(1).Execute().Single().Record.Values[0], Is.EqualTo(new CurioValue.Int64(0)));
        Assert.That(_connection.BufferPool.Stats.Reads - before, Is.EqualTo(1));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _table.Insert(Row(10, 10)); // Finished limit released the source guard.
    }

    [Test]
    public void ActiveCursorBlocksManagedMutationsAndCloseButHoldsNoPins()
    {
        Seed(); var primary = _connection.Append(); var index = _connection.Indexes.Create("scores", 1, "score");
        var cursor = CurioQuery.TableScan(_table).Execute().GetEnumerator();
        try
        {
            Assert.That(cursor.MoveNext(), Is.True); var id = cursor.Current.SourceId;
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _table.Insert(Row(4, 40)));
            Assert.Throws<CurioException>(() => _table.Update(id, Row(4, 40)));
            Assert.Throws<CurioException>(() => _table.Delete(id));
            Assert.Throws<CurioException>(() => _connection.Catalog.CreateTable(Schema("blocked")));
            Assert.Throws<CurioException>(() => _connection.Indexes.Create("blocked", 1, "id"));
            Assert.Throws<CurioException>(() => _connection.Indexes.RebuildTable(1));
            Assert.Throws<CurioException>(() => _connection.Append());
            Assert.Throws<CurioException>(() => _connection.Write(primary));
            Assert.Throws<CurioException>(() => _connection.PinPage(0));
            Assert.Throws<CurioException>(() => _connection.Dispose());
            Assert.That(index.Find(new CurioValue.Int64(10)).Count, Is.EqualTo(1)); // Nested read cursor is allowed.
        }
        finally { cursor.Dispose(); }
        _table.Insert(Row(4, 40));
    }

    [Test]
    public void ErrorsAndEarlyBreakReleaseReadScopesAndUnconsumedCorruptionIsNotRead()
    {
        _table.Insert(Row(1, 1, new string('x', 3000))); _table.Insert(Row(2, 2, new string('x', 3000)));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(1); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear();
        var query = CurioQuery.TableScan(_table);
        Assert.That(query.Limit(1).Execute().Single().SourceId.Page, Is.Zero);
        foreach (var row in query.Execute()) { Assert.That(row.SourceId.Page, Is.Zero); break; }
        Assert.Throws<CurioException>(() => query.Execute().ToArray());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _connection.Catalog.CreateTable(Schema("after_error"));
    }

    [Test]
    public void IndexScansAreLazyAndMatchTablePredicatesWithoutLosingDuplicates()
    {
        Seed(); _table.Insert(Row(4, 10)); var index = _connection.Indexes.Create("scores", 1, "score");
        var predicate = Compare("score", CurioComparison.GreaterOrEqual, 10);
        var scan = CurioQuery.TableScan(_table).Where(predicate);
        var indexed = CurioQuery.IndexScan(_table, index, new CurioValue.Int64(10)).Where(predicate);
        Assert.That(Ids(indexed.Execute()).Order(), Is.EqualTo(Ids(scan.Execute()).Order()));
        Assert.That(indexed.Explain().Inputs[0].Kind, Is.EqualTo("IndexScan"));
        Assert.That(CurioQuery.IndexScan(_table, index).Where(new CurioPredicate.IsNull(Col("score"))).Execute(), Is.Empty);
        Assert.That(CurioQuery.TableScan(_table).Where(new CurioPredicate.IsNull(Col("score"))).Execute().Count(), Is.EqualTo(1));
        Assert.That(indexed.Limit(1).Execute().Count(), Is.EqualTo(1));
        _table.Insert(Row(5, 11)); // Index limit closed its cursor, so rebuild is permitted.
    }

    [Test]
    public void IndexLimitAvoidsFetchingLaterRowsAndChecksDirtyStateWhenPulled()
    {
        for (var i = 0; i < 6; i++) _table.Insert(Row(i, i, new string('x', 3000)));
        var index = _connection.Indexes.Create("scores", 1, "score");
        var query = CurioQuery.IndexScan(_table, index);
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(5); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear();
        Assert.That(query.Limit(1).Execute().Single().SourceId.Page, Is.Zero);
        Assert.Throws<CurioException>(() => query.Execute().ToArray());
        File.WriteAllText(Path.Combine(_path, "table-00000001.index-dirty"), "fault injection");
        Assert.Throws<CurioException>(() => query.Limit(1).Execute().ToArray());
        _connection.Catalog.CreateTable(Schema("read_scope_released"));
    }

    [Test]
    public void AccessPathsCannotCrossTableOrDatabaseIdentities()
    {
        var other = _connection.Catalog.CreateTable(Schema("other"));
        var index = _connection.Indexes.Create("other_index", other.Definition.Id, "id");
        Assert.Throws<CurioException>(() => CurioQuery.IndexScan(_table, index));
        var elsewhere = _path + "-other";
        try
        {
            using var connection = CurioConnection.Open("Data Source=" + elsewhere);
            var table = connection.Catalog.CreateTable(Schema("people"));
            var foreign = connection.Indexes.Create("same_numeric_table_id", table.Definition.Id, "id");
            Assert.Throws<CurioException>(() => CurioQuery.IndexScan(_table, foreign));
        }
        finally { Directory.Delete(elsewhere, true); }
    }

    [Test]
    public void TemporalComparisonsAgreeWithIndexInstantSemanticsAndRejectMixedTypes()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("times", new CurioColumn("instant", CurioColumnType.DateTimeZ),
            new CurioColumn("local", CurioColumnType.DateTime), new CurioColumn("elapsed", CurioColumnType.Duration)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T09:00:00");
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45"), local, new CurioValue.Duration(TimeSpan.FromTicks(-1))));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00"), local, new CurioValue.Duration(TimeSpan.FromTicks(1))));
        var instant = CurioTemporal.Parse("datetimez", "2026-01-01T00:00:00Z");
        var predicate = new CurioPredicate.Compare(Col("instant"), CurioComparison.Equal, Lit(instant));
        var index = _connection.Indexes.Create("instants", table.Definition.Id, "instant");
        Assert.That(CurioQuery.TableScan(table).Where(predicate).Execute().Count(), Is.EqualTo(2));
        Assert.That(CurioQuery.IndexScan(table, index, instant, instant).Execute().Count(), Is.EqualTo(2));
        Assert.That(CurioQuery.TableScan(table).Where(new CurioPredicate.Compare(Col("elapsed"), CurioComparison.Less, Lit(new CurioValue.Duration(TimeSpan.Zero)))).Execute().Count(), Is.EqualTo(1));
        Assert.Throws<CurioException>(() => CurioQuery.TableScan(table).Where(new CurioPredicate.Compare(Col("local"), CurioComparison.Equal, Lit(instant))));
    }

    [Test]
    public void PipelineAndPredicateDepthsAreBoundedAndClosedConnectionsRejectExecution()
    {
        var source = CurioQuery.TableScan(_table); var query = source;
        for (var i = 1; i < CurioQuery.MaxOperators; i++) query = query.Limit(1);
        Assert.Throws<CurioException>(() => query.Limit(1));
        CurioPredicate predicate = new CurioPredicate.Constant(CurioTruth.True);
        for (var i = 0; i < 40; i++) predicate = new CurioPredicate.Not(predicate);
        Assert.Throws<CurioException>(() => source.Where(predicate));
        _connection.Dispose();
        Assert.That(source.Explain().Kind, Is.EqualTo("TableScan"));
        Assert.Throws<ObjectDisposedException>(() => source.Limit(0).Execute().ToArray());
    }

    (int Code, string Output, string Error) Cli(params string[] command)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run([_path, "query", "people", .. command], output, error);
        return (code, output.ToString(), error.ToString());
    }
    [Test]
    public void CliComposesQueriesExplainsPlansAndDoesNotChangeStorage()
    {
        Seed(); _connection.Indexes.Create("scores", 1, "score"); _connection.Dispose();
        var before = Directory.GetFiles(_path).ToDictionary(path => path, File.ReadAllBytes);
        var result = Cli("--index", "scores", "--lower", "int64:10", "--where", "score", "ge", "int64:10",
            "--select", "name:label,id", "--literal", "empty", "null", "--limit", "1");
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.That(json.RootElement.GetProperty("columns")[0].GetProperty("name").GetString(), Is.EqualTo("label"));
        Assert.That(json.RootElement.GetProperty("columns")[2].GetProperty("type").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(json.RootElement.GetProperty("rows").GetArrayLength(), Is.EqualTo(1));
        Assert.That(json.RootElement.GetProperty("rows")[0].GetProperty("values")[0].GetProperty("value").GetString(), Is.EqualTo("second"));
        var explain = Cli("--where", "score", "is-null", "--explain");
        Assert.That(explain.Code, Is.Zero, explain.Error);
        using var plan = JsonDocument.Parse(explain.Output);
        Assert.That(plan.RootElement.TryGetProperty("rows", out _), Is.False);
        Assert.That(plan.RootElement.GetProperty("plan").GetProperty("kind").GetString(), Is.EqualTo("Filter"));
        var mismatch = Cli("--where", "score", "eq", "text:10", "--limit", "0");
        Assert.That(mismatch.Code, Is.EqualTo(1)); Assert.That(mismatch.Output, Is.Empty);
        Assert.That(Directory.GetFiles(_path).Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
    }

    [TestCase("--limit -1")]
    [TestCase("--limit 2147483648")]
    [TestCase("--limit 1 --limit 2")]
    [TestCase("--where score nope int64:1")]
    [TestCase("--where score eq")]
    [TestCase("--lower int64:1")]
    [TestCase("--select id,,name")]
    [TestCase("--literal x int64:nope")]
    [TestCase("--index")]
    [TestCase("--sql SELECT")]
    public void CliSyntaxErrorsAreUsageFailuresBeforeExecution(string input)
    {
        var unopened = Path.Combine(_path, "never-open");
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run([unopened, "query", "people", .. input.Split(' ')], output, error);
        Assert.That(code, Is.EqualTo(2)); Assert.That(output.ToString(), Is.Empty);
        Assert.That(error.ToString(), Does.Contain("Error:"));
        Assert.That(Directory.Exists(unopened), Is.False);
    }
}
