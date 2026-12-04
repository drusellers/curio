using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACM.Curio.Cli.Documentation;
using ACM.Curio.Sql;
using Markdig;
using Markdig.Syntax;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class SqlPlaygroundTests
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
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/sql/parse") { Content = new StringContent(sql, Encoding.UTF8, "text/plain") };
        if (origin is not null) request.Headers.Add("Origin", origin == "default" ? _origin : origin);
        return request;
    }
    async Task<JsonDocument> Parse(string sql, HttpStatusCode expected)
    {
        using var request = Request(sql); using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(expected));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
        Assert.That(response.Headers.CacheControl!.NoStore, Is.True);
        Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    [TestCase("SELECT id FROM people", "select")]
    [TestCase("INSERT INTO t VALUES (9223372036854775808, '👋')", "insert")]
    [TestCase("UPDATE t SET id=@id WHERE id=1", "update")]
    [TestCase("DELETE FROM t", "delete")]
    [TestCase("CREATE TABLE t (id BIGINT NOT NULL)", "createTable")]
    [TestCase("DROP TABLE IF EXISTS t", "dropTable")]
    public async Task ApiInspectsEveryStatementFamily(string sql, string kind)
    {
        using var result = await Parse(sql, HttpStatusCode.OK);
        Assert.That(result.RootElement.GetProperty("success").GetBoolean(), Is.True);
        Assert.That(result.RootElement.GetProperty("ast").GetProperty("kind").GetString(), Is.EqualTo(kind));
        Assert.That(result.RootElement.GetProperty("statistics").GetProperty("memoEntries").GetInt32(), Is.GreaterThan(0));
    }
    [Test]
    public async Task MutationSyntaxNeverChangesAnOpenDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), "curio-playground-isolation-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var connection = CurioConnection.Open("Data Source=" + directory);
            var table = connection.Catalog.CreateTable(new CurioTableSchema("people", new CurioColumn("id", CurioColumnType.Int64)));
            table.Insert(new CurioRecord(new CurioValue.Int64(1)));
            var files = Directory.GetFiles(directory);
            var primary = Path.Combine(directory, "primary.dat");
            var before = files.Where(file => file != primary).ToDictionary(file => file, File.ReadAllBytes);
            foreach (var sql in new[] { "DROP TABLE people", "CREATE TABLE other (id BIGINT)", "DELETE FROM people", "UPDATE people SET id=2", "INSERT INTO people VALUES (2)" })
                using (await Parse(sql, HttpStatusCode.OK)) { }
            Assert.That(table.Scan().Single().Record.Values[0], Is.EqualTo(new CurioValue.Int64(1)));
            Assert.That(Directory.GetFiles(directory).Order(), Is.EqualTo(files.Order()));
            Assert.That(new FileInfo(primary).Length, Is.Zero);
            foreach (var pair in before) Assert.That(File.ReadAllBytes(pair.Key), Is.EqualTo(pair.Value));
        }
        finally { Directory.Delete(directory, true); }
    }
    [Test]
    public async Task SyntaxErrorsHaveExactUtf16PositionAndNoAst()
    {
        const string sql = "SELECT '👋' FROM t\r\nWHERE id=";
        using var result = await Parse(sql, HttpStatusCode.BadRequest);
        var error = result.RootElement.GetProperty("error");
        Assert.That(error.GetProperty("kind").GetString(), Is.EqualTo("syntax"));
        Assert.That(error.GetProperty("offset").GetInt32(), Is.EqualTo(sql.Length));
        Assert.That(error.GetProperty("line").GetInt32(), Is.EqualTo(2)); Assert.That(error.GetProperty("column").GetInt32(), Is.EqualTo(10));
        Assert.That(result.RootElement.TryGetProperty("ast", out _), Is.False);
    }
    [TestCase(null)]
    [TestCase("null")]
    [TestCase("https://evil.example")]
    [TestCase("http://127.0.0.1:1")]
    public async Task MissingOrForeignOriginsAreRejected(string? origin)
    {
        using var request = Request("SELECT id FROM t", origin); using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
    [Test]
    public async Task RebindingAndCrossSiteFetchesAreRejectedEvenWithAnOriginHeader()
    {
        using var request = Request("SELECT id FROM t"); request.Headers.Host = "evil.example:" + new Uri(_origin).Port;
        using var response = await _client.SendAsync(request); Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using var second = Request("SELECT id FROM t"); second.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var crossed = await _client.SendAsync(second); Assert.That(crossed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using var third = Request("SELECT id FROM t", _origin + "/other");
        using var path = await _client.SendAsync(third); Assert.That(path.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
    [Test]
    public async Task WrongMediaTypeMalformedEncodingAndOversizeInputAreBounded()
    {
        using var json = Request("SELECT id FROM t"); json.Content!.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var wrong = await _client.SendAsync(json); Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
        using var invalid = Request(""); invalid.Content = new ByteArrayContent([0xff]); invalid.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var bad = await _client.SendAsync(invalid); Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var longText = await Parse(new string('a', 65_537), HttpStatusCode.RequestEntityTooLarge);
        Assert.That(longText.RootElement.GetProperty("error").GetProperty("kind").GetString(), Is.EqualTo("size"));
        using var large = Request(new string('a', 262_145)); using var oversized = await _client.SendAsync(large);
        Assert.That(oversized.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
    }
    [Test]
    public async Task ChunkedRequestsCannotBypassTheBodyLimit()
    {
        using var request = Request("");
        request.Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 70_000))));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain"); request.Headers.TransferEncodingChunked = true;
        using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
    }
    [Test]
    public async Task ParserLimitsAreNotReportedAsSyntaxOrSuccess()
    {
        var sql = "SELECT id FROM t WHERE " + new string('(', 100) + "id=1" + new string(')', 100);
        using var result = await Parse(sql, HttpStatusCode.UnprocessableEntity);
        Assert.That(result.RootElement.GetProperty("error").GetProperty("kind").GetString(), Is.EqualTo("limit"));
    }
    [Test]
    public async Task SaturatedReadersAreRejectedAndCancellationReleasesCapacity()
    {
        var address = new Uri(_origin);
        async Task<TcpClient> HoldBody()
        {
            var socket = new TcpClient(); await socket.ConnectAsync(address.Host, address.Port);
            var header = $"POST /api/sql/parse HTTP/1.1\r\nHost: {address.Authority}\r\nOrigin: {_origin}\r\nContent-Type: text/plain\r\nExpect: 100-continue\r\nContent-Length: 100\r\n\r\n";
            var stream = socket.GetStream(); await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
            // Kestrel sends 100 Continue when the handler first reads the body, after acquiring a slot.
            using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var response = new StringBuilder(); var buffer = new byte[256];
            while (!response.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var count = await stream.ReadAsync(buffer, safety.Token);
                Assert.That(count, Is.GreaterThan(0)); response.Append(Encoding.ASCII.GetString(buffer, 0, count));
            }
            Assert.That(response.ToString(), Does.Contain("100 Continue")); return socket;
        }
        using var first = await HoldBody(); using var second = await HoldBody();
        using (var request = Request("SELECT id FROM people"))
        {
            request.RequestUri = new Uri("/api/sql/explain", UriKind.Relative);
            using var response = await _client.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests)); // Parse and explain share admission slots.
        }
        first.Dispose(); second.Dispose();
        using var releasedBy = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var released = false;
        while (!released)
        {
            using var request = Request("SELECT id FROM t"); using var response = await _client.SendAsync(request, releasedBy.Token);
            released = response.StatusCode == HttpStatusCode.OK;
            if (!released) await Task.Delay(10, releasedBy.Token); // Poll real connection cancellation, not parser time.
        }
        Assert.That(released, Is.True);
    }
    [Test]
    public async Task SlowBodyDeadlineReturnsATransportErrorAndReleasesTheSlot()
    {
        var address = new Uri(_origin);
        using var socket = new TcpClient(); await socket.ConnectAsync(address.Host, address.Port);
        var stream = socket.GetStream();
        var header = $"POST /api/sql/parse HTTP/1.1\r\nHost: {address.Authority}\r\nOrigin: {_origin}\r\nContent-Type: text/plain\r\nContent-Length: 100\r\n\r\nSEL";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var response = new StringBuilder(); var buffer = new byte[4096];
        while (!response.ToString().Contains("cancelled", StringComparison.Ordinal))
        {
            var count = await stream.ReadAsync(buffer, safety.Token);
            if (count == 0) break;
            response.Append(Encoding.UTF8.GetString(buffer, 0, count));
        }
        Assert.That(response.ToString(), Does.Contain("408")); Assert.That(response.ToString(), Does.Contain("cancelled"));
        using var next = await Parse("SELECT id FROM t", HttpStatusCode.OK);
    }
    [Test]
    public async Task UnsupportedMethodsAndArbitraryFilesRemainUnavailable()
    {
        using var get = await _client.GetAsync("/api/sql/parse"); Assert.That(get.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        using var options = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Options, "/api/sql/parse"));
        Assert.That(options.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        using var file = await _client.GetAsync("/Documentation/playground.html"); Assert.That(file.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
    [Test]
    public async Task PlaygroundIsEmbeddedAccessibleAndCspAllowsOnlyItsOwnScriptAndConnections()
    {
        var html = await _client.GetStringAsync("/sql/playground");
        Assert.That(html, Does.Contain("<textarea")); Assert.That(html, Does.Contain("aria-live=\"polite\""));
        Assert.That(html, Does.Contain("<noscript>")); Assert.That(html, Does.Not.Contain("CURIOPLAYGROUND"));
        Assert.That(html, Does.Contain("src=\"/assets/sql-playground.js\""));
        using var page = await _client.GetAsync("/sql/playground/");
        var csp = page.Headers.GetValues("Content-Security-Policy").Single();
        Assert.That(csp, Does.Contain("script-src 'self'")); Assert.That(csp, Does.Contain("connect-src 'self'")); Assert.That(csp, Does.Not.Contain("unsafe-inline"));
        using var uppercase = await _client.GetAsync("/SQL/PLAYGROUND");
        Assert.That(uppercase.Headers.GetValues("Content-Security-Policy").Single(), Does.Contain("script-src 'self'"));
        using var reference = await _client.GetAsync("/sql/select");
        Assert.That(reference.Headers.GetValues("Content-Security-Policy").Single(), Does.Not.Contain("script-src"));
        using var script = await _client.GetAsync("/assets/sql-playground.js");
        Assert.That(script.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/javascript"));
        var js = await script.Content.ReadAsStringAsync(); Assert.That(js, Does.Not.Contain("innerHTML")); Assert.That(js, Does.Not.Contain("localStorage"));
        using var head = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/assets/sql-playground.js"));
        Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty);
    }
    [Test]
    public async Task AllPlaygroundExamplesUseTheRealParserAndReferenceExistingPages()
    {
        using var examples = JsonDocument.Parse(await _client.GetStringAsync("/assets/sql-examples.json"));
        foreach (var item in examples.RootElement.EnumerateArray())
        {
            var parsed = SqlParser.Parse(item.GetProperty("sql").GetString()!);
            Assert.That(parsed.Success, Is.EqualTo(item.GetProperty("valid").GetBoolean()), item.GetProperty("id").GetString());
            using var reference = await _client.GetAsync(item.GetProperty("reference").GetString()); Assert.That(reference.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }
    [TestCase("/sql/select")]
    [TestCase("/sql/insert")]
    [TestCase("/sql/update")]
    [TestCase("/sql/delete")]
    [TestCase("/sql/create-table")]
    [TestCase("/sql/drop-table")]
    public async Task StatementReferencesHaveConsistentSectionsAndParseableExamples(string route)
    {
        var page = DocsCatalog.Pages.Single(item => item.Route == route);
        var source = DocsCatalog.ReadResource(page.Source);
        foreach (var heading in new[] { "Synopsis", "Description", "Parameters", "Outputs", "Examples", "Diagnostics", "Compatibility", "See also" })
            Assert.That(source, Does.Contain("## " + heading));
        var examples = Markdown.Parse(source).Descendants<FencedCodeBlock>().Where(block => block.Info == "sql").ToArray();
        Assert.That(examples.Length, Is.GreaterThanOrEqualTo(2));
        foreach (var example in examples)
        {
            var parsed = SqlParser.Parse(example.Lines.ToString());
            Assert.That(parsed.Success, Is.True, parsed.Error?.ToString());
        }
        var html = await _client.GetStringAsync(route);
        Assert.That(html, Does.Contain("aria-label=\"SQL reference\""));
        Assert.That(html, Does.Contain($"href=\"{route}\" aria-current=\"page\""));
        foreach (Match link in Regex.Matches(html, "href=\"([^\"]+)\""))
        {
            var target = WebUtility.HtmlDecode(link.Groups[1].Value);
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") continue;
            if (target.StartsWith('#')) target = route + target;
            var pieces = target.Split('#', 2);
            using var destination = await _client.GetAsync(pieces[0]); Assert.That(destination.StatusCode, Is.EqualTo(HttpStatusCode.OK), target);
            if (pieces.Length == 2) Assert.That(await destination.Content.ReadAsStringAsync(), Does.Contain("id=\"" + pieces[1] + "\""), target);
        }
    }
}
