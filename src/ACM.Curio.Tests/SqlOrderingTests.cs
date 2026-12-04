using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlOrderingTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _table = null!;
    static CurioRecord Row(long id, long? score, string name) => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, new CurioValue.Text(name));
    static KeyValuePair<string, CurioValue> Param(string name, CurioValue value) => new(name, value);
    static SqlStatement Parse(string sql)
    {
        var parsed = SqlParser.Parse(sql);
        Assert.That(parsed.Success, Is.True, parsed.Error?.ToString());
        return parsed.Value;
    }
    CurioQuery Bind(string sql, CurioQueryBudget? budget = null, params KeyValuePair<string, CurioValue>[] parameters) =>
        SqlSelectBinder.Bind(_connection, Parse(sql), parameters, budget);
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
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-order-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Seed()
    {
        _table.Insert(Row(1, 10, "B")); _table.Insert(Row(2, null, "A"));
        _table.Insert(Row(3, 10, "A")); _table.Insert(Row(4, -5, "C"));
    }

    [TestCase("score", new long[] { 4, 1, 3, 2 })]
    [TestCase("score ASC", new long[] { 4, 1, 3, 2 })]
    [TestCase("score DESC", new long[] { 1, 3, 4, 2 })]
    [TestCase("score ASC NULLS FIRST", new long[] { 2, 4, 1, 3 })]
    [TestCase("score ASC NULLS LAST", new long[] { 4, 1, 3, 2 })]
    [TestCase("score DESC NULLS FIRST", new long[] { 2, 1, 3, 4 })]
    [TestCase("score DESC NULLS LAST", new long[] { 1, 3, 4, 2 })]
    [TestCase("score, name", new long[] { 4, 3, 1, 2 })]
    [TestCase("name, id DESC", new long[] { 3, 2, 1, 4 })]
    public void StableMultiKeyOrderingAndIndependentNullDefaults(string order, long[] expected)
    {
        Seed(); Assert.That(Ids(Bind("SELECT id FROM people ORDER BY " + order)), Is.EqualTo(expected));
    }
    [Test]
    public void OrderingPreservesIdenticalProjectedDuplicatesNullsAndDistinctSourceLineage()
    {
        _table.Insert(Row(1, 10, "same")); _table.Insert(Row(2, 10, "same")); _table.Insert(Row(3, null, "same"));
        var rows = Bind("SELECT score, name FROM people ORDER BY score LIMIT 3").Execute().ToArray();
        Assert.That(rows, Has.Length.EqualTo(3));
        Assert.That(rows[0].Record.Values, Is.EqualTo(rows[1].Record.Values));
        Assert.That(rows[2].Record.Values[0], Is.EqualTo(CurioValue.Null));
        Assert.That(rows.Select(row => row.SourceId.Slot), Is.EqualTo(new ushort[] { 0, 1, 2 }));
        foreach (var row in rows) Assert.That(row.SourceIds, Is.EqualTo(new[] { row.SourceId }));
    }
    [TestCase("id", new long[] { 4, 1, 3, 2 })]
    [TestCase("p.id", new long[] { 1, 2, 3, 4 })]
    [TestCase("p.id DESC", new long[] { 4, 3, 2, 1 })]
    [TestCase("original DESC", new long[] { 4, 3, 2, 1 })]
    public void UnqualifiedOutputNamesWinButQualifiedNamesAlwaysUseTheInput(string order, long[] expected)
    {
        Seed(); var query = Bind("SELECT p.id AS original, p.score AS id FROM people p ORDER BY " + order);
        Assert.That(Ids(query), Is.EqualTo(expected));
        Assert.That(query.Columns.Select(column => column.Name), Is.EqualTo(new[] { "original", "id" }));
    }
    [Test]
    public void UnprojectedColumnsAndFullWidthProjectionsNeedNoHiddenOutputSlots()
    {
        Seed();
        var projection = string.Join(", ", Enumerable.Range(0, 64).Select(i => "p.id AS c" + i));
        var query = Bind("SELECT " + projection + " FROM people p ORDER BY p.name, p.score LIMIT 3");
        Assert.That(query.Columns, Has.Count.EqualTo(64));
        Assert.That(Ids(query), Is.EqualTo(new long[] { 3, 2, 1 }));
        foreach (var row in query.Execute())
        { Assert.That(row.Record.Values, Has.Count.EqualTo(64)); Assert.That(row.SourceIds, Is.EqualTo(new[] { row.SourceId })); }
    }
    [TestCase("NULL")]
    [TestCase("'constant'")]
    [TestCase("7")]
    [TestCase("@constant")]
    public void LiteralAndParameterOutputAliasesAreRealSortKeysWithStableTies(string scalar)
    {
        Seed();
        var sql = "SELECT id, " + scalar + " AS sort_value FROM people ORDER BY sort_value DESC, score DESC LIMIT 2";
        var parameters = scalar.StartsWith('@') ? new[] { Param("constant", CurioValue.Null) } : [];
        var query = Bind(sql, null, parameters);
        Assert.That(Ids(query), Is.EqualTo(new long[] { 1, 3 }));
        Assert.That(query.Explain().Inputs[0].Inputs[0].Kind, Is.EqualTo("Sort"));
        // Constant keys are not optimized away: the visible blocking buffer still has a budget.
        Assert.That(Assert.Throws<CurioException>(() => Bind(sql, new CurioQueryBudget(1), parameters).Execute().ToArray())!.Message, Does.Contain("row budget"));
    }
    [TestCase("0", new long[] { })]
    [TestCase("0002", new long[] { 1, 2 })]
    [TestCase("4", new long[] { 1, 2, 3, 4 })]
    [TestCase("2147483647", new long[] { 1, 2, 3, 4 })]
    public void LiteralLimitsAreInclusiveInt32AndPreserveInputOrderWithoutSort(string count, long[] expected)
    {
        Seed(); Assert.That(Ids(Bind("SELECT id FROM people LIMIT " + count)), Is.EqualTo(expected));
    }
    [Test]
    public void LimitParametersAreUsedSnapshottedAndCanAppearInOtherClauses()
    {
        Seed(); var parameters = new Dictionary<string, CurioValue> { ["count"] = new CurioValue.Int64(2) };
        var query = SqlSelectBinder.Bind(_connection, Parse("SELECT id, @count AS captured FROM people WHERE id>=@COUNT ORDER BY id DESC LIMIT @count"), parameters);
        parameters["count"] = CurioValue.Null;
        Assert.That(Ids(query), Is.EqualTo(new long[] { 4, 3 }));
        Assert.That(query.Execute().First().Record.Values[1], Is.EqualTo(new CurioValue.Int64(2)));
        Assert.That(Ids(Bind("SELECT id FROM people LIMIT @n", null, Param("n", new CurioValue.Int64(int.MaxValue)))), Has.Length.EqualTo(4));
        Assert.That(Ids(Bind("SELECT id FROM people LIMIT @n", null, Param("n", new CurioValue.Int64(0)))), Is.Empty);
    }
    [TestCase("2147483648")]
    [TestCase("9223372036854775808")]
    [TestCase("999999999999999999999999999999999999999999999999")]
    public void LiteralLimitRangeErrorsHaveTheCountSpan(string count)
    {
        var sql = "SELECT id FROM people LIMIT " + count;
        var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain("0..2147483647"));
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.IndexOf(count, StringComparison.Ordinal), count.Length)));
    }
    static IEnumerable<TestCaseData> InvalidLimitValues()
    {
        yield return new TestCaseData(CurioValue.Null).SetName("LimitParameter_NullRejected");
        yield return new TestCaseData(new CurioValue.Int64(-1)).SetName("LimitParameter_NegativeRejected");
        yield return new TestCaseData(new CurioValue.Int64((long)int.MaxValue + 1)).SetName("LimitParameter_Int32OverflowRejected");
        yield return new TestCaseData(new CurioValue.Int64(long.MaxValue)).SetName("LimitParameter_Int64MaxRejected");
        yield return new TestCaseData(new CurioValue.Text("1")).SetName("LimitParameter_TextRejected");
        yield return new TestCaseData(new CurioValue.Duration(TimeSpan.Zero)).SetName("LimitParameter_DurationRejected");
        yield return new TestCaseData(CurioTemporal.Parse("datetime", "2026-01-01T00:00:00")).SetName("LimitParameter_DateTimeRejected");
        yield return new TestCaseData(CurioTemporal.Parse("datetimez", "2026-01-01T00:00:00Z")).SetName("LimitParameter_DateTimeZRejected");
    }
    [TestCaseSource(nameof(InvalidLimitValues))]
    public void LimitParametersRequireANonNullInt64InInt32Range(CurioValue value)
    {
        const string sql = "SELECT id FROM people LIMIT @count";
        var error = Assert.Throws<SqlBindingException>(() => Bind(sql, null, Param("count", value)))!;
        Assert.That(error.Message, Does.Contain("non-null int64 in 0..2147483647"));
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.IndexOf('@'), 6)));
        _table.Insert(Row(1, 1, "no scope"));
    }
    [TestCase("SELECT missing FROM people ORDER BY id LIMIT 0", "missing", "Unknown column")]
    [TestCase("SELECT id FROM people WHERE id='bad' ORDER BY id LIMIT 0", "id='bad'", "same scalar type")]
    [TestCase("SELECT id AS x, score AS X FROM people ORDER BY x LIMIT 0", "X", "Duplicate output name")]
    [TestCase("SELECT id FROM people ORDER BY missing LIMIT 0", "missing", "Unknown column")]
    [TestCase("SELECT id AS rank FROM people p ORDER BY p.rank LIMIT 0", "rank", "Unknown column")]
    [TestCase("SELECT id FROM people p ORDER BY people.id LIMIT 0", "people", "Unknown table qualifier")]
    [TestCase("SELECT id, @absent AS captured FROM people ORDER BY id LIMIT 0", "@absent", "Missing parameter")]
    [TestCase("SELECT id FROM people ORDER BY id LIMIT @absent", "@absent", "Missing parameter")]
    public void AllScopesAndExpressionsBindEvenForEmptyTablesAndZeroLimits(string sql, string target, string message)
    {
        var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain(message));
        Assert.That(error.Span, Is.EqualTo(new PegSpan(sql.LastIndexOf(target, StringComparison.Ordinal), target.Length)));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void ZeroLimitValidatesBudgetsAndUnusedBindingsButDoesNotReadEvenCorruptRows()
    {
        _table.Insert(Row(1, 1, "bad row"));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear();
        var query = Bind("SELECT name FROM people ORDER BY id LIMIT 0", new CurioQueryBudget(1, 1));
        var reads = _connection.BufferPool.Stats.Reads;
        Assert.That(query.Explain().Kind, Is.EqualTo("Limit"));
        Assert.That(query.Execute(), Is.Empty);
        Assert.That(_connection.BufferPool.Stats.Reads, Is.EqualTo(reads));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        Assert.Throws<SqlBindingException>(() => Bind("SELECT id FROM people ORDER BY id LIMIT 0", new CurioQueryBudget(0)));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT id FROM people ORDER BY id LIMIT 0", null, Param("unused", CurioValue.Null)));
        _connection.Catalog.CreateTable(new CurioTableSchema("scope_released", new CurioColumn("id", CurioColumnType.Int64)));
    }
    [Test]
    public void UnorderedLimitDoesNotPrefetchButOrderedLimitMustConsumeTheWholeInput()
    {
        _table.Insert(Row(1, 1, new string('x', 3000))); _table.Insert(Row(2, 2, new string('x', 3000)));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(1); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear();
        var limited = Bind("SELECT id FROM people LIMIT 1"); var before = _connection.BufferPool.Stats.Reads;
        Assert.That(Ids(limited), Is.EqualTo(new long[] { 1 }));
        Assert.That(_connection.BufferPool.Stats.Reads - before, Is.EqualTo(1));
        var sorted = Bind("SELECT id FROM people ORDER BY id LIMIT 1");
        Assert.Throws<CurioException>(() => sorted.Execute().First());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _connection.Catalog.CreateTable(new CurioTableSchema("after_error", new CurioColumn("id", CurioColumnType.Int64)));
    }
    [Test]
    public void SortingKeepsReadOwnershipDuringBufferedOutputAndPlansSeeLaterMutations()
    {
        Seed(); var query = Bind("SELECT id FROM people ORDER BY score LIMIT 2");
        Assert.That(query.Explain().Kind, Is.EqualTo("Limit"));
        Assert.That(query.Explain().Inputs[0].Kind, Is.EqualTo("Project"));
        Assert.That(query.Explain().Inputs[0].Inputs[0].Kind, Is.EqualTo("Sort"));
        Assert.That(query.Explain().Inputs[0].Inputs[0].Description, Does.Contain("blocking"));
        using (var cursor = query.Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(cursor.Current.SourceId.Slot, Is.EqualTo(3));
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _table.Insert(Row(5, -10, "blocked")));
            Assert.Throws<CurioException>(() => _connection.Dispose());
        }
        _table.Insert(Row(5, -10, "released"));
        Assert.That(Ids(query), Is.EqualTo(new long[] { 5, 4 }));
        _connection.Dispose();
        Assert.Throws<ObjectDisposedException>(() => query.Execute().ToArray());
    }
    [TestCase(false)]
    [TestCase(true)]
    public void SortBudgetsHaveExactBoundsAndChargeFullFilteredInputRatherThanOnlyOutput(bool byteBudget)
    {
        Seed();
        var rows = _table.Scan();
        var bytes = rows.Sum(row => 64 + 24L + row.Record.Values.Sum(value => 24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) +
            (value is CurioValue.Text text ? 2L * text.Value.Length : 0)));
        var exact = byteBudget ? new CurioQueryBudget(MaxBytes: bytes) : new CurioQueryBudget(MaxRows: rows.Count);
        var tooSmall = byteBudget ? exact with { MaxBytes = bytes - 1 } : exact with { MaxRows = rows.Count - 1 };
        const string sql = "SELECT id FROM people ORDER BY score LIMIT 1";
        Assert.That(Ids(Bind(sql, exact)), Is.EqualTo(new long[] { 4 }));
        var error = Assert.Throws<CurioException>(() => Bind(sql, tooSmall).Execute().ToArray())!;
        Assert.That(error.Message, Does.Contain(byteBudget ? "byte budget" : "row budget"));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        Assert.That(Ids(Bind("SELECT id FROM people WHERE id=1 ORDER BY score", new CurioQueryBudget(1))), Is.EqualTo(new long[] { 1 }));
        _table.Insert(Row(5, 1, "scope released"));
    }
    [Test]
    public void SortBudgetsWithoutOrderingAreNotSilentlyIgnored()
    {
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT id FROM people LIMIT 0", new CurioQueryBudget()))!.Message, Does.Contain("requires ORDER BY"));
    }
    [Test]
    public void TemporalSortsUseWallClockInstantsDurationAndOrdinalTextWithStableInstantTies()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("times", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("instant", CurioColumnType.DateTimeZ), new CurioColumn("local", CurioColumnType.DateTime),
            new CurioColumn("elapsed", CurioColumnType.Duration), new CurioColumn("label", CurioColumnType.Text)));
        table.Insert(new CurioRecord(new CurioValue.Int64(1), CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45"),
            CurioTemporal.Parse("datetime", "2026-01-01T00:00:00.0000001"), new CurioValue.Duration(TimeSpan.FromTicks(1)), new CurioValue.Text("a")));
        table.Insert(new CurioRecord(new CurioValue.Int64(2), CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00"),
            CurioTemporal.Parse("datetime", "2026-01-01T00:00:00"), new CurioValue.Duration(TimeSpan.FromTicks(-1)), new CurioValue.Text("Z")));
        Assert.That(Ids(Bind("SELECT id FROM times ORDER BY instant")), Is.EqualTo(new long[] { 1, 2 }));
        foreach (var key in new[] { "local", "elapsed", "label" })
            Assert.That(Ids(Bind("SELECT id FROM times ORDER BY " + key)), Is.EqualTo(new long[] { 2, 1 }));
    }
    [Test]
    public void ExpressionSortApiSharesTheExistingOperatorAndEagerValidation()
    {
        Seed(); var source = CurioQuery.TableScan(_table);
        Assert.That(Ids(source.OrderByExpressions(new CurioSortExpressionKey(new CurioScalarExpression.Literal(CurioValue.Null)),
            new CurioSortExpressionKey(new CurioScalarExpression.Column("id"), CurioSortDirection.Descending))), Is.EqualTo(new long[] { 4, 3, 2, 1 }));
        Assert.Throws<CurioException>(() => source.OrderByExpressions());
        Assert.Throws<CurioException>(() => source.OrderByExpressions(new CurioSortExpressionKey(new CurioScalarExpression.Column("missing"))));
        Assert.Throws<CurioException>(() => source.OrderByExpressions(new CurioSortExpressionKey(new CurioScalarExpression.Column("id"), (CurioSortDirection)99)));
    }
    [Test]
    public void CliOrdersLimitsAndExplainsWithExplicitBudgetsWithoutChangingStorage()
    {
        Seed(); _connection.Dispose();
        var before = Directory.GetFiles(_path).ToDictionary(path => path, File.ReadAllBytes);
        var args = new[] { _path, "sql", "execute", "SELECT id AS person, name FROM people ORDER BY score, person DESC LIMIT @count", "--param", "count", "int64:2", "--buffer-rows", "4", "--buffer-bytes", "4096" };
        var result = Cli(args);
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.That(json.RootElement.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("values")[0].GetProperty("value").GetString()), Is.EqualTo(new[] { "4", "3" }));
        var explain = Cli([.. args, "--explain"]);
        Assert.That(explain.Code, Is.Zero, explain.Error);
        using var plan = JsonDocument.Parse(explain.Output);
        Assert.That(plan.RootElement.TryGetProperty("rows", out _), Is.False);
        Assert.That(plan.RootElement.GetProperty("plan").GetProperty("kind").GetString(), Is.EqualTo("Limit"));
        Assert.That(plan.RootElement.GetProperty("plan").GetProperty("inputs")[0].GetProperty("inputs")[0].GetProperty("description").GetString(), Does.Contain("rows<=4"));
        foreach (var failure in new[]
        {
            Cli(_path, "sql", "execute", "SELECT id FROM people ORDER BY score LIMIT 1", "--buffer-rows", "1"),
            Cli(_path, "sql", "execute", "SELECT id FROM people ORDER BY score LIMIT 1", "--buffer-bytes", "1"),
            Cli(_path, "sql", "execute", "SELECT id FROM people LIMIT @count", "--param", "count", "text:1"),
        }) { Assert.That(failure.Code, Is.EqualTo(1)); Assert.That(failure.Output, Is.Empty); }
        Assert.That(Directory.GetFiles(_path).Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
    }
    [TestCase("--buffer-rows")]
    [TestCase("--buffer-rows 0")]
    [TestCase("--buffer-rows 2147483648")]
    [TestCase("--buffer-rows 1 --buffer-rows 2")]
    [TestCase("--buffer-bytes -1")]
    [TestCase("--buffer-bytes 9223372036854775808")]
    [TestCase("--buffer-bytes 1 --buffer-bytes 2")]
    public void CliMalformedBudgetOptionsFailBeforeOpeningStorage(string options)
    {
        var unopened = Path.Combine(_path, "never-open");
        var result = Cli([unopened, "sql", "execute", "SELECT id FROM people ORDER BY id", .. options.Split(' ')]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty);
        Assert.That(Directory.Exists(unopened), Is.False);
    }
    [Test]
    public void CliRejectsBudgetWithoutSortAndNegativeLiteralLimitBeforeOpeningStorage()
    {
        var unopened = Path.Combine(_path, "never-open");
        Assert.That(Cli(unopened, "sql", "execute", "SELECT id FROM people LIMIT 0", "--buffer-rows", "1").Code, Is.EqualTo(2));
        Assert.That(Cli(unopened, "sql", "execute", "SELECT id FROM people LIMIT -1").Code, Is.EqualTo(2));
        Assert.That(Directory.Exists(unopened), Is.False);
    }
}
