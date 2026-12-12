using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ACM.Curio.Cli.Documentation;

public static class DocsServer
{
    public const int DefaultPort = 7070;

    public static WebApplication Create(int port = DefaultPort)
    {
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(DocsServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });
        builder.Logging.ClearProviders();
        // Explicit IPv4 loopback listener: environment URL settings cannot expose it remotely.
        // Port zero is useful for ephemeral listeners in tests, not exposed by CLI parsing.
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, port);
            server.Limits.MaxRequestBodySize = SqlPlaygroundApi.MaxBodyBytes;
            server.Limits.MaxConcurrentConnections = 32;
        });
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value?.TrimEnd('/');
            var interactive = string.Equals(path, "/sql/playground", StringComparison.OrdinalIgnoreCase);
            var visualizer = string.Equals(path, "/tools/plan-visualizer", StringComparison.OrdinalIgnoreCase);
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'" +
                (interactive ? "; script-src 'self'; connect-src 'self'" : visualizer ? "; script-src 'self'" : "");
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next(context);
        });

        var css = DocsCatalog.ReadResource("styles.css");
        app.MapMethods("/styles.css", ["GET", "HEAD"], () => Results.Text(css, "text/css; charset=utf-8"));
        var script = DocsCatalog.ReadResource("playground.js");
        var examples = DocsCatalog.ReadResource("playground-examples.json");
        app.MapMethods("/assets/sql-playground.js", ["GET", "HEAD"], () => Results.Text(script, "text/javascript; charset=utf-8"));
        app.MapMethods("/assets/sql-examples.json", ["GET", "HEAD"], () => Results.Text(examples, "application/json; charset=utf-8"));
        foreach (var name in new[] { "plan-tree.js", "plan-visualizer.js" })
        {
            var asset = DocsCatalog.ReadResource(name);
            app.MapMethods("/assets/" + name, ["GET", "HEAD"], () => Results.Text(asset, "text/javascript; charset=utf-8"));
        }
        var playground = new SqlPlaygroundApi();
        app.Lifetime.ApplicationStopped.Register(playground.Dispose);
        app.MapPost("/api/sql/parse", (Func<HttpContext, Task<IResult>>)playground.HandleAsync);
        app.MapPost("/api/sql/explain", (Func<HttpContext, Task<IResult>>)playground.HandleExplainAsync);
        app.MapMethods("/assets/sql-demo-schema.json", ["GET", "HEAD"], () => Results.Json(SqlExplainDemo.DescribeSchema()));
        foreach (var asset in DocsCatalog.SvgAssets)
        {
            var svg = DocsCatalog.ReadResource("Assets." + asset);
            app.MapMethods("/assets/" + asset, ["GET", "HEAD"], () => Results.Text(svg, "image/svg+xml; charset=utf-8"));
        }
        foreach (var page in DocsCatalog.Pages)
        {
            var html = DocsCatalog.Render(page);
            app.MapMethods(page.Route, ["GET", "HEAD"], () => Results.Content(html, "text/html; charset=utf-8"));
            app.MapGet("/" + page.Source, () => Results.Redirect(page.Route));
        }
        // No static file middleware or catch-all filesystem handler. Other routes return 404.
        return app;
    }

    public static async Task RunAsync(int port, TextWriter output, CancellationToken cancellationToken = default)
    {
        await using var app = Create(port);
        await app.StartAsync(cancellationToken);
        output.WriteLine($"Curio docs: http://127.0.0.1:{port}/");
        output.WriteLine("Press Ctrl+C to stop. Playground EXPLAIN uses only an isolated demo catalog; user databases are never opened.");
        await app.WaitForShutdownAsync(cancellationToken);
    }
}
