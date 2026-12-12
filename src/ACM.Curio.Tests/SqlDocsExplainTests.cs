using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ACM.Curio.Cli;
using ACM.Curio.Cli.Documentation;
using ACM.Curio.Types;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlDocsExplainTests
{
    WebApplication _app = null!;
    HttpClient _client = null!;
    string _origin = "";
    [SetUp]
    public async Task Setup()
    {
        _app = DocsServer.Create(0); await _app.StartAsync();
        _origin = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        _client = new HttpClient { BaseAddress = new Uri(_origin) };
    }
    [TearDown]
    public async Task Teardown() { _client.Dispose(); await _app.StopAsync(); await _app.DisposeAsync(); }
    HttpRequestMessage Request(string sql, string? origin = "default")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/sql/explain") { Content = new StringContent(sql, Encoding.UTF8, "text/plain") };
        if (origin is not null) request.Headers.Add("Origin", origin == "default" ? _origin : origin);
        return request;
    }
    async Task<JsonDocument> Explain(string sql, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = Request(sql); using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(expected));
        Assert.That(response.Headers.CacheControl!.NoStore, Is.True);
        Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
    static string[] DemoDirectories() => Directory.GetDirectories(Path.GetTempPath(), "curio-docs-explain-*").Order().ToArray();
    [Test]
    public async Task DemoExplainMatchesTheRealCliPlanAndSchemaAndCleansItsTemporaryCatalog()
    {
        var before = DemoDirectories();
        using var schema = JsonDocument.Parse(await _client.GetStringAsync("/assets/sql-demo-schema.json"));
        var directory = Directory.CreateTempSubdirectory("curio-docs-explain-comparison-");
        try
        {
            using (var connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = directory.FullName }.ConnectionString))
                foreach (var table in schema.RootElement.GetProperty("tables").EnumerateArray())
                    connection.Catalog.CreateTable(new CurioTableSchema(table.GetProperty("name").GetString()!,
                        table.GetProperty("columns").EnumerateArray().Select(column => new CurioColumn(column.GetProperty("name").GetString()!,
                            Enum.Parse<CurioColumnType>(column.GetProperty("type").GetString()!, ignoreCase: true), column.GetProperty("nullable").GetBoolean())).ToArray()));
            const string sql = "SELECT p.id, p.name AS person, i.item, NULL AS absent FROM people p LEFT JOIN items i ON p.id=i.owner WHERE p.score >= 10 OR p.name IS NULL ORDER BY p.score DESC, person NULLS FIRST LIMIT 2";
            using var result = await Explain(sql);
            Assert.That(result.RootElement.GetProperty("schema").GetString(), Is.EqualTo("demo"));
            Assert.That(result.RootElement.GetProperty("ast").GetProperty("kind").GetString(), Is.EqualTo("select"));
            var explanation = result.RootElement.GetProperty("explanation");
            Assert.That(explanation.TryGetProperty("rows", out _), Is.False);
            Assert.That(result.RootElement.GetRawText(), Does.Not.Contain("curio-docs-explain-"));
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.That(CliApplication.Run([directory.FullName, "sql", "execute", sql, "--explain"], output, error), Is.Zero, error.ToString());
            using var cli = JsonDocument.Parse(output.ToString());
            Assert.That(explanation.GetProperty("columns").GetRawText(), Is.EqualTo(JsonSerializer.Serialize(cli.RootElement.GetProperty("columns"))));
            AssertPlan(explanation.GetProperty("plan"), cli.RootElement.GetProperty("plan"), directory.FullName);
        }
        finally { directory.Delete(true); }
        Assert.That(DemoDirectories(), Is.EqualTo(before));
    }
    static void AssertPlan(JsonElement demo, JsonElement cli, string directory)
    {
        Assert.That(demo.GetProperty("kind").GetString(), Is.EqualTo(cli.GetProperty("kind").GetString()));
        Assert.That(demo.GetProperty("description").GetString(), Is.EqualTo(cli.GetProperty("description").GetString()!.Replace(directory, "<demo>", StringComparison.Ordinal)));
        var inputs = demo.GetProperty("inputs").EnumerateArray().ToArray();
        var cliInputs = cli.GetProperty("inputs").EnumerateArray().ToArray();
        Assert.That(inputs.Length, Is.EqualTo(cliInputs.Length));
        for (var i = 0; i < inputs.Length; i++) AssertPlan(inputs[i], cliInputs[i], directory);
    }
    [TestCase("SELECT id FROM missing", "Unknown table")]
    [TestCase("SELECT missing FROM people", "Unknown column")]
    [TestCase("SELECT id FROM people WHERE id='1'", "same scalar type")]
    [TestCase("SELECT id, score AS id FROM people", "Duplicate output name")]
    [TestCase("SELECT id FROM people LIMIT 2147483648", "LIMIT must")]
    [TestCase("SELECT id FROM people ORDER BY missing LIMIT 0", "Unknown column")]
    [TestCase("SELECT p.id FROM people p JOIN items i ON p.id=z.owner", "Unknown table qualifier")]
    [TestCase("SELECT id FROM people WHERE id=@id", "Missing parameter binding")]
    [TestCase("INSERT INTO people (id) VALUES (1)", "Only SELECT")]
    [TestCase("UPDATE people SET id=2", "Only SELECT")]
    [TestCase("DELETE FROM people", "Only SELECT")]
    [TestCase("DROP TABLE people", "Only SELECT")]
    [TestCase("CREATE TABLE people (id BIGINT)", "Only SELECT")]
    public async Task BindingErrorsHaveNoFakePlansAndCleanUp(string sql, string message)
    {
        var before = DemoDirectories();
        using var result = await Explain(sql, HttpStatusCode.UnprocessableEntity);
        var error = result.RootElement.GetProperty("error");
        Assert.That(error.GetProperty("kind").GetString(), Is.EqualTo("binding"));
        Assert.That(error.GetProperty("message").GetString(), Does.Contain(message));
        Assert.That(error.GetProperty("offset").GetInt32(), Is.GreaterThanOrEqualTo(0));
        Assert.That(result.RootElement.TryGetProperty("explanation", out _), Is.False);
        Assert.That(DemoDirectories(), Is.EqualTo(before));
    }
    [Test]
    public async Task BindingDiagnosticsUseUtf16SpansAndCrLfLocationsWhileParseRemainsSyntaxOnly()
    {
        const string sql = "SELECT '👋' AS greeting, id\r\nFROM people\r\nWHERE missing=1";
        using var result = await Explain(sql, HttpStatusCode.UnprocessableEntity);
        var error = result.RootElement.GetProperty("error");
        Assert.That(error.GetProperty("offset").GetInt32(), Is.EqualTo(sql.IndexOf("missing", StringComparison.Ordinal)));
        Assert.That(error.GetProperty("length").GetInt32(), Is.EqualTo(7));
        Assert.That(error.GetProperty("line").GetInt32(), Is.EqualTo(3));
        Assert.That(error.GetProperty("column").GetInt32(), Is.EqualTo(7));
        using var request = Request(sql); request.RequestUri = new Uri("/api/sql/parse", UriKind.Relative);
        using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var parse = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(parse.RootElement.TryGetProperty("explanation", out _), Is.False);
    }
    [Test]
    public async Task SyntaxAndResourceErrorsRemainDistinctFromBindingErrors()
    {
        using var syntax = await Explain("SELECT id FROM people WHERE", HttpStatusCode.BadRequest);
        Assert.That(syntax.RootElement.GetProperty("error").GetProperty("kind").GetString(), Is.EqualTo("syntax"));
        using var limit = await Explain("SELECT id FROM people WHERE " + new string('(', 100) + "id=1" + new string(')', 100), HttpStatusCode.UnprocessableEntity);
        Assert.That(limit.RootElement.GetProperty("error").GetProperty("kind").GetString(), Is.EqualTo("limit"));
        using var size = await Explain(new string('x', 65_537), HttpStatusCode.RequestEntityTooLarge);
        Assert.That(size.RootElement.GetProperty("error").GetProperty("kind").GetString(), Is.EqualTo("size"));
    }
    [TestCase(null)]
    [TestCase("null")]
    [TestCase("https://evil.example")]
    [TestCase("http://127.0.0.1:1")]
    public async Task ExplainRequiresSameOrigin(string? origin)
    {
        using var request = Request("SELECT id FROM people", origin); using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
    [Test]
    public async Task ExplainRejectsForeignHostCrossSiteMediaAndInvalidUtf8AndHasNoGetExecutionRoute()
    {
        using var host = Request("SELECT id FROM people"); host.Headers.Host = "evil.example:" + new Uri(_origin).Port;
        using var foreign = await _client.SendAsync(host); Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using var site = Request("SELECT id FROM people"); site.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var crossed = await _client.SendAsync(site); Assert.That(crossed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using var media = Request("SELECT id FROM people"); media.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var wrong = await _client.SendAsync(media); Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
        using var encoding = Request(""); encoding.Content = new ByteArrayContent([0xff]); encoding.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var invalid = await _client.SendAsync(encoding); Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var get = await _client.GetAsync("/api/sql/explain"); Assert.That(get.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        using var execute = await _client.PostAsync("/api/sql/execute", new StringContent("SELECT id FROM people"));
        Assert.That(execute.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
    [Test]
    public async Task ExplainCannotAccessOrAlterAnOpenUserDatabase()
    {
        var directory = Directory.CreateTempSubdirectory("curio-docs-user-database-");
        try
        {
            using var connection = CurioConnection.Open("Data Source=" + directory.FullName);
            var table = connection.Catalog.CreateTable(new CurioTableSchema("private_table", new CurioColumn("secret", CurioColumnType.Text)));
            table.Insert(new CurioRecord(new CurioValue.Text("private data")));
            var before = Directory.GetFiles(directory.FullName).Where(path => Path.GetFileName(path) != "primary.dat").ToDictionary(path => path, File.ReadAllBytes);
            using (await Explain("SELECT * FROM private_table", HttpStatusCode.UnprocessableEntity)) { }
            using (await Explain("SELECT * FROM people")) { }
            Assert.That(table.Scan().Single().Record.Values[0], Is.EqualTo(new CurioValue.Text("private data")));
            Assert.That(new FileInfo(Path.Combine(directory.FullName, "primary.dat")).Length, Is.Zero);
            foreach (var file in before) Assert.That(File.ReadAllBytes(file.Key), Is.EqualTo(file.Value));
            Assert.That(Directory.GetFiles(directory.FullName), Has.Length.EqualTo(before.Count + 1));
        }
        finally { directory.Delete(true); }
    }
    [TestCase("select-explain")]
    [TestCase("select-join")]
    public async Task PlaygroundServesExplainControlsPlanOutputAndAnExplainableExample(string exampleId)
    {
        var html = await _client.GetStringAsync("/sql/playground");
        Assert.That(html, Does.Contain("id=\"explain-sql\""));
        Assert.That(html, Does.Contain("<ul id=\"sql-plan\" class=\"plan-tree\" aria-label=\"Query operators\"></ul>"));
        Assert.That(html, Does.Contain("Expand or collapse an operator"));
        Assert.That(html, Does.Contain("id=\"sql-plan-json\""));
        Assert.That(html, Does.Contain("id=\"sql-columns\""));
        Assert.That(html, Does.Contain("Statement structure"));
        Assert.That(html, Does.Contain("Raw AST JSON"));
        Assert.That(html, Does.Contain("id=\"sql-ast-json\""));
        Assert.That(html, Does.Not.Contain("<code id=\"sql-ast\""));
        Assert.That(html, Does.Contain("id=\"demo-schema\""));
        using var examples = JsonDocument.Parse(await _client.GetStringAsync("/assets/sql-examples.json"));
        var example = examples.RootElement.EnumerateArray().Single(item => item.GetProperty("id").GetString() == exampleId);
        using var result = await Explain(example.GetProperty("sql").GetString()!);
        Assert.That(result.RootElement.GetProperty("explanation").GetProperty("plan").GetProperty("kind").GetString(), Is.EqualTo("Limit"));
        if (exampleId == "select-join") Assert.That(result.RootElement.GetProperty("explanation").GetRawText(), Does.Contain("NestedLoopJoin"));
    }
}
