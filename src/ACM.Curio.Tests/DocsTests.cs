using System.Net;
using System.Xml.Linq;
using ACM.Curio.Cli;
using ACM.Curio.Cli.Documentation;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class DocsTests
{
    static string Address(IServiceProvider services) => services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    [TestCase("/", "Getting started &amp; CLI", "<pre><code")]
    [TestCase("/storage", "How data is stored", "/assets/storage-flow.svg")]
    [TestCase("/filesystem", "Filesystem layout", "/assets/filesystem.svg")]
    [TestCase("/pages", "Page anatomy", "/assets/page-layout.svg")]
    [TestCase("/tables", "Tables &amp; catalog", "table create people")]
    [TestCase("/buffer", "Buffer management", "LRU")]
    [TestCase("/wal/pages", "Page LSN &amp; no-steal contract", "not an enabled database format")]
    [TestCase("/wal/registry", "File registry &amp; adoption authority", "not activation")]
    [TestCase("/indexes", "Persistent indexes", "B+ trees")]
    [TestCase("/queries", "Relational queries", "pull-based relational executor")]
    [TestCase("/parsing", "PEG &amp; packrat parsing", "packrat memoization")]
    [TestCase("/sql", "SQL reference", "DROP TABLE IF EXISTS")]
    [TestCase("/sql/select", "SELECT", "FROM is required")]
    [TestCase("/sql/insert", "INSERT", "SqlInsertStatement")]
    [TestCase("/sql/update", "UPDATE", "SqlUpdateStatement")]
    [TestCase("/sql/delete", "DELETE", "SqlDeleteStatement")]
    [TestCase("/sql/create-table", "CREATE TABLE", "SqlCreateTableStatement")]
    [TestCase("/sql/drop-table", "DROP TABLE", "SqlDropTableStatement")]
    [TestCase("/types", "Supported types", "<table>")]
    [TestCase("/format", "Storage format", "CRR0")]
    [TestCase("/plan", "Roadmap", "Implementation roadmap")]
    [TestCase("/plan/features", "SQL &amp; user-facing features", "Active track")]
    [TestCase("/plan/durability", "Paused durability roadmap", "Paused track")]
    [TestCase("/next-step", "Next step", "Next step:")]
    [TestCase("/history", "Project history", "History")]
    public async Task BundledPagesRenderWithNavigationAndMarkdown(string route, string title, string content)
    {
        await using var app = DocsServer.Create(0);
        await app.StartAsync();
        var address = Address(app.Services);
        Assert.That(new Uri(address).Host, Is.EqualTo("127.0.0.1"));
        using var client = new HttpClient { BaseAddress = new Uri(address) };
        using var response = await client.GetAsync(route);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/html"));
        var html = await response.Content.ReadAsStringAsync();
        Assert.That(html, Does.Contain($"<title>{title} · Curio docs</title>"));
        Assert.That(html, Does.Contain(content));
        Assert.That(html, Does.Contain($"href=\"{route}\" aria-current=\"page\""));
        Assert.That(html, Does.Contain("href=\"/styles.css\""));
        Assert.That(html, Does.Contain("Skip to content"));
        Assert.That(html, Does.Contain("<header class=\"site-header\">"));
        Assert.That(html, Does.Contain("aria-label=\"d / curio home\">d / curio</a>"));
        Assert.That(html, Does.Contain("<html lang=\"en\" data-theme=\"dtools\">"));
        if (route == "/") Assert.That(html, Does.Contain("<a href=\"/types\">TYPES.md</a>"));
        Assert.That(html, Does.Not.Contain("<script"));
        Assert.That(response.Headers.GetValues("Content-Security-Policy").Single(), Does.Contain("default-src 'none'"));
        Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single(), Is.EqualTo("nosniff"));
        await app.StopAsync();
    }

    [Test]
    public void RoadmapsKeepFeaturesActiveAndDurabilityResumeContractIntact()
    {
        var index = DocsCatalog.ReadResource("PLAN.md");
        var features = DocsCatalog.ReadResource("FEATURES.md");
        var durability = DocsCatalog.ReadResource("DURABILITY-ROADMAP.md");
        var next = DocsCatalog.ReadResource("NEXT_STEP.md");
        Assert.That(index, Does.Contain("FEATURES.md").And.Contain("DURABILITY-ROADMAP.md").And.Contain("not a gate"));
        Assert.That(features, Does.Contain("Active track").And.Contain("COUNT(*)").And.Contain("future work"));
        Assert.That(durability, Does.Contain("Paused track").And.Contain("68-byte capacity delta").And.Contain("adoption"));
        Assert.That(durability, Does.Contain("WAL-REGISTRY.md").And.Contain("power-cut").And.Contain("Windows"));
        Assert.That(next, Does.StartWith("# Next step: SELECT COUNT").And.Contain("not implemented"));
    }

    [Test]
    public async Task CssHeadAndSourceAliasesWorkWithoutServingTheFilesystem()
    {
        await using var app = DocsServer.Create(0);
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(Address(app.Services)) };
        using var css = await client.GetAsync("/styles.css");
        Assert.That(css.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(css.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/css"));
        var stylesheet = await css.Content.ReadAsStringAsync();
        Assert.That(stylesheet, Does.Contain("--dtools-bg: oklch(22.7741% .01057 163.864)"));
        Assert.That(stylesheet, Does.Contain("--dtools-action: color-mix(in oklab,"));
        Assert.That(stylesheet, Does.Contain("color-scheme: dark"));
        Assert.That(stylesheet, Does.Not.Contain("prefers-color-scheme"));
        Assert.That(stylesheet, Does.Not.Contain("@import"));
        Assert.That(stylesheet, Does.Contain("@media print"));
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/types"));
        Assert.That(head.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty);
        using var alias = await client.GetAsync("/TYPES.md");
        Assert.That(alias.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(alias.Headers.Location!.OriginalString, Is.EqualTo("/types"));
        foreach (var path in new[] { "/unknown", "/AGENT.md", "/mise.toml", "/etc/passwd", "/src/ACM.Curio/CurioPage.cs" })
        {
            using var response = await client.GetAsync(path);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), path);
        }
        using var post = await client.PostAsync("/types", new StringContent("write"));
        Assert.That(post.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
        await app.StopAsync();
    }

    [TestCase("storage-flow.svg", "/storage")]
    [TestCase("filesystem.svg", "/filesystem")]
    [TestCase("page-layout.svg", "/pages")]
    [TestCase("query-flow.svg", "/queries")]
    public async Task SvgAssetsAreEmbeddedAccessibleAndLinkedFromTheirGuide(string asset, string guide)
    {
        await using var app = DocsServer.Create(0);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(Address(app.Services)) };
        using var response = await client.GetAsync("/assets/" + asset);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("image/svg+xml"));
        var svg = XDocument.Parse(await response.Content.ReadAsStringAsync());
        var ns = XNamespace.Get("http://www.w3.org/2000/svg");
        Assert.That(svg.Root!.Name, Is.EqualTo(ns + "svg"));
        Assert.That(svg.Root.Attribute("viewBox"), Is.Not.Null);
        Assert.That(svg.Root.Attribute("role")!.Value, Is.EqualTo("img"));
        Assert.That(svg.Root.Element(ns + "title")!.Value, Is.Not.Empty);
        Assert.That(svg.Root.Element(ns + "desc")!.Value, Is.Not.Empty);
        Assert.That(svg.Descendants().Any(element => element.Name.LocalName is "script" or "foreignObject" or "image" or "style"), Is.False);
        Assert.That(svg.Descendants().Any(element => element.Attribute("style") is not null), Is.False);
        var html = await client.GetStringAsync(guide);
        if (DocsCatalog.SvgAssets.Contains(asset))
        {
            Assert.That(html, Does.Contain("class=\"docs-diagram\""));
            Assert.That(html, Does.Contain($"aria-labelledby=\"{svg.Root.Attribute("aria-labelledby")!.Value}\""));
            Assert.That(html, Does.Not.Contain($"src=\"/assets/{asset}\""));
            Assert.That(html, Does.Contain("var(--bg,").And.Contain("var(--ink,").And.Contain("var(--accent,"));
            Assert.That(svg.Descendants().Attributes().Where(attribute => attribute.Name.LocalName is "fill" or "stroke")
                .All(attribute => attribute.Value == "none" || attribute.Value.StartsWith("var(--", StringComparison.Ordinal)), Is.True);
        }
        else Assert.That(html, Does.Contain($"src=\"/assets/{asset}\""));
        Assert.That(html, Does.Contain($"href=\"/assets/{asset}\""));
        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/assets/" + asset));
        Assert.That(head.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty);
        using var missing = await client.GetAsync("/assets/not-a-bundled-file.svg");
        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        await app.StopAsync();
    }

    [Test]
    public void DiagramWorkedExamplesAgreeWithTheStorageImplementation()
    {
        var page = new CurioPage(0, CurioPage.CreatePageMemory(0));
        var encoded = CurioRecordCodec.Encode(new CurioRecord(CurioValue.Null, new CurioValue.Int64(42), new CurioValue.Text("hi")));
        var slot = page.WriteSlot(encoded);
        var storage = DocsCatalog.ReadResource("Assets.storage-flow.svg");
        Assert.That(encoded.Length, Is.EqualTo(22));
        Assert.That(slot.RecordStartOffset, Is.EqualTo(4074));
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(4050));
        Assert.That(storage, Does.Contain($"offset {slot.RecordStartOffset}, length {slot.RecordLength}"));
        Assert.That(storage, Does.Contain($"{page.SlotMeta.FreeSpace} B"));

        var raw = new CurioPage(0, CurioPage.CreatePageMemory(0));
        var hello = raw.WriteSlot("hello"u8.ToArray());
        var cat = raw.WriteSlot("cat"u8.ToArray());
        var anatomy = DocsCatalog.ReadResource("Assets.page-layout.svg");
        Assert.That(anatomy, Does.Contain($"({hello.RecordStartOffset}, {hello.RecordLength})"));
        Assert.That(anatomy, Does.Contain($"({cat.RecordStartOffset}, {cat.RecordLength})"));
        Assert.That(anatomy, Does.Contain($"[{raw.SlotMeta.FreeSpaceStart}, {raw.SlotMeta.FreeSpaceEnd})"));
        Assert.That(anatomy, Does.Contain($"{raw.SlotMeta.FreeSpace} B"));
    }

    [Test]
    public async Task BusyPortIsReportedAsAnOperationError()
    {
        await using var app = DocsServer.Create(0);
        await app.StartAsync();
        var port = new Uri(Address(app.Services)).Port;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApplication.RunAsync(["docs", "--serve", "--port", port.ToString()], output, error);
        Assert.That(code, Is.EqualTo(1));
        Assert.That(output.ToString(), Is.Empty);
        Assert.That(error.ToString(), Does.Contain("unable to serve documentation"));
        await app.StopAsync();
    }

    [TestCase("--serve --port 0")]
    [TestCase("--serve --port 65536")]
    [TestCase("--serve --port -1")]
    [TestCase("--serve --port nope")]
    [TestCase("--serve --port")]
    [TestCase("--serve --host 0.0.0.0")]
    [TestCase("--serve extra")]
    [TestCase("--port 7070 --serve")]
    [TestCase("unknown")]
    public void InvalidDocsOptionsAreUsageErrors(string options)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.That(CliApplication.Run(["docs", .. options.Split(' ')], output, error), Is.EqualTo(2));
        Assert.That(output.ToString(), Is.Empty);
        Assert.That(error.ToString(), Does.Contain("Usage: curio docs"));
    }

    [Test]
    public void DocsHelpDoesNotRequireADatabase()
    {
        foreach (var args in new[] { new[] { "docs" }, new[] { "docs", "--help" } })
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.That(CliApplication.Run(args, output, error), Is.Zero);
            Assert.That(output.ToString(), Does.Contain("docs --serve"));
            Assert.That(error.ToString(), Is.Empty);
        }
    }

    [Test]
    public async Task CancelledServerReturnsCleanlyWithoutAnnouncingAListener()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliApplication.RunAsync(["docs", "--serve"], output, error, new CancellationToken(true));
        Assert.That(code, Is.Zero);
        Assert.That(output.ToString(), Is.Empty);
        Assert.That(error.ToString(), Is.Empty);
    }
}
