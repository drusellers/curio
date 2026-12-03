using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class RelationalTests
{
    string _path = "";
    CurioConnection _connection = null!;
    CurioTable _left = null!, _right = null!;
    static CurioScalarExpression.Column Col(string name) => new(name);
    static CurioPredicate On(string left = "left.id", string right = "right.owner") =>
        new CurioPredicate.Compare(Col(left), CurioComparison.Equal, Col(right));
    static CurioRecord Row(long id, long? score, string label) => new(new CurioValue.Int64(id),
        score.HasValue ? new CurioValue.Int64(score.Value) : CurioValue.Null, new CurioValue.Text(label));
    static long[] Ids(IEnumerable<CurioQueryRow> rows) => rows.Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value).ToArray();
    CurioQuery Left => CurioQuery.TableScan(_left);
    CurioQuery Right => CurioQuery.TableScan(_right);
    [SetUp]
    public void Setup()
    {
        _path = Path.Combine(Path.GetTempPath(), "curio-relational-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString, bufferPages: 1);
        _left = _connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64),
            new CurioColumn("score", CurioColumnType.Int64, true), new CurioColumn("label", CurioColumnType.Text)));
        _right = _connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("owner", CurioColumnType.Int64, true),
            new CurioColumn("label", CurioColumnType.Text)));
    }
    [TearDown]
    public void Teardown() { _connection.Dispose(); Directory.Delete(_path, true); }
    void Seed()
    {
        _left.Insert(Row(1, 10, "B")); _left.Insert(Row(2, null, "A"));
        _left.Insert(Row(3, 10, "A")); _left.Insert(Row(4, -5, "C"));
        _right.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("x")));
        _right.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("y")));
        _right.Insert(new CurioRecord(new CurioValue.Int64(3), new CurioValue.Text("z")));
        _right.Insert(new CurioRecord(CurioValue.Null, new CurioValue.Text("null key")));
    }

    [TestCase(CurioSortDirection.Ascending, CurioNullPlacement.First, "2,4,1,3")]
    [TestCase(CurioSortDirection.Ascending, CurioNullPlacement.Last, "4,1,3,2")]
    [TestCase(CurioSortDirection.Descending, CurioNullPlacement.First, "2,1,3,4")]
    [TestCase(CurioSortDirection.Descending, CurioNullPlacement.Last, "1,3,4,2")]
    public void SortDirectionsNullPlacementAndStableTies(CurioSortDirection direction, CurioNullPlacement nulls, string expected)
    {
        Seed();
        Assert.That(string.Join(',', Ids(Left.OrderBy(new CurioSortKey("SCORE", direction, nulls)).Execute())), Is.EqualTo(expected));
    }

    [Test]
    public void MultipleKeysAliasesAndRepeatedSortsPreserveRequestedOrder()
    {
        Seed();
        Assert.That(Ids(Left.OrderBy(new CurioSortKey("score"), new CurioSortKey("label")).Execute()), Is.EqualTo(new long[] { 4, 3, 1, 2 }));
        var renamed = Left.Select(new CurioProjection("id", Col("id")), new CurioProjection("rank", Col("score")));
        Assert.That(Ids(renamed.OrderBy(new CurioSortKey("rank")).Execute()), Is.EqualTo(new long[] { 4, 1, 3, 2 }));
        Assert.Throws<CurioException>(() => renamed.OrderBy(new CurioSortKey("score")));
        Assert.That(Ids(Left.OrderBy(new CurioSortKey("id", CurioSortDirection.Descending)).OrderBy(new CurioSortKey("score")).Execute()),
            Is.EqualTo(new long[] { 4, 3, 1, 2 }));
        Assert.That(Ids(Left.Limit(2).OrderBy(new CurioSortKey("score")).Execute()), Is.EqualTo(new long[] { 1, 2 }));
        Assert.That(Ids(Left.OrderBy(new CurioSortKey("score")).Limit(2).Execute()), Is.EqualTo(new long[] { 4, 1 }));
    }

    [Test]
    public void SortIsBlockingButKeepsScopeWithoutPinsWhileYielding()
    {
        for (var i = 0; i < 4; i++) _left.Insert(Row(i, -i, new string('x', 3000)));
        var query = Left.OrderBy(new CurioSortKey("score")).Limit(1); _connection.BufferPool.Clear();
        var before = _connection.BufferPool.Stats.Reads;
        using (var cursor = query.Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True); Assert.That(cursor.Current.Record.Values[0], Is.EqualTo(new CurioValue.Int64(3)));
            Assert.That(_connection.BufferPool.Stats.Reads - before, Is.EqualTo(4));
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _left.Insert(Row(9, 9, "blocked")));
            Assert.Throws<CurioException>(() => _connection.Dispose());
        }
        _left.Insert(Row(9, 9, "released"));
    }

    [Test]
    public void ZeroLimitSkipsBothBlockingOperatorsAndExplainOnlyInspectsPlans()
    {
        Seed(); var source = Left.Join(Right, On()).OrderBy(new CurioQueryBudget(1, 1), new CurioSortKey("left.id")).Limit(0);
        _connection.BufferPool.Clear(); var before = _connection.BufferPool.Stats.Reads;
        var plan = source.Explain();
        Assert.That(plan.Kind, Is.EqualTo("Limit")); Assert.That(plan.Inputs[0].Kind, Is.EqualTo("Sort"));
        Assert.That(plan.Inputs[0].Inputs[0].Kind, Is.EqualTo("NestedLoopJoin"));
        Assert.That(plan.Inputs[0].Inputs[0].Inputs.Count, Is.EqualTo(2));
        Assert.That(plan.Inputs[0].Description, Does.Contain("blocking"));
        Assert.That(source.Execute(), Is.Empty); Assert.That(_connection.BufferPool.Stats.Reads, Is.EqualTo(before));
        _left.Insert(Row(8, 8, "no scope"));
    }

    [Test]
    public void InvalidOrderingAndBudgetsFailDuringBindingEvenForEmptyInputs()
    {
        Assert.Throws<CurioException>(() => Left.OrderBy());
        Assert.Throws<CurioException>(() => Left.Limit(0).OrderBy(new CurioSortKey("missing")));
        Assert.Throws<CurioException>(() => Left.OrderBy(new CurioSortKey("id", (CurioSortDirection)99)));
        Assert.Throws<CurioException>(() => Left.OrderBy(new CurioSortKey("id", Nulls: (CurioNullPlacement)99)));
        Assert.Throws<CurioException>(() => Left.OrderBy(new CurioQueryBudget(0), new CurioSortKey("id")));
        Assert.Throws<CurioException>(() => Left.Join(Right, On(), budget: new CurioQueryBudget(MaxBytes: 0)));
        Assert.Throws<CurioException>(() => Left.OrderBy(Enumerable.Repeat(new CurioSortKey("id"), 65).ToArray()));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void BufferOverflowFailsClearlyAndReleasesAllScopes(bool join, bool bytes)
    {
        Seed(); var budget = bytes ? new CurioQueryBudget(MaxBytes: 1) : new CurioQueryBudget(MaxRows: 1);
        var query = join ? Left.Join(Right, On(), budget: budget) : Left.OrderBy(budget, new CurioSortKey("id"));
        var error = Assert.Throws<CurioException>(() => query.Execute().ToArray());
        Assert.That(error!.Message, Does.Contain(bytes ? "byte budget" : "row budget"));
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _left.Insert(Row(9, 9, "released"));
    }

    [Test]
    public void ExactRowBudgetsSucceedAndEmptySortsRemainEmpty()
    {
        Assert.That(Left.OrderBy(new CurioQueryBudget(1), new CurioSortKey("id")).Execute(), Is.Empty);
        Seed(); Assert.That(Left.OrderBy(new CurioQueryBudget(4), new CurioSortKey("id")).Execute().Count(), Is.EqualTo(4));
        Assert.That(Left.Join(Right, On(), budget: new CurioQueryBudget(4)).Execute().Count(), Is.EqualTo(3));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExactAccountedByteBudgetSucceedsAndOneLessFails(bool join)
    {
        _left.Insert(Row(1, 1, "𐀀")); _right.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("𐀀")));
        var retained = (join ? Right : Left).Execute().Single();
        var charge = 64 + 24L * retained.SourceIds.Count + retained.Record.Values.Sum(value =>
            24L + CurioRecordCodec.GetEncodedSize(new CurioRecord(value)) + (value is CurioValue.Text text ? 2L * text.Value.Length : 0));
        CurioQuery Query(long bytes) => join ? Left.Join(Right, On(), budget: new CurioQueryBudget(1, bytes)) :
            Left.OrderBy(new CurioQueryBudget(1, bytes), new CurioSortKey("id"));
        Assert.That(Query(charge).Execute().Count(), Is.EqualTo(1));
        Assert.That(Assert.Throws<CurioException>(() => Query(charge - 1).Execute().ToArray())!.Message, Does.Contain("byte budget"));
        _left.Insert(Row(2, 2, "scope released"));
    }

    [Test]
    public void TemporalAndOrdinalSortingUseSharedSemanticComparison()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("times", new CurioColumn("instant", CurioColumnType.DateTimeZ),
            new CurioColumn("elapsed", CurioColumnType.Duration), new CurioColumn("local", CurioColumnType.DateTime), new CurioColumn("label", CurioColumnType.Text)));
        var local = CurioTemporal.Parse("datetime", "2026-01-01T09:00:00");
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45"), new CurioValue.Duration(TimeSpan.FromTicks(1)), local, new CurioValue.Text("a")));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00"), new CurioValue.Duration(TimeSpan.FromTicks(-1)), local, new CurioValue.Text("Z")));
        var source = CurioQuery.TableScan(table);
        Assert.That(source.OrderBy(new CurioSortKey("instant")).Execute().Select(row => row.SourceId.Slot), Is.EqualTo(new ushort[] { 0, 1 }));
        foreach (var key in new[] { "elapsed", "label" })
            Assert.That(source.OrderBy(new CurioSortKey(key)).Execute().Select(row => row.SourceId.Slot), Is.EqualTo(new ushort[] { 1, 0 }));
        Assert.That(source.OrderBy(new CurioSortKey("local")).Execute().Select(row => row.SourceId.Slot), Is.EqualTo(new ushort[] { 0, 1 }));
    }

    [TestCase(CurioJoinKind.Inner, "1,1,3", 3)]
    [TestCase(CurioJoinKind.Left, "1,1,2,3,4", 5)]
    public void JoinsPreserveDuplicatesOrderAndNullableRightMetadata(CurioJoinKind kind, string expected, int count)
    {
        Seed(); var query = Left.Join(Right, On(), kind);
        var rows = query.Execute().ToArray();
        Assert.That(string.Join(',', Ids(rows)), Is.EqualTo(expected)); Assert.That(rows.Length, Is.EqualTo(count));
        Assert.That(query.Columns.Select(column => column.Name), Is.EqualTo(new[] { "left.id", "left.score", "left.label", "right.owner", "right.label" }));
        Assert.That(query.Columns[4].IsNullable, Is.EqualTo(kind == CurioJoinKind.Left));
        foreach (var row in rows)
        {
            var matched = row.Record.Values[4] is not CurioValue.NullValue;
            Assert.That(row.SourceIds.Count, Is.EqualTo(matched ? 2 : 1));
            Assert.That(row.SourceId, Is.EqualTo(row.SourceIds[0]));
            if (!matched) Assert.That(row.Record.Values[3], Is.EqualTo(CurioValue.Null));
        }
    }

    [Test]
    public void JoinNullKeysNeverMatchAndPostJoinFiltersSeePaddedNulls()
    {
        Seed();
        var nullOn = Left.Join(Right, On("left.score"), CurioJoinKind.Left).Execute().ToArray();
        Assert.That(nullOn.Length, Is.EqualTo(4)); Assert.That(nullOn.All(row => row.SourceIds.Count == 1), Is.True);
        var unmatched = Left.Join(Right, On(), CurioJoinKind.Left).Where(new CurioPredicate.IsNull(Col("right.label")));
        Assert.That(Ids(unmatched.Execute()), Is.EqualTo(new long[] { 2, 4 }));
        Assert.That(Left.Join(Right, new CurioPredicate.Constant(CurioTruth.Unknown)).Execute(), Is.Empty);
        Assert.That(Left.Join(Right, new CurioPredicate.Constant(CurioTruth.True)).Execute().Count(), Is.EqualTo(16));
    }

    [TestCase(CurioJoinKind.Inner, 0)]
    [TestCase(CurioJoinKind.Left, 4)]
    public void EmptyRightHasCorrectInnerAndLeftSemantics(CurioJoinKind kind, int count)
    {
        Seed(); var empty = Right.Limit(0);
        Assert.That(Left.Join(empty, On(), kind).Execute().Count(), Is.EqualTo(count));
    }

    [Test]
    public void NestedJoinsAndProjectionsPreserveAllLineageAndDetachedValues()
    {
        Seed(); var first = Left.Join(Right, On());
        var query = first.Join(Right, On("j.left.id", "k.owner"), leftAlias: "j", rightAlias: "k")
            .SelectColumns("j.left.id", "j.left.label", "k.label").OrderBy(new CurioSortKey("j.left.id"));
        var rows = query.Execute().ToArray();
        Assert.That(Ids(rows), Is.EqualTo(new long[] { 1, 1, 1, 1, 3 }));
        Assert.That(rows.All(row => row.SourceIds.Count == 3), Is.True);
        Assert.That(rows[0].SourceIds.Select(id => id.TableId), Is.EqualTo(new uint[] { 1, 2, 2 }));
        Assert.Throws<NotSupportedException>(() => ((IList<CurioRecordId>)rows[0].SourceIds)[0] = default);
        _left.Update(rows[0].SourceId, Row(1, 10, "changed"));
        Assert.That(rows[0].Record.Values[1], Is.EqualTo(new CurioValue.Text("B")));
        Assert.That(query.Execute().First().Record.Values[1], Is.EqualTo(new CurioValue.Text("changed")));
    }

    [Test]
    public void JoinCanUseFilteredProjectedAndIndexedInputs()
    {
        Seed(); var index = _connection.Indexes.Create("ids", _left.Definition.Id, "id");
        var left = CurioQuery.IndexScan(_left, index, new CurioValue.Int64(3));
        var right = Right.Select(new CurioProjection("key", Col("owner")));
        var query = left.Join(right, On("p.id", "i.key"), leftAlias: "p", rightAlias: "i");
        Assert.That(Ids(query.Execute()), Is.EqualTo(new long[] { 3 }));
    }

    [Test]
    public void JoinBindingRejectsUnqualifiedColumnsBadKindsAliasesAndTypeMismatch()
    {
        Assert.Throws<CurioException>(() => Left.Join(Right, On("id")));
        Assert.Throws<CurioException>(() => Left.Join(Right, On("left.id", "right.label")));
        Assert.Throws<CurioException>(() => Left.Join(Right, On(), (CurioJoinKind)99));
        Assert.Throws<CurioException>(() => Left.Join(Right, On(), leftAlias: "same", rightAlias: "SAME"));
        Assert.Throws<CurioException>(() => Left.Join(Right, On(), leftAlias: "bad.alias"));
        Assert.Throws<CurioException>(() => Left.Join(Right, On("left..id")));
        var query = Left; for (var i = 1; i < CurioQuery.MaxOperators; i++) query = query.Limit(1);
        Assert.Throws<CurioException>(() => query.Join(Right, On()));
    }

    [Test]
    public void WideRowsAlwaysNullKeysAndJoinedColumnBoundsAreExplicit()
    {
        Seed();
        var projected = Left.Select(Enumerable.Range(0, 64).Select(index =>
            new CurioProjection("c" + index, index == 0 ? new CurioScalarExpression.Literal(CurioValue.Null) : Col("label"))).ToArray());
        Assert.That(projected.OrderBy(new CurioSortKey("c0")).Execute().Select(row => row.SourceId.Slot), Is.EqualTo(new ushort[] { 0, 1, 2, 3 }));
        var wide = projected.Join(projected, new CurioPredicate.Constant(CurioTruth.True));
        Assert.That(wide.Columns.Count, Is.EqualTo(128));
        Assert.That(wide.Limit(1).Execute().Single().Record.Values.Count, Is.EqualTo(128));
        var widest = wide.Join(wide, new CurioPredicate.Constant(CurioTruth.True));
        Assert.That(widest.Columns.Count, Is.EqualTo(256));
        Assert.Throws<CurioException>(() => widest.Join(projected, new CurioPredicate.Constant(CurioTruth.True)));
        var large = Left.Select(new CurioProjection("label", new CurioScalarExpression.Literal(new CurioValue.Text(new string('x', 3000)))),
            new CurioProjection("again", new CurioScalarExpression.Literal(new CurioValue.Text(new string('x', 3000)))));
        Assert.That(large.OrderBy(new CurioSortKey("label")).Execute().Count(), Is.EqualTo(4));
    }

    [Test]
    public void SortingSurfacesLaterInputCorruptionBeforeYieldAndReleasesScope()
    {
        _left.Insert(Row(1, 1, new string('x', 3000))); _left.Insert(Row(2, 2, new string('x', 3000)));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(1); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear();
        Assert.That(Left.Limit(1).Execute().Count(), Is.EqualTo(1));
        Assert.Throws<CurioException>(() => Left.OrderBy(new CurioSortKey("id")).Limit(1).Execute().First());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _right.Insert(new CurioRecord(CurioValue.Null, new CurioValue.Text("released")));
    }

    [Test]
    public void TemporalJoinEqualityUsesInstantsRatherThanOffsets()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("instants", new CurioColumn("instant", CurioColumnType.DateTimeZ)));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2026-01-01T05:45:00+05:45")));
        table.Insert(new CurioRecord(CurioTemporal.Parse("datetimez", "2025-12-31T19:00:00-05:00")));
        var source = CurioQuery.TableScan(table);
        var rows = source.Join(source, On("left.instant", "right.instant")).Execute().ToArray();
        Assert.That(rows.Length, Is.EqualTo(4));
        Assert.That(rows.All(row => row.SourceIds.Count == 2), Is.True);
    }

    [Test]
    public void CrossDatabaseJoinsAreRejected()
    {
        using var connection = CurioConnection.Open("Data Source=" + Path.Combine(_path, "foreign"));
        var table = connection.Catalog.CreateTable(new CurioTableSchema("foreign", new CurioColumn("owner", CurioColumnType.Int64)));
        Assert.Throws<CurioException>(() => Left.Join(CurioQuery.TableScan(table), On()));
    }

    void CorruptRight()
    {
        using var file = CurioFile.Open(Path.Combine(_path, "table-00000002.dat"));
        var page = file.Read(0); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush();
        _connection.BufferPool.Clear();
    }
    [Test]
    public void EmptyLeftDoesNotPullCorruptRightAndReadErrorsReleaseScopes()
    {
        Seed(); var query = Left.Join(Right, On()); CorruptRight();
        Assert.That(Left.Limit(0).Join(Right, On()).Execute(), Is.Empty);
        Assert.Throws<CurioException>(() => query.Execute().ToArray());
        Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
        _left.Insert(Row(8, 8, "released"));
    }

    [Test]
    public void JoinLimitDoesNotPullAnExtraLeftRowAndBreakReleasesBufferedRightScope()
    {
        _left.Insert(Row(1, 1, new string('x', 3000))); _left.Insert(Row(2, 2, new string('x', 3000)));
        _right.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("x")));
        using (var file = CurioFile.Open(Path.Combine(_path, "table-00000001.dat")))
        { var page = file.Read(1); page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord())); file.Write(page); file.Flush(); }
        _connection.BufferPool.Clear(); var query = Left.Join(Right, On());
        using (var cursor = query.Limit(1).Execute().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True); Assert.That(cursor.Current.SourceIds.Count, Is.EqualTo(2));
            Assert.That(_connection.BufferPool.Stats.PinnedFrames, Is.Zero);
            Assert.Throws<CurioException>(() => _right.Insert(new CurioRecord(CurioValue.Null, new CurioValue.Text("blocked"))));
            Assert.Throws<CurioException>(() => _connection.Dispose());
        }
        Assert.That(query.Limit(1).Execute().Count(), Is.EqualTo(1));
        Assert.Throws<CurioException>(() => query.Execute().ToArray());
        _right.Insert(new CurioRecord(CurioValue.Null, new CurioValue.Text("released")));
    }

    (int Code, string Output, string Error) Cli(params string[] flags)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run([_path, "query", "people", .. flags], output, error);
        return (code, output.ToString(), error.ToString());
    }
    [Test]
    public void WorkedDiagramResultsAgreeWithTheExecutor()
    {
        _left.Insert(Row(1, 1, "one")); _left.Insert(Row(2, 2, "two"));
        foreach (var label in new[] { "X", "Y" }) _right.Insert(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text(label)));
        var rows = Left.Join(Right, On(), CurioJoinKind.Left)
            .Select(new CurioProjection("id", Col("left.id")), new CurioProjection("item", Col("right.label")))
            .OrderBy(new CurioSortKey("id", CurioSortDirection.Descending)).Limit(2).Execute().ToArray();
        var diagram = System.Xml.Linq.XDocument.Parse(ACM.Curio.Cli.Documentation.DocsCatalog.ReadResource("Assets.query-flow.svg"));
        Assert.That(rows.Select(row => row.SourceIds.Count), Is.EqualTo(new[] { 1, 2 }));
        for (var index = 0; index < rows.Length; index++)
        {
            var id = ((CurioValue.Int64)rows[index].Record.Values[0]).Value;
            var value = rows[index].Record.Values[1] is CurioValue.Text text ? text.Value : "NULL";
            Assert.That(diagram.Descendants().Single(element => (string?)element.Attribute("id") == "result-" + index).Value, Is.EqualTo($"{id} | {value}"));
        }
    }

    [Test]
    public void CliOrdersJoinsExplainsLineageAndLeavesStorageUnchanged()
    {
        Seed(); _connection.Dispose();
        var before = Directory.GetFiles(_path).ToDictionary(path => path, File.ReadAllBytes);
        var result = Cli("--join", "left", "items", "id", "owner", "--select", "left.id:id,right.label:item",
            "--order-by", "id:desc:last,item:asc:first", "--limit", "2");
        Assert.That(result.Code, Is.Zero, result.Error);
        using var json = JsonDocument.Parse(result.Output);
        var rows = json.RootElement.GetProperty("rows");
        Assert.That(rows.GetArrayLength(), Is.EqualTo(2));
        Assert.That(rows[0].GetProperty("values")[0].GetProperty("value").GetString(), Is.EqualTo("4"));
        Assert.That(rows[0].GetProperty("values")[1].GetProperty("type").GetString(), Is.EqualTo("null"));
        Assert.That(rows[0].GetProperty("sourceIds").GetArrayLength(), Is.EqualTo(1));
        Assert.That(rows[1].GetProperty("sourceIds").GetArrayLength(), Is.EqualTo(2));
        var explain = Cli("--join", "inner", "items", "id", "owner", "--order-by", "left.id", "--explain");
        Assert.That(explain.Code, Is.Zero, explain.Error);
        using var plan = JsonDocument.Parse(explain.Output);
        Assert.That(plan.RootElement.GetProperty("plan").GetProperty("kind").GetString(), Is.EqualTo("Sort"));
        Assert.That(plan.RootElement.TryGetProperty("rows", out _), Is.False);
        foreach (var flags in new[] { new[] { "--order-by", "id", "--buffer-rows", "1" },
                     new[] { "--join", "inner", "items", "id", "owner", "--buffer-bytes", "1" }, new[] { "--order-by", "missing", "--limit", "0" } })
        { var error = Cli(flags); Assert.That(error.Code, Is.EqualTo(1)); Assert.That(error.Output, Is.Empty); }
        Assert.That(Directory.GetFiles(_path).Order(), Is.EqualTo(before.Keys.Order()));
        foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
    }

    [TestCase("--join outer items id owner")]
    [TestCase("--join inner items id")]
    [TestCase("--join inner items id owner --join left items id owner")]
    [TestCase("--order-by id:sideways")]
    [TestCase("--order-by id:asc:middle")]
    [TestCase("--order-by id,,score")]
    [TestCase("--order-by id:asc:last:extra")]
    [TestCase("--buffer-rows 0 --order-by id")]
    [TestCase("--buffer-bytes -1 --order-by id")]
    [TestCase("--buffer-rows 2")]
    public void CliInvalidSyntaxNeverOpensStorage(string flags)
    {
        var path = Path.Combine(_path, "never-open"); using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run([path, "query", "people", .. flags.Split(' ')], output, error);
        Assert.That(code, Is.EqualTo(2)); Assert.That(output.ToString(), Is.Empty); Assert.That(Directory.Exists(path), Is.False);
    }
}
