using System.Collections;
using System.Globalization;
using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Tests;

[TestFixture]
public class SqlRobustnessTests
{
    [Test]
    public void CollectionsAreImmutableAndLibraryDoesNotReferenceTheDatabase()
    {
        var statement = (SqlSelectStatement)SqlParser.Parse("SELECT id,name FROM t").Value;
        Assert.Throws<NotSupportedException>(() => ((IList<SqlSelectItem>)statement.Items)[0] = statement.Items[1]);
        var refs = typeof(SqlParser).Assembly.GetReferencedAssemblies().Select(value => value.Name).ToArray();
        Assert.That(refs, Does.Contain("ACM.Curio.Parsing")); Assert.That(refs, Does.Not.Contain("ACM.Curio")); Assert.That(refs, Does.Not.Contain("curio"));
        Assert.That(refs.Any(value => value!.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase)), Is.False);
    }
    [TestCase(64, true)]
    [TestCase(65, false)]
    public void ProjectionColumnAssignmentAndDdlListBoundsAreExplicit(int count, bool success)
    {
        var names = Enumerable.Range(0, count).Select(index => "c" + index).ToArray();
        foreach (var sql in new[] {
            "SELECT " + string.Join(',', names) + " FROM t",
            "INSERT INTO t (" + string.Join(',', names) + ") VALUES (1)",
            "UPDATE t SET " + string.Join(',', names.Select(name => name + "=1")),
            "CREATE TABLE t (" + string.Join(',', names.Select(name => name + " BIGINT")) + ")" })
            Assert.That(SqlParser.Parse(sql).Success, Is.EqualTo(success), sql);
    }
    [TestCase(64, true)]
    [TestCase(65, false)]
    public void ValuesRowsHaveAnIndependentBound(int count, bool success)
    {
        Assert.That(SqlParser.Parse("INSERT INTO t VALUES " + string.Join(',', Enumerable.Repeat("(1)", count))).Success, Is.EqualTo(success));
    }
    [TestCase(8, true)]
    [TestCase(9, false)]
    public void JoinCountIsBounded(int count, bool success)
    {
        var text = "SELECT t.id FROM t" + string.Concat(Enumerable.Range(0, count).Select(index => $" JOIN q{index} ON t.id=q{index}.id"));
        Assert.That(SqlParser.Parse(text).Success, Is.EqualTo(success));
    }
    [Test]
    public void IndependentResourceLimitsCancellationAndRepeatedSessionsWork()
    {
        const string sql = "SELECT id FROM t";
        Assert.That(SqlParser.Parse(sql, new PegOptions(MaxInputLength: sql.Length, MaxDepth: 256)).Success, Is.True);
        Assert.That(Assert.Throws<PegLimitException>(() => SqlParser.Parse(sql, new PegOptions(MaxInputLength: sql.Length - 1)))!.Kind, Is.EqualTo(PegLimitKind.InputLength));
        Assert.That(Assert.Throws<PegLimitException>(() => SqlParser.Parse(sql, new PegOptions(MaxMemoEntries: 1)))!.Kind, Is.EqualTo(PegLimitKind.MemoEntries));
        Assert.That(Assert.Throws<PegLimitException>(() => SqlParser.Parse(sql, new PegOptions(MaxEvaluations: 1)))!.Kind, Is.EqualTo(PegLimitKind.Evaluations));
        Assert.That(Assert.Throws<PegLimitException>(() => SqlParser.Parse(sql, new PegOptions(MaxDepth: 1)))!.Kind, Is.EqualTo(PegLimitKind.Depth));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlParser.Parse(sql, cancellationToken: cts.Token));
        Assert.That(SqlParser.Parse(sql).Success, Is.True);
        var first = SqlParser.Parse(sql).Statistics; var second = SqlParser.Parse(sql).Statistics;
        Assert.That(first, Is.EqualTo(second));
    }
    [Test]
    public void AdversarialNestingAndAstSizeFailWithoutStackOverflow()
    {
        var text = "SELECT id FROM t WHERE " + new string('(', 100) + "id=1" + new string(')', 100);
        Assert.That(Assert.Throws<PegLimitException>(() => SqlParser.Parse(text))!.Kind, Is.EqualTo(PegLimitKind.Depth));
        var rows = string.Join(',', Enumerable.Repeat("(" + string.Join(',', Enumerable.Repeat("1", 64)) + ")", 64));
        var error = Assert.Throws<SqlSyntaxLimitException>(() => SqlParser.Parse("INSERT INTO t VALUES " + rows,
            new PegOptions(MaxMemoEntries: 1_000_000, MaxEvaluations: 4_000_000, MaxDepth: 256)));
        Assert.That(error!.LimitName, Is.EqualTo("AST node count"));
        Assert.That(SqlParser.Parse("DROP TABLE t").Success, Is.True);
    }
    [Test]
    public void ErrorLocationsUseUtf16AndCrLf()
    {
        const string sql = "SELECT '👋' FROM t\r\nWHERE id=";
        var error = SqlParser.Parse(sql).Error!;
        Assert.That(error.Offset, Is.EqualTo(sql.Length)); Assert.That(error.Line, Is.EqualTo(2)); Assert.That(error.Column, Is.EqualTo(10));
    }
    [Test]
    public async Task SharedGrammarIsSafeAcrossIndependentParallelCallsAndCultures()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(index => Task.Run(() =>
                SqlParser.Parse($"insert into t values ({index.ToString(CultureInfo.InvariantCulture)},'i')"))));
            Assert.That(results.All(result => result.Success), Is.True);
            Assert.That(results.Select(result => ((SqlIntegerExpression)((SqlInsertStatement)result.Value).Rows[0].Values[0]).Text),
                Is.EqualTo(Enumerable.Range(0, 40).Select(index => index.ToString(CultureInfo.InvariantCulture))));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    static IEnumerable<SqlNode> Children(SqlNode parent)
    {
        foreach (var property in parent.GetType().GetProperties())
        {
            var value = property.GetValue(parent);
            if (value is SqlNode child) yield return child;
            else if (value is IEnumerable values and not string)
                foreach (var item in values) if (item is SqlNode node) yield return node;
        }
    }
    [TestCase(17)]
    [TestCase(104729)]
    [TestCase(8675309)]
    public void GeneratedStatementsHaveNestedSpansAndHandleTruncatedPrefixes(int seed)
    {
        var random = new Random(seed);
        for (var index = 0; index < 100; index++)
        {
            var number = random.Next(1, 100_000).ToString(CultureInfo.InvariantCulture); var table = "t" + index;
            var body = (index % 6) switch
            {
                0 => $"SELECT p.id AS result, 'Dru''s 👋;--' FROM {table} p LEFT JOIN q ON p.id=q.id WHERE NOT (p.id={number} OR q.id IS NULL) ORDER BY result DESC NULLS LAST LIMIT @n",
                1 => $"INSERT INTO {table} (id,name) VALUES ({number},'Dru''s 👋;--'),(@id,NULL)",
                2 => $"UPDATE {table} SET id={number},name='Dru''s 👋;--' WHERE id=@id",
                3 => $"DELETE FROM {table} WHERE id={number} AND name IS NOT NULL",
                4 => $"CREATE TABLE IF NOT EXISTS {table} (id INTEGER NOT NULL,name TEXT NULL,elapsed DURATION)",
                _ => $"DROP TABLE IF EXISTS {table}",
            };
            var sql = "/*lead*/\r\n" + body + "; --tail";
            var result = SqlParser.Parse(sql);
            Assert.That(result.Success, Is.True, result.Error?.ToString());
            var stack = new Stack<SqlNode>(); stack.Push(result.Value);
            while (stack.TryPop(out var node))
            {
                Assert.That(node.Span.Start, Is.GreaterThanOrEqualTo(10)); Assert.That(node.Span.End, Is.LessThanOrEqualTo(sql.IndexOf("; --tail", StringComparison.Ordinal) + 1));
                Assert.That(node.Span.Length, Is.GreaterThan(0));
                foreach (var child in Children(node))
                {
                    Assert.That(child.Span.Start, Is.GreaterThanOrEqualTo(node.Span.Start));
                    Assert.That(child.Span.End, Is.LessThanOrEqualTo(node.Span.End)); stack.Push(child);
                }
            }
            // Every prefix is a controlled result, not necessarily invalid (some prefixes are complete statements).
            for (var cut = 0; cut < body.Length; cut += 3)
            {
                var prefix = SqlParser.Parse(body[..cut]);
                if (!prefix.Success) Assert.That(prefix.Error!.Offset, Is.InRange(0, cut));
            }
        }
    }
}
