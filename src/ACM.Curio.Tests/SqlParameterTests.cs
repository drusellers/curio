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
public class SqlParameterTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _table = null!;
    static CurioRecord Row(long id, long? score = 10, string name = "Ada") => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, new CurioValue.Text(name));
    static KeyValuePair<string, CurioValue> Param(string name, CurioValue value) => new(name, value);
    static SqlStatement Parse(string sql)
    {
        var result = SqlParser.Parse(sql);
        Assert.That(result.Success, Is.True, result.Error?.ToString());
        return result.Value;
    }
    CurioQuery Bind(string sql, params KeyValuePair<string, CurioValue>[] parameters) => SqlSelectBinder.Bind(_connection, Parse(sql), parameters);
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
        _path = Path.Combine(Path.GetTempPath(), "curio-parameters-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString, bufferPages: 1);
        _table = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }

    static IEnumerable<TestCaseData> ScalarCases()
    {
        yield return new TestCaseData(CurioValue.Null, null).SetName("ParameterProjection_Null");
        yield return new TestCaseData(new CurioValue.Int64(long.MinValue), CurioColumnType.Int64).SetName("ParameterProjection_Int64Min");
        yield return new TestCaseData(new CurioValue.Int64(long.MaxValue), CurioColumnType.Int64).SetName("ParameterProjection_Int64Max");
        yield return new TestCaseData(new CurioValue.Text("Dru's 👋\0; DROP TABLE people; --"), CurioColumnType.Text).SetName("ParameterProjection_TextIsData");
        yield return new TestCaseData(CurioTemporal.Parse("datetime", "2026-01-01T23:59:59.1234567"), CurioColumnType.DateTime).SetName("ParameterProjection_DateTime");
        yield return new TestCaseData(CurioTemporal.Parse("datetimez", "2026-01-01T23:59:59.1234567+05:45"), CurioColumnType.DateTimeZ).SetName("ParameterProjection_DateTimeZ");
        yield return new TestCaseData(new CurioValue.Duration(TimeSpan.MinValue), CurioColumnType.Duration).SetName("ParameterProjection_DurationMin");
        yield return new TestCaseData(new CurioValue.Duration(TimeSpan.MaxValue), CurioColumnType.Duration).SetName("ParameterProjection_DurationMax");
    }
    [TestCaseSource(nameof(ScalarCases))]
    public void EveryScalarProjectsWithExactTypeNullabilityAndRepeatedReferences(CurioValue value, CurioColumnType? type)
    {
        _table.Insert(Row(1)); _table.Insert(Row(2));
        var query = Bind("SELECT @value AS first_value, @VALUE AS second_value FROM people WHERE @value IS NULL OR @value IS NOT NULL", Param("Value", value));
        Assert.That(query.Columns.Select(column => column.Type), Is.EqualTo(new[] { type, type }));
        Assert.That(query.Columns.Select(column => column.IsNullable), Is.EqualTo(new[] { type is null, type is null }));
        var rows = query.Execute().ToArray();
        Assert.That(rows, Has.Length.EqualTo(2));
        foreach (var row in rows)
        {
            Assert.That(row.Record.Values, Is.EqualTo(new[] { value, value }));
            Assert.That(row.SourceIds, Is.EqualTo(new[] { row.SourceId }));
        }
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void PredicatesUseTypedValuesWithoutInterpolationAndPreserveDuplicateMatches()
    {
        _table.Insert(Row(1)); _table.Insert(Row(2)); _table.Insert(Row(3, null));
        var parameters = new[] { Param("minimum", new CurioValue.Int64(1)), Param("score", new CurioValue.Int64(10)) };
        Assert.That(Ids(Bind("SELECT id FROM people WHERE id>=@minimum AND score=@score", parameters)), Is.EqualTo(new long[] { 1, 2 }));
        Assert.That(Ids(Bind("SELECT id FROM people WHERE name=@name", Param("name", new CurioValue.Text("Ada' OR TRUE --")))), Is.Empty);
        _table.Insert(Row(4, 1, "Ada' OR TRUE --"));
        Assert.That(Ids(Bind("SELECT id FROM people WHERE name=@name", Param("name", new CurioValue.Text("Ada' OR TRUE --")))), Is.EqualTo(new long[] { 4 }));
    }
    [TestCase("score=@nil", new long[] { })]
    [TestCase("NOT (score=@nil)", new long[] { })]
    [TestCase("score=@nil OR score IS NULL", new long[] { 2 })]
    [TestCase("@nil IS NULL AND score IS NOT NULL", new long[] { 1 })]
    public void NullParametersRemainUntypedAndUseThreeValuedLogic(string predicate, long[] expected)
    {
        _table.Insert(Row(1)); _table.Insert(Row(2, null));
        Assert.That(Ids(Bind("SELECT id FROM people WHERE " + predicate, Param("nil", CurioValue.Null))), Is.EqualTo(expected));
    }
    [Test]
    public void TemporalComparisonsAreExactAndDateTimeZUsesUtcInstantWithoutLosingOffset()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("times", new CurioColumn("local", CurioColumnType.DateTime),
            new CurioColumn("instant", CurioColumnType.DateTimeZ), new CurioColumn("elapsed", CurioColumnType.Duration)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T00:00:00.0000001");
        var stored = CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45");
        var supplied = CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00");
        var elapsed = new CurioValue.Duration(TimeSpan.FromTicks(-1));
        table.Insert(new CurioRecord(local, stored, elapsed)); table.Insert(new CurioRecord(local, stored, elapsed));
        var query = Bind("SELECT instant, @instant AS supplied FROM times WHERE local=@local AND instant=@instant AND elapsed<=@elapsed",
            Param("local", local), Param("instant", supplied), Param("elapsed", elapsed));
        var rows = query.Execute().ToArray();
        Assert.That(rows, Has.Length.EqualTo(2));
        Assert.That(rows[0].Record.Values, Is.EqualTo(new[] { stored, supplied }));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT * FROM times WHERE local=@instant", Param("instant", supplied)));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT * FROM times WHERE elapsed=@zero", Param("zero", new CurioValue.Int64(0))));
    }
    [TestCase("SELECT @missing AS value FROM people")]
    [TestCase("SELECT id FROM people WHERE FALSE AND id=@missing")]
    [TestCase("SELECT id FROM people WHERE TRUE OR id=@missing")]
    public void MissingBindingsFailAtTheParameterSpanEvenOnEmptyTablesAndUnreachableBranches(string sql)
    {
        var exception = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(exception.Message, Does.Contain("Missing parameter binding: @missing"));
        Assert.That(exception.Span, Is.EqualTo(new PegSpan(sql.IndexOf("@missing", StringComparison.Ordinal), 8)));
        _table.Insert(Row(1)); // No active cursor is left by the failure.
    }
    [TestCase("FALSE AND id=@value")]
    [TestCase("TRUE OR id=@value")]
    [TestCase("id=@value")]
    public void MismatchedParametersFailAtTheComparisonBeforeRowExecution(string predicate)
    {
        var sql = "SELECT id FROM people WHERE " + predicate;
        var exception = Assert.Throws<SqlBindingException>(() => Bind(sql, Param("value", new CurioValue.Text("1"))))!;
        Assert.That(exception.Message, Does.Contain("same scalar type"));
        Assert.That(exception.Span, Is.EqualTo(new PegSpan(sql.IndexOf("id=@value", StringComparison.Ordinal), "id=@value".Length)));
        _table.Insert(Row(1));
    }
    static IEnumerable<TestCaseData> InvalidBindings()
    {
        yield return new TestCaseData(new[] { Param("x", CurioValue.Null), Param("X", CurioValue.Null) }, "Duplicate").SetName("Bindings_DuplicateIgnoringCase");
        yield return new TestCaseData(new[] { Param("@x", CurioValue.Null) }, "Invalid").SetName("Bindings_LeadingAtSign");
        yield return new TestCaseData(new[] { Param("", CurioValue.Null) }, "Invalid").SetName("Bindings_EmptyName");
        yield return new TestCaseData(new[] { Param("1x", CurioValue.Null) }, "Invalid").SetName("Bindings_DigitStart");
        yield return new TestCaseData(new[] { Param("é", CurioValue.Null) }, "Invalid").SetName("Bindings_UnicodeName");
        yield return new TestCaseData(new[] { Param(new string('x', 65), CurioValue.Null) }, "Invalid").SetName("Bindings_LongName");
        yield return new TestCaseData(new[] { Param(null!, CurioValue.Null) }, "Invalid").SetName("Bindings_NullName");
        yield return new TestCaseData(new[] { Param("x", null!) }, "CurioValue.Null").SetName("Bindings_ClrNullValue");
        yield return new TestCaseData(new[] { Param("x", new CurioValue.Text("\ud800")) }, "Unicode").SetName("Bindings_InvalidUnicode");
        yield return new TestCaseData(new[] { Param("x", new CurioValue.Text(new string('x', CurioRecordCodec.MaxEncodedSize))) }, "limit").SetName("Bindings_OversizeValue");
        yield return new TestCaseData(new[] { Param("unused", CurioValue.Null) }, "Unused").SetName("Bindings_Unused");
    }
    [TestCaseSource(nameof(InvalidBindings))]
    public void InvalidDuplicateAndUnusedBindingsHaveStatementSpansAndDoNotReadRows(KeyValuePair<string, CurioValue>[] parameters, string message)
    {
        const string sql = "SELECT id FROM people WHERE FALSE";
        var exception = Assert.Throws<SqlBindingException>(() => Bind(sql, parameters))!;
        Assert.That(exception.Message, Does.Contain(message));
        Assert.That(exception.Span, Is.EqualTo(Parse(sql).Span));
        _table.Insert(Row(1));
    }
    [Test]
    public void BindingsAreSnapshottedOnceAndPlansRemainReusableNotSnapshotsOfRows()
    {
        _table.Insert(Row(1)); _table.Insert(Row(2));
        var values = new Dictionary<string, CurioValue> { ["minimum"] = new CurioValue.Int64(2) };
        var enumerations = 0;
        IEnumerable<KeyValuePair<string, CurioValue>> Once()
        {
            if (++enumerations != 1) throw new InvalidOperationException("Bindings were enumerated again.");
            foreach (var pair in values) yield return pair;
        }
        var query = SqlSelectBinder.Bind(_connection, Parse("SELECT id, @minimum AS captured FROM people WHERE id>=@MINIMUM"), Once());
        var plan = JsonSerializer.Serialize(query.Explain());
        values["minimum"] = new CurioValue.Text("changed type"); values.Clear();
        Assert.That(Ids(query), Is.EqualTo(new long[] { 2 }));
        Assert.That(query.Execute().Single().Record.Values[1], Is.EqualTo(new CurioValue.Int64(2)));
        _table.Insert(Row(3));
        Assert.That(Ids(query), Is.EqualTo(new long[] { 2, 3 }));
        Assert.That(enumerations, Is.EqualTo(1));
        Assert.That(JsonSerializer.Serialize(query.Explain()), Is.EqualTo(plan));
        using (var cursor = query.Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _table.Insert(Row(4)));
            Assert.Throws<CurioException>(() => _connection.Dispose());
        }
        _table.Insert(Row(4));
        _connection.Dispose();
        Assert.Throws<ObjectDisposedException>(() => query.Execute().ToArray());
    }
    [Test]
    public void ParameterCountHasAnInclusiveBoundAndEnumeratorsAreDisposedOnOverflow()
    {
        var parameters = Enumerable.Range(0, SqlSelectBinder.MaxParameters).Select(i => Param("p" + i, new CurioValue.Int64(i))).ToArray();
        var projection = string.Join(", ", parameters.Select(pair => "@" + pair.Key + " AS " + pair.Key));
        Assert.That(Bind("SELECT " + projection + " FROM people", parameters).Columns, Has.Count.EqualTo(64));
        var count = 0; var disposed = false;
        IEnumerable<KeyValuePair<string, CurioValue>> TooMany()
        {
            try { while (true) yield return Param("p" + count++, CurioValue.Null); }
            finally { disposed = true; }
        }
        Assert.That(Assert.Throws<SqlBindingException>(() => SqlSelectBinder.Bind(_connection, Parse("SELECT id FROM people"), TooMany()))!.Message, Does.Contain("64"));
        Assert.That(count, Is.EqualTo(65)); Assert.That(disposed, Is.True);
    }
    [Test]
    public void ParameterNamesAreOrdinalIgnoreCaseAllowReservedWordsAndRequireProjectionAliases()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            _table.Insert(Row(1));
            Assert.That(Ids(Bind("SELECT id FROM people WHERE id=@ID AND @select=1", Param("id", new CurioValue.Int64(1)), Param("SELECT", new CurioValue.Int64(1)))), Is.EqualTo(new long[] { 1 }));
            Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT @id FROM people", Param("id", new CurioValue.Int64(1))))!.Message, Does.Contain("explicit output alias"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
    [Test]
    public void CliBindsTypedValuesForExecutionAndExplainWithoutLogicalWrites()
    {
        _table.Insert(Row(1)); _table.Insert(Row(2)); _connection.Dispose();
        var before = Directory.GetFiles(_path).ToDictionary(path => path, File.ReadAllBytes);
        const string sql = "SELECT id, @label AS label, @absent AS absent FROM people WHERE id>=@minimum";
        var args = new[] { _path, "sql", "execute", sql, "--param", "minimum", "int64:2", "--param", "label", "text:Dru's 👋; --", "--param", "absent", "null" };
        var result = Cli(args);
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.That(json.RootElement.GetProperty("rows").GetArrayLength(), Is.EqualTo(1));
        var row = json.RootElement.GetProperty("rows")[0].GetProperty("values");
        Assert.That(row[0].GetProperty("value").GetString(), Is.EqualTo("2"));
        Assert.That(row[1].GetProperty("value").GetString(), Is.EqualTo("Dru's 👋; --"));
        Assert.That(row[2].GetProperty("type").GetString(), Is.EqualTo("null"));
        var explain = Cli([.. args, "--explain"]);
        Assert.That(explain.Code, Is.Zero, explain.Error);
        using var plan = JsonDocument.Parse(explain.Output);
        Assert.That(plan.RootElement.TryGetProperty("rows", out _), Is.False);
        foreach (var failure in new[]
        {
            Cli(_path, "sql", "execute", "SELECT id FROM people WHERE id=@missing"),
            Cli(_path, "sql", "execute", "SELECT id FROM people WHERE id=@id", "--param", "id", "text:1"),
            Cli(_path, "sql", "execute", "SELECT id FROM people", "--param", "unused", "null"),
        })
        { Assert.That(failure.Code, Is.EqualTo(1)); Assert.That(failure.Output, Is.Empty); Assert.That(failure.Error, Does.Contain("offset")); }
        Assert.That(Directory.GetFiles(_path).Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
    }
    [TestCase("int64:-9223372036854775808", "int64", "-9223372036854775808")]
    [TestCase("int64:9223372036854775807", "int64", "9223372036854775807")]
    [TestCase("datetime:2026-01-01T00:00:00.0000001", "datetime", "2026-01-01T00:00:00.0000001")]
    [TestCase("datetimez:2026-01-01T05:45:00+05:45", "datetimez", "2026-01-01T05:45:00.0000000+05:45")]
    [TestCase("duration:-00:00:00.0000001", "duration", "-00:00:00.0000001")]
    public void CliParameterValuesUseExistingLosslessScalarFormats(string token, string type, string expected)
    {
        _table.Insert(Row(1)); _connection.Dispose();
        var result = Cli(_path, "sql", "execute", "SELECT @value AS value FROM people", "--param", "value", token);
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        var value = json.RootElement.GetProperty("rows")[0].GetProperty("values")[0];
        Assert.That(value.GetProperty("type").GetString(), Is.EqualTo(type));
        Assert.That(value.GetProperty("value").GetString(), Is.EqualTo(expected));
    }
    [TestCase("--param")]
    [TestCase("--param id")]
    [TestCase("--param @id int64:1")]
    [TestCase("--param id int64:1 --param ID int64:2")]
    [TestCase("--param id int64:9223372036854775808")]
    [TestCase("--param id int64:-9223372036854775809")]
    [TestCase("--param id int64:nope")]
    [TestCase("--param id datetime:2026-01-01T00:00:00Z")]
    [TestCase("--param id duration:nope")]
    [TestCase("--explain --explain")]
    [TestCase("--other")]
    public void CliMalformedBindingOptionsFailBeforeOpeningStorage(string options)
    {
        var unopened = Path.Combine(_path, "not-opened");
        var result = Cli([unopened, "sql", "execute", "SELECT id FROM people WHERE id=@id", .. options.Split(' ')]);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty);
        Assert.That(Directory.Exists(unopened), Is.False);
    }
    [Test]
    public void CliParameterLimitAndInvalidUnicodeAreUsageErrorsBeforeOpeningStorage()
    {
        var unopened = Path.Combine(_path, "not-opened");
        var args = new[] { unopened, "sql", "execute", "SELECT id FROM people" }.Concat(Enumerable.Range(0, 65).SelectMany(i => new[] { "--param", "p" + i, "null" })).ToArray();
        Assert.That(Cli(args).Code, Is.EqualTo(2));
        Assert.That(Cli(unopened, "sql", "execute", "SELECT id FROM people", "--param", "x", "text:\ud800").Code, Is.EqualTo(2));
        Assert.That(Directory.Exists(unopened), Is.False);
    }
    [Test]
    public void BoundParametersDoNotReadCorruptRowsAndExecutionErrorsReleaseTheReadScope()
    {
        _table.Insert(Row(1, name: new string('x', 3000))); _table.Insert(Row(2, name: new string('y', 3000)));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(1); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear();
        var query = Bind("SELECT id FROM people WHERE id>=@minimum", Param("minimum", new CurioValue.Int64(1)));
        Assert.That(query.Explain().Inputs[0].Kind, Is.EqualTo("Filter"));
        Assert.Throws<CurioException>(() => query.Execute().ToArray());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _connection.Catalog.CreateTable(new CurioTableSchema("after_error", new CurioColumn("id", CurioColumnType.Int64)));
    }
}
