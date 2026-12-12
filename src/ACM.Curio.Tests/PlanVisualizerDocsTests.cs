using ACM.Curio.Cli.Documentation;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace ACM.Curio.Tests;

[TestFixture]
public class PlanVisualizerDocsTests
{
    [TestCase("/storage", "Documentation", false)]
    [TestCase("/sql/playground", "SQL playground", false)]
    [TestCase("/tools/plan-visualizer", "Plan visualizer", true)]
    public async Task ToolNavigationAndVisualizerAreBundledWithScopedSecurity(string route, string selected, bool visualizer)
    {
        await using var app = DocsServer.Create(0);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        using var response = await client.GetAsync(route);
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();
        Assert.That(html, Does.Contain("aria-label=\"Site tools\""));
        Assert.That(html, Does.Contain($"aria-current=\"page\">{selected}</a>"));
        Assert.That(html, Does.Contain("href=\"/tools/plan-visualizer\""));
        if (visualizer)
        {
            Assert.That(html, Does.Contain("id=\"plan-source\"").And.Contain("id=\"visualized-plan\""));
            Assert.That(html, Does.Not.Contain("CURIOPLANVISUALIZER"));
            Assert.That(html, Does.Contain("/assets/plan-tree.js").And.Contain("/assets/plan-visualizer.js"));
            var csp = response.Headers.GetValues("Content-Security-Policy").Single();
            Assert.That(csp, Does.Contain("script-src 'self'").And.Contain("default-src 'none'"));
            Assert.That(csp, Does.Not.Contain("connect-src").And.Not.Contain("unsafe-inline"));
            foreach (var asset in new[] { "plan-tree.js", "plan-visualizer.js" })
            {
                using var script = await client.GetAsync("/assets/" + asset);
                script.EnsureSuccessStatusCode();
                Assert.That(script.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/javascript"));
                Assert.That(await script.Content.ReadAsStringAsync(), Does.Not.Contain("innerHTML").And.Not.Contain("fetch("));
            }
        }
        await app.StopAsync();
    }
}
