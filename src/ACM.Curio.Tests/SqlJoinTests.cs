using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Parsing;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlJoinTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _people = null!, _items = null!, _tags = null!;
    static CurioRecord Person(long id, long? score, string name) => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, new CurioValue.Text(name));
    static CurioRecord Item(long? owner, string item) => new(owner.HasValue ? new CurioValue.Int64(owner.Value) : CurioValue.Null, new CurioValue.Text(item));
    static KeyValuePair<string, CurioValue> Param(string name, CurioValue value) => new(name, value);
    static SqlSelectStatement Parse(string sql)
    {
        var parsed = SqlParser.Parse(sql);
        Assert.That(parsed.Success, Is.True, parsed.Error?.ToString());
        return (SqlSelectStatement)parsed.Value;
    }
    CurioQuery Bind(string sql, CurioQueryBudget? joinBudget = null, CurioQueryBudget? sortBudget = null,
        params KeyValuePair<string, CurioValue>[] parameters) => SqlSelectBinder.Bind(_connection, Parse(sql), parameters, sortBudget, joinBudget);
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
        _path = Path.Combine(Path.GetTempPath(), "curio-sql-joins-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString, bufferPages: 1);
        _people = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("name", CurioColumnType.Text)));
        _items = _connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("owner", CurioColumnType.Int64, true), new CurioColumn("item", CurioColumnType.Text)));
        _tags = _connection.Catalog.CreateTable(new CurioTableSchema("tags", new CurioColumn("owner", CurioColumnType.Int64, true), new CurioColumn("tag", CurioColumnType.Text)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Seed()
    {
        _people.Insert(Person(1, 10, "Ada")); _people.Insert(Person(2, null, "Bob"));
        _people.Insert(Person(3, 20, "Dru")); _people.Insert(Person(4, -5, "Eve"));
        _items.Insert(Item(1, "x")); _items.Insert(Item(1, "y")); _items.Insert(Item(3, "z")); _items.Insert(Item(null, "null key"));
        _tags.Insert(Item(1, "red")); _tags.Insert(Item(1, "blue")); _tags.Insert(Item(3, "green"));
    }
    [TestCase("JOIN", new long[] { 1, 1, 3 })]
    [TestCase("INNER JOIN", new long[] { 1, 1, 3 })]
    [TestCase("LEFT JOIN", new long[] { 1, 1, 2, 3, 4 })]
    [TestCase("LEFT OUTER JOIN", new long[] { 1, 1, 2, 3, 4 })]
    public void JoinKindsPreserveDuplicateMatchesNullPaddingMetadataAndLineage(string kind, long[] expected)
    {
        Seed(); var query = Bind($"SELECT p.id, i.item FROM people p {kind} items i ON p.id=i.owner");
        var rows = query.Execute().ToArray();
        Assert.That(Ids(query), Is.EqualTo(expected));
        Assert.That(query.Columns[0].IsNullable, Is.False);
        Assert.That(query.Columns[1].IsNullable, Is.EqualTo(kind.StartsWith("LEFT", StringComparison.Ordinal)));
        foreach (var row in rows)
        {
            var matched = row.Record.Values[1] is not CurioValue.NullValue;
            Assert.That(row.SourceIds.Count, Is.EqualTo(matched ? 2 : 1));
            Assert.That(row.SourceId.TableId, Is.EqualTo(_people.Definition.Id));
            if (matched) Assert.That(row.SourceIds[1].TableId, Is.EqualTo(_items.Definition.Id));
        }
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
    }
    [Test]
    public void OnAndWhereRemainSeparateAroundLeftJoins()
    {
        Seed();
        Assert.That(Ids(Bind("SELECT p.id FROM people p LEFT JOIN items i ON p.id=i.owner AND i.item='x'")), Is.EqualTo(new long[] { 1, 2, 3, 4 }));
        Assert.That(Ids(Bind("SELECT p.id FROM people p LEFT JOIN items i ON p.id=i.owner WHERE i.item='x'")), Is.EqualTo(new long[] { 1 }));
        Assert.That(Ids(Bind("SELECT p.id FROM people p LEFT JOIN items i ON p.id=i.owner WHERE i.owner IS NULL")), Is.EqualTo(new long[] { 2, 4 }));
        Assert.That(Ids(Bind("SELECT p.id FROM people p JOIN items i ON p.score=i.owner")), Is.Empty);
        Assert.That(Ids(Bind("SELECT p.id FROM people p LEFT JOIN items i ON FALSE")), Is.EqualTo(new long[] { 1, 2, 3, 4 }));
        Assert.That(Ids(Bind("SELECT p.id FROM people p JOIN items i ON p.id=NULL")), Is.Empty);
    }
    [Test]
    public void MultipleJoinsRetainFlatSqlScopeAndOrderedMultiSourceLineage()
    {
        Seed(); var query = Bind("SELECT p.id, i.item, t.tag FROM people p LEFT JOIN items i ON p.id=i.owner LEFT JOIN tags t ON i.owner=t.owner");
        var rows = query.Execute().ToArray();
        Assert.That(Ids(query), Is.EqualTo(new long[] { 1, 1, 1, 1, 2, 3, 4 }));
        Assert.That(rows.Select(row => row.SourceIds.Count), Is.EqualTo(new[] { 3, 3, 3, 3, 1, 3, 1 }));
        Assert.That(rows[0].SourceIds.Select(id => id.TableId), Is.EqualTo(new[] { _people.Definition.Id, _items.Definition.Id, _tags.Definition.Id }));
        Assert.That(rows[0].Record.Values, Is.EqualTo(new CurioValue[] { new CurioValue.Int64(1), new CurioValue.Text("x"), new CurioValue.Text("red") }));
        Assert.That(rows[2].Record.Values[1], Is.EqualTo(new CurioValue.Text("y")));
        Assert.That(query.Columns.Select(column => column.IsNullable), Is.EqualTo(new[] { false, true, true }));
        Assert.That(Ids(Bind("SELECT p.id FROM people p LEFT JOIN items i ON p.id=i.owner JOIN tags t ON p.id=t.owner")), Is.EqualTo(new long[] { 1, 1, 1, 1, 3 }));
        _tags.Insert(Item(2, "without item"));
        var paddedThenMatched = Bind("SELECT p.id, i.item, t.tag FROM people p LEFT JOIN items i ON p.id=i.owner JOIN tags t ON p.id=t.owner WHERE p.id=2").Execute().Single();
        Assert.That(paddedThenMatched.Record.Values[1], Is.EqualTo(CurioValue.Null));
        Assert.That(paddedThenMatched.SourceIds.Select(id => id.TableId), Is.EqualTo(new[] { _people.Definition.Id, _tags.Definition.Id }));
    }
    [Test]
    public void SelfJoinsAndUpToEightJoinsUseDistinctSqlAliasesWithoutExposingExecutorPaths()
    {
        Seed();
        Assert.That(Ids(Bind("SELECT p.id FROM people p JOIN people q ON p.id=q.id ORDER BY q.id DESC")), Is.EqualTo(new long[] { 4, 3, 2, 1 }));
        var sql = "SELECT p0.id FROM people p0 " + string.Join(' ', Enumerable.Range(1, 8).Select(i => $"JOIN people p{i} ON p0.id=p{i}.id")) + " WHERE p0.id>=1 ORDER BY p8.id LIMIT 1";
        var query = Bind(sql);
        var row = query.Execute().Single();
        static int Operators(CurioQueryPlan plan) => 1 + plan.Inputs.Sum(Operators);
        Assert.That(Operators(query.Explain()), Is.EqualTo(21));
        Assert.That(Operators(query.Explain()), Is.LessThanOrEqualTo(CurioQuery.MaxOperators));
        Assert.That(row.SourceIds, Has.Count.EqualTo(9));
        Assert.That(row.Record.Values[0], Is.EqualTo(new CurioValue.Int64(1)));
        var parsed = Parse(sql);
        var error = Assert.Throws<SqlBindingException>(() => SqlSelectBinder.Bind(_connection, parsed with { Joins = parsed.Joins.Add(parsed.Joins[^1]) }))!;
        Assert.That(error.Message, Does.Contain("at most 8 joins"));
    }
    [TestCase("*")]
    [TestCase("p.*, i.*")]
    [TestCase("p.id, p.score, p.name, i.owner, i.item")]
    public void WildcardsExpandInSourceThenSchemaOrderAndUseCanonicalBareOutputNames(string projection)
    {
        Seed(); var query = Bind($"SELECT {projection} FROM people p LEFT JOIN items i ON p.id=i.owner");
        Assert.That(query.Columns.Select(column => column.Name), Is.EqualTo(new[] { "id", "score", "name", "owner", "item" }));
        Assert.That(query.Columns.Select(column => column.IsNullable), Is.EqualTo(new[] { false, true, false, true, true }));
        Assert.That(query.Execute().Count(), Is.EqualTo(5));
        Assert.That(Bind("SELECT i.* FROM people p LEFT JOIN items i ON p.id=i.owner").Columns.Select(column => column.Name), Is.EqualTo(new[] { "owner", "item" }));
    }
    [Test]
    public void QualifiedAndUniqueBareReferencesResolveButOrderByStillPrefersOutputNames()
    {
        Seed();
        var query = Bind("SELECT id, item AS id_alias FROM people p JOIN items i ON id=owner ORDER BY id_alias DESC LIMIT 2");
        Assert.That(Ids(query), Is.EqualTo(new long[] { 3, 1 }));
        var collision = Bind("SELECT p.id, i.item AS owner FROM people p JOIN items i ON p.id=i.owner ORDER BY owner");
        Assert.That(Ids(collision), Is.EqualTo(new long[] { 1, 1, 3 }));
        Assert.That(collision.Execute().Select(row => ((CurioValue.Text)row.Record.Values[1]).Value), Is.EqualTo(new[] { "x", "y", "z" }));
        Assert.That(Ids(Bind("SELECT p.id FROM people p JOIN items i ON p.id=i.owner ORDER BY i.item DESC")), Is.EqualTo(new long[] { 3, 1, 1 }));
    }
    [TestCase("SELECT p.id FROM people p JOIN items P ON TRUE LIMIT 0", "P", "Duplicate table alias")]
    [TestCase("SELECT id FROM people JOIN people ON TRUE LIMIT 0", "people", "Duplicate table alias")]
    [TestCase("SELECT id FROM people p JOIN people q ON TRUE LIMIT 0", "id", "Ambiguous column")]
    [TestCase("SELECT p.id FROM people p JOIN people q ON id=1 LIMIT 0", "id", "Ambiguous column")]
    [TestCase("SELECT p.id FROM people p JOIN people q ON TRUE WHERE id=1 LIMIT 0", "id", "Ambiguous column")]
    [TestCase("SELECT p.name AS person FROM people p JOIN people q ON TRUE ORDER BY id LIMIT 0", "id", "Ambiguous column")]
    [TestCase("SELECT p.id FROM people p JOIN items i ON t.owner=p.id JOIN tags t ON TRUE LIMIT 0", "t", "Unknown table qualifier")]
    [TestCase("SELECT p.id FROM people p JOIN items i ON people.id=i.owner LIMIT 0", "people", "Unknown table qualifier")]
    [TestCase("SELECT p.id FROM people p JOIN missing i ON TRUE LIMIT 0", "missing", "Unknown table")]
    [TestCase("SELECT p.id AS person FROM people p JOIN items i ON person=i.owner LIMIT 0", "person", "Unknown column")]
    [TestCase("SELECT p.id FROM people p JOIN items i ON p.name=i.owner LIMIT 0", "p.name=i.owner", "same scalar type")]
    [TestCase("SELECT p.id FROM people p JOIN items i ON FALSE AND missing=1 LIMIT 0", "missing", "Unknown column")]
    [TestCase("SELECT p.id FROM people p JOIN items i ON p.id=@absent LIMIT 0", "@absent", "Missing parameter")]
    [TestCase("SELECT p.*, q.* FROM people p JOIN people q ON TRUE LIMIT 0", "q.*", "Duplicate output name")]
    [TestCase("SELECT p.id, q.id FROM people p JOIN people q ON TRUE LIMIT 0", "q.id", "Duplicate output name")]
    [TestCase("SELECT x.* FROM people p JOIN items i ON TRUE LIMIT 0", "x", "Unknown table qualifier")]
    public void BindingErrorsHaveExactSpansBeforeRowsEvenWithZeroLimit(string sql, string target, string message)
    {
        var error = Assert.Throws<SqlBindingException>(() => Bind(sql))!;
        Assert.That(error.Message, Does.Contain(message));
        // Match full names rather than the same text embedded in a later identifier.
        var offset = sql.LastIndexOf(target, StringComparison.Ordinal);
        if (target == "t") offset = sql.IndexOf("t.owner", StringComparison.Ordinal);
        if (sql.Contains("ON people.id", StringComparison.Ordinal)) offset = sql.IndexOf("people.id", StringComparison.Ordinal);
        if (sql.StartsWith("SELECT id FROM people p JOIN people q", StringComparison.Ordinal)) offset = sql.IndexOf("id", StringComparison.Ordinal);
        Assert.That(error.Span, Is.EqualTo(new PegSpan(offset, target.Length)));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _people.Insert(Person(99, 1, "no read scope"));
    }
    [Test]
    public void OnParametersAreCapturedAndUsedAcrossWhereProjectionOrderingAndLimit()
    {
        Seed(); var parameters = new Dictionary<string, CurioValue>
        {
            ["match"] = new CurioValue.Int64(1), ["minimum"] = new CurioValue.Int64(1), ["label"] = new CurioValue.Text("matched 👋"), ["count"] = new CurioValue.Int64(2),
        };
        var sql = "SELECT p.id, i.item, @label AS label FROM people p JOIN items i ON p.id=i.owner AND i.owner=@match WHERE p.id>=@minimum ORDER BY label, i.item DESC LIMIT @count";
        var query = SqlSelectBinder.Bind(_connection, Parse(sql), parameters);
        parameters.Clear();
        var rows = query.Execute().ToArray();
        Assert.That(rows, Has.Length.EqualTo(2));
        Assert.That(rows[0].Record.Values[1], Is.EqualTo(new CurioValue.Text("y")));
        Assert.That(rows[0].Record.Values[2], Is.EqualTo(new CurioValue.Text("matched 👋")));
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT p.id FROM people p JOIN items i ON p.id=@match", null, null, Param("match", new CurioValue.Text("1"))))!.Message, Does.Contain("same scalar type"));
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT p.id FROM people p JOIN items i ON TRUE", null, null, Param("unused", CurioValue.Null)))!.Message, Does.Contain("Unused parameter"));
    }
    [Test]
    public void TemporalJoinComparisonUsesInstantsRatherThanOffsetsAndRetainsOriginalValues()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("times", new CurioColumn("instant", CurioColumnType.DateTimeZ), new CurioColumn("local", CurioColumnType.DateTime)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T00:00:00.0000001");
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45"), local));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00"), local));
        var query = Bind("SELECT a.instant AS first_instant, b.instant AS second_instant FROM times a JOIN times b ON a.instant=b.instant AND a.local=b.local");
        Assert.That(query.Execute().Count(), Is.EqualTo(4));
        Assert.That(query.Columns.All(column => column.Type == CurioColumnType.DateTimeZ && !column.IsNullable), Is.True);
        Assert.Throws<SqlBindingException>(() => Bind("SELECT a.instant FROM times a JOIN times b ON a.local=b.instant"));
    }
    [Test]
    public void JoinedInputWidthAndOutputWidthAreIndependentAndBoundBeforeExecution()
    {
        _connection.Catalog.CreateTable(new CurioTableSchema("wide", Enumerable.Range(0, 64).Select(i => new CurioColumn("c" + i, CurioColumnType.Int64)).ToArray()));
        var four = "SELECT a.c0 FROM wide a JOIN wide b ON TRUE JOIN wide c ON TRUE JOIN wide d ON TRUE LIMIT 0";
        Assert.That(Bind(four).Execute(), Is.Empty);
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT a.c0 FROM wide a JOIN wide b ON TRUE JOIN wide c ON TRUE JOIN wide d ON TRUE JOIN wide e ON TRUE LIMIT 0"))!.Message, Does.Contain("256"));
        Assert.That(Assert.Throws<SqlBindingException>(() => Bind("SELECT * FROM wide w JOIN items i ON TRUE LIMIT 0"))!.Message, Does.Contain("64"));
        _people.Insert(Person(1, 1, "one"));
        var right = Bind("SELECT w.* FROM people p LEFT JOIN wide w ON TRUE");
        Assert.That(right.Columns, Has.Count.EqualTo(64));
        Assert.That(right.Columns.All(column => column.IsNullable), Is.True);
        Assert.That(right.Execute().Single().Record.Values.All(value => value is CurioValue.NullValue), Is.True);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void JoinRightBudgetsHaveExactInclusiveBoundsAndReleaseScopesOnOverflow(bool byteBudget)
    {
        Seed();
        var bytes = _items.Scan().Sum(row => 64 + 24L + row.Record.Values.Sum(value => 24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) +
            (value is CurioValue.Text text ? 2L * text.Value.Length : 0)));
        var exact = byteBudget ? new CurioQueryBudget(MaxBytes: bytes) : new CurioQueryBudget(MaxRows: 4);
        var small = byteBudget ? exact with { MaxBytes = bytes - 1 } : exact with { MaxRows = 3 };
        const string sql = "SELECT p.id FROM people p JOIN items i ON p.id=i.owner LIMIT 1";
        Assert.That(Ids(Bind(sql, exact)), Is.EqualTo(new long[] { 1 }));
        Assert.That(Assert.Throws<CurioException>(() => Bind(sql, small).Execute().ToArray())!.Message, Does.Contain(byteBudget ? "byte budget" : "row budget"));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _people.Insert(Person(5, 1, "released"));
    }
    [Test]
    public void SortAndJoinBudgetsAreSeparatePerBufferAndAreNotOutputLimits()
    {
        Seed(); const string sql = "SELECT p.id FROM people p JOIN items i ON p.id=i.owner ORDER BY i.item LIMIT 1";
        Assert.That(Ids(Bind(sql, new CurioQueryBudget(4), new CurioQueryBudget(3))), Is.EqualTo(new long[] { 1 }));
        Assert.That(Assert.Throws<CurioException>(() => Bind(sql, new CurioQueryBudget(4), new CurioQueryBudget(2)).Execute().ToArray())!.Message, Does.Contain("row budget"));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT p.id FROM people p JOIN items i ON TRUE LIMIT 0", new CurioQueryBudget(0)));
        Assert.Throws<SqlBindingException>(() => Bind("SELECT id FROM people LIMIT 0", new CurioQueryBudget()));
    }
    void Corrupt(CurioTable table, uint pageNumber = 0)
    {
        using var file = CurioFile.Open(Path.Combine(_path, $"table-{table.Definition.Id:D8}.dat"));
        var page = file.Read(pageNumber); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush();
        _connection.BufferPool.Clear();
    }
    [Test]
    public void ZeroLimitSkipsAllBuffersButBindingExplainAndInvalidBudgetsStillWorkOverCorruptRows()
    {
        Seed(); Corrupt(_items); Corrupt(_people);
        var query = Bind("SELECT p.id, i.item FROM people p LEFT JOIN items i ON p.id=i.owner ORDER BY i.item LIMIT 0", new CurioQueryBudget(1, 1), new CurioQueryBudget(1, 1));
        var reads = _connection.BufferPool.Stats.Reads;
        Assert.That(query.Explain().Kind, Is.EqualTo("Limit"));
        Assert.That(query.Execute(), Is.Empty);
        Assert.That(_connection.BufferPool.Stats.Reads, Is.EqualTo(reads));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _connection.Catalog.CreateTable(new CurioTableSchema("after_zero", new CurioColumn("id", CurioColumnType.Int64)));
    }
    [TestCase("JOIN")]
    [TestCase("LEFT JOIN")]
    public void EmptyLeftNeverReadsCorruptRight(string kind)
    {
        _items.Insert(Item(1, "bad")); Corrupt(_items);
        Assert.That(Bind($"SELECT p.id FROM people p {kind} items i ON p.id=i.owner").Execute(), Is.Empty);
        _people.Insert(Person(1, 1, "released"));
    }
    [TestCase("JOIN", 0)]
    [TestCase("LEFT JOIN", 1)]
    public void EmptyRightHasCorrectInnerAndLeftSemantics(string kind, int expected)
    {
        _people.Insert(Person(1, 1, "one"));
        Assert.That(Bind($"SELECT p.id FROM people p {kind} items i ON TRUE").Execute().Count(), Is.EqualTo(expected));
    }
    [Test]
    public void BufferedJoinsBlockMutationAndCloseWithoutPinsAndPlansRemainReusable()
    {
        Seed(); var query = Bind("SELECT p.id, i.item FROM people p LEFT JOIN items i ON p.id=i.owner LIMIT 1");
        var reusable = Bind("SELECT p.id FROM people p JOIN items i ON p.id=i.owner");
        using (var cursor = query.Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _people.Insert(Person(5, 1, "blocked")));
            Assert.Throws<CurioException>(() => _items.Insert(Item(5, "blocked")));
            Assert.Throws<CurioException>(() => _connection.Dispose());
        }
        _items.Insert(Item(1, "new match"));
        Assert.That(Ids(reusable), Is.EqualTo(new long[] { 1, 1, 1, 3 }));
        Assert.That(query.Execute().Count(), Is.EqualTo(1));
        _connection.Dispose();
        Assert.Throws<ObjectDisposedException>(() => query.Execute().ToArray());
    }
    [Test]
    public void JoinReadFailuresAndEarlyLimitReleaseScopesWithoutPrefetchingLaterLeftRows()
    {
        _people.Insert(Person(1, 1, new string('x', 3000))); _people.Insert(Person(2, 2, new string('y', 3000)));
        _items.Insert(Item(1, "one")); Corrupt(_people, 1);
        const string sql = "SELECT p.id FROM people p JOIN items i ON p.id=i.owner";
        Assert.That(Ids(Bind(sql + " LIMIT 1")), Is.EqualTo(new long[] { 1 }));
        Assert.Throws<CurioException>(() => Bind(sql).Execute().ToArray());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _items.Insert(Item(2, "scope released"));
        Corrupt(_items);
        Assert.Throws<CurioException>(() => Bind(sql + " LIMIT 1").Execute().First());
        _connection.Catalog.CreateTable(new CurioTableSchema("after_error", new CurioColumn("id", CurioColumnType.Int64)));
    }
    [Test]
    public void MultiJoinResultsAgreeWithAnIndependentSeededNestedLoopModel()
    {
        var random = new Random(481);
        var people = Enumerable.Range(1, 7).ToArray();
        var items = Enumerable.Range(0, 14).Select(i => (Key: random.Next(0, 9), Label: "i" + i)).ToArray();
        var tags = Enumerable.Range(0, 11).Select(i => (Key: random.Next(0, 9), Label: "t" + i)).ToArray();
        foreach (var id in people) _people.Insert(Person(id, id, "p" + id));
        foreach (var item in items) _items.Insert(Item(item.Key == 0 ? null : item.Key, item.Label));
        foreach (var tag in tags) _tags.Insert(Item(tag.Key == 0 ? null : tag.Key, tag.Label));
        foreach (var firstLeft in new[] { false, true })
        foreach (var secondLeft in new[] { false, true })
        foreach (var viaItem in new[] { false, true })
        {
            var expected = new List<(long Id, string? Item, string? Tag, int Sources)>();
            foreach (var id in people)
            {
                var matches = items.Where(item => item.Key == id && item.Label != "i0").Select(item => ((int Key, string Label)?)item).ToList();
                if (matches.Count == 0 && firstLeft) matches.Add(null);
                foreach (var item in matches)
                {
                    var key = viaItem ? item?.Key : id;
                    var matchingTags = tags.Where(tag => key is not null && tag.Key == key).Select(tag => ((int Key, string Label)?)tag).ToList();
                    if (matchingTags.Count == 0 && secondLeft) matchingTags.Add(null);
                    foreach (var tag in matchingTags) expected.Add((id, item?.Label, tag?.Label, 1 + (item is null ? 0 : 1) + (tag is null ? 0 : 1)));
                }
            }
            var sql = $"SELECT p.id, i.item, t.tag FROM people p {(firstLeft ? "LEFT JOIN" : "JOIN")} items i ON p.id=i.owner AND i.item<>@excluded {(secondLeft ? "LEFT JOIN" : "JOIN")} tags t ON {(viaItem ? "i.owner" : "p.id")}=t.owner ORDER BY p.id";
            var query = Bind(sql, null, null, Param("excluded", new CurioValue.Text("i0")));
            var actual = query.Execute().Select(row => (((CurioValue.Int64)row.Record.Values[0]).Value,
                (row.Record.Values[1] as CurioValue.Text)?.Value, (row.Record.Values[2] as CurioValue.Text)?.Value, row.SourceIds.Count));
            Assert.That(actual, Is.EqualTo(expected), sql);
        }
    }
    [Test]
    public void CliSupportsJoinOnlyBudgetsSortParametersExplainAndNoLogicalWritesOrPartialJson()
    {
        Seed(); _connection.Dispose();
        var before = Directory.GetFiles(_path).ToDictionary(path => path, File.ReadAllBytes);
        var args = new[] { _path, "sql", "execute", "SELECT p.id, i.item FROM people p LEFT JOIN items i ON p.id=i.owner WHERE p.id>=@minimum ORDER BY i.item DESC LIMIT @count", "--param", "minimum", "int64:1", "--param", "count", "int64:2", "--buffer-rows", "5", "--buffer-bytes", "4096" };
        var result = Cli(args); Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.That(json.RootElement.GetProperty("rows")[0].GetProperty("values")[1].GetProperty("value").GetString(), Is.EqualTo("z"));
        var explain = Cli([.. args, "--explain"]); Assert.That(explain.Code, Is.Zero, explain.Error);
        Assert.That(explain.Output, Does.Contain("NestedLoopJoin"));
        using var plan = JsonDocument.Parse(explain.Output); Assert.That(plan.RootElement.TryGetProperty("rows", out _), Is.False);
        var joined = Cli(_path, "sql", "execute", "SELECT p.id FROM people p JOIN items i ON p.id=i.owner", "--buffer-rows", "4");
        Assert.That(joined.Code, Is.Zero, joined.Error);
        var overflow = Cli(_path, "sql", "execute", "SELECT p.id FROM people p JOIN items i ON TRUE LIMIT 1", "--buffer-rows", "1");
        Assert.That(overflow.Code, Is.EqualTo(1)); Assert.That(overflow.Output, Is.Empty);
        var ambiguous = Cli(_path, "sql", "execute", "SELECT id FROM people p JOIN people q ON TRUE LIMIT 0");
        Assert.That(ambiguous.Code, Is.EqualTo(1)); Assert.That(ambiguous.Output, Is.Empty);
        Assert.That(Directory.GetFiles(_path).Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
    }
}
