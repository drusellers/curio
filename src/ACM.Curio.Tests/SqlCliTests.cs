using System.Data.Common;
using System.Text.Json;
using ACM.Curio.Cli;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlCliTests
{
    static (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(args, output, error); return (code, output.ToString(), error.ToString());
    }
    [TestCase("SELECT p.id FROM people p LEFT JOIN items i ON p.id=i.owner WHERE p.id=@id ORDER BY p.id DESC LIMIT 2;", "select")]
    [TestCase("INSERT INTO t (id,name) VALUES (9223372036854775808,'Dru''s 👋')", "insert")]
    [TestCase("UPDATE t SET name=@name WHERE id=1", "update")]
    [TestCase("DELETE FROM t WHERE id=1", "delete")]
    [TestCase("CREATE TABLE t (id BIGINT NOT NULL, name TEXT)", "createTable")]
    [TestCase("DROP TABLE IF EXISTS t", "dropTable")]
    public void AllStatementKindsProduceSyntaxJson(string sql, string kind)
    {
        var result = Run("sql", "parse", sql);
        Assert.That(result.Code, Is.Zero, result.Error); Assert.That(result.Error, Is.Empty);
        using var json = JsonDocument.Parse(result.Output);
        Assert.That(json.RootElement.GetProperty("ast").GetProperty("kind").GetString(), Is.EqualTo(kind));
        Assert.That(json.RootElement.GetProperty("statistics").GetProperty("memoEntries").GetInt32(), Is.GreaterThan(0));
    }
    [TestCase("SELECT id FROM t WHERE")]
    [TestCase("INSERT INTO t VALUES (1,)")]
    [TestCase("UPDATE t SET")]
    [TestCase("DELETE t")]
    [TestCase("CREATE TABLE t (id VARCHAR(8))")]
    [TestCase("DROP DATABASE t")]
    public void SyntaxFailuresHaveUsageExitCodeAndNoPartialJson(string sql)
    {
        var result = Run("sql", "parse", sql);
        Assert.That(result.Code, Is.EqualTo(2)); Assert.That(result.Output, Is.Empty);
        Assert.That(result.Error, Does.Contain("offset"));
    }
    [Test]
    public void HelpUsageLimitsAndCancellationDoNotNeedADatabase()
    {
        Assert.That(Run("sql").Output, Does.Contain("syntax only"));
        Assert.That(Run("sql", "--help").Code, Is.Zero);
        Assert.That(Run("sql", "parse").Code, Is.EqualTo(2));
        Assert.That(Run("sql", "execute", "SELECT id FROM t").Code, Is.EqualTo(2));
        Assert.That(Run("sql", "parse", "SELECT id FROM t", "extra").Code, Is.EqualTo(2));
        var large = Run("sql", "parse", new string('x', 65_537));
        Assert.That(large.Code, Is.EqualTo(2)); Assert.That(large.Output, Is.Empty); Assert.That(large.Error, Does.Contain("InputLength"));
        using var cts = new CancellationTokenSource(); cts.Cancel(); using var output = new StringWriter(); using var error = new StringWriter();
        Assert.That(CliApplication.RunAsync(["sql", "parse", "SELECT id FROM t"], output, error, cts.Token).GetAwaiter().GetResult(), Is.EqualTo(1));
        Assert.That(output.ToString(), Is.Empty);
    }
    [Test]
    public void DdlAndMutationsAreOnlyParsedEvenWithAnOpenRealDatabase()
    {
        var path = Path.Combine(Path.GetTempPath(), "curio-sql-no-exec-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = path }.ConnectionString);
            var table = connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64)));
            table.Insert(new CurioRecord(new CurioValue.Int64(1)));
            var files = Directory.GetFiles(path);
            var primary = Path.Combine(path, "primary.dat");
            // The live connection exclusively owns primary.dat; snapshot the other files and its empty length.
            var before = files.Where(file => file != primary).ToDictionary(file => file, File.ReadAllBytes);
            Assert.That(new FileInfo(primary).Length, Is.Zero);
            foreach (var sql in new[] { "DROP TABLE people", "CREATE TABLE other (id BIGINT)", "DELETE FROM people", "UPDATE people SET id=2", "INSERT INTO people VALUES (2)" })
                Assert.That(Run("sql", "parse", sql).Code, Is.Zero);
            Assert.That(table.Scan().Count, Is.EqualTo(1));
            Assert.That(((CurioValue.Int64)table.Scan()[0].Record.Values[0]).Value, Is.EqualTo(1));
            Assert.That(Directory.GetFiles(path).Order(), Is.EqualTo(files.Order()));
            Assert.That(new FileInfo(primary).Length, Is.Zero);
            foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
        }
        finally { Directory.Delete(path, true); }
    }
}
