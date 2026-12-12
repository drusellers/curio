using System.Net;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace ACM.Curio.Cli.Documentation;

/// <summary>Only embedded documentation is served; URLs never map to filesystem paths.</summary>
public static class DocsCatalog
{
    public sealed record Page(string Route, string Title, string Source);

    public static IReadOnlyList<Page> Pages { get; } = Array.AsReadOnly(new[]
    {
        new Page("/", "Getting started & CLI", "README.md"),
        new Page("/storage", "How data is stored", "STORAGE.md"),
        new Page("/filesystem", "Filesystem layout", "FILESYSTEM.md"),
        new Page("/pages", "Page anatomy", "PAGES.md"),
        new Page("/tables", "Tables & catalog", "TABLES.md"),
        new Page("/audit", "Read-only ownership audit", "AUDIT.md"),
        new Page("/heap-check", "Heap integrity validation", "HEAP-CHECK.md"),
        new Page("/transactions", "Transactions & redo recovery", "TRANSACTIONS.md"),
        new Page("/durability", "Persistence states & barriers", "DURABILITY.md"),
        new Page("/wal", "Page redo & checkpoints", "WAL.md"),
        new Page("/wal/pages", "Page LSN & no-steal contract", "WAL-PAGES.md"),
        new Page("/wal/registry", "File registry & adoption authority", "WAL-REGISTRY.md"),
        new Page("/types", "Supported types", "TYPES.md"),
        new Page("/buffer", "Buffer management", "BUFFER.md"),
        new Page("/indexes", "Persistent indexes", "INDEXES.md"),
        new Page("/queries", "Relational queries", "QUERIES.md"),
        new Page("/parsing", "PEG & packrat parsing", "PARSING.md"),
        new Page("/sql", "SQL reference", "SQL.md"),
        new Page("/sql/playground", "SQL playground", "SQL-PLAYGROUND.md"),
        new Page("/tools/plan-visualizer", "Plan visualizer", "PLAN-VISUALIZER.md"),
        new Page("/sql/select", "SELECT", "SQL-SELECT.md"),
        new Page("/sql/insert", "INSERT", "SQL-INSERT.md"),
        new Page("/sql/update", "UPDATE", "SQL-UPDATE.md"),
        new Page("/sql/delete", "DELETE", "SQL-DELETE.md"),
        new Page("/sql/create-table", "CREATE TABLE", "SQL-CREATE-TABLE.md"),
        new Page("/sql/drop-table", "DROP TABLE", "SQL-DROP-TABLE.md"),
        new Page("/format", "Storage format", "FORMAT.md"),
        new Page("/plan", "Roadmap", "PLAN.md"),
        new Page("/plan/features", "SQL & user-facing features", "FEATURES.md"),
        new Page("/plan/durability", "Paused durability roadmap", "DURABILITY-ROADMAP.md"),
        new Page("/next-step", "Next step", "NEXT_STEP.md"),
        new Page("/history", "Project history", "HISTORY.md"),
    });

    public static IReadOnlyList<string> SvgAssets { get; } = Array.AsReadOnly(new[]
    {
        "storage-flow.svg", "filesystem.svg", "page-layout.svg", "query-flow.svg",
    });

    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseAutoIdentifiers().DisableHtml().Build();

    public static string ReadResource(string name)
    {
        using var stream = typeof(DocsCatalog).Assembly.GetManifestResourceStream("Curio.Docs." + name)
            ?? throw new InvalidOperationException($"Missing embedded documentation: {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Render(Page page)
    {
        var document = Markdown.Parse(ReadResource(page.Source), Pipeline);
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.Url is not { } url || link.IsImage) continue;
            var parts = url.Split('#', 2);
            var destination = Pages.FirstOrDefault(candidate =>
                string.Equals(candidate.Source, parts[0].TrimStart('.', '/'), StringComparison.OrdinalIgnoreCase));
            if (destination is not null)
                link.Url = destination.Route + (parts.Length == 2 ? "#" + parts[1] : "");
        }
        using var writer = new StringWriter();
        var renderer = new Markdig.Renderers.HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.ObjectRenderers.InsertBefore<Markdig.Renderers.Html.Inlines.LinkInlineRenderer>(new DocsDiagramRenderer());
        renderer.Render(document);
        var content = writer.ToString();
        var isPlayground = page.Route == "/sql/playground";
        if (isPlayground) content = content.Replace("<p>CURIOPLAYGROUND</p>", ReadResource("playground.html"), StringComparison.Ordinal);
        var isVisualizer = page.Route == "/tools/plan-visualizer";
        if (isVisualizer) content = content.Replace("<p>CURIOPLANVISUALIZER</p>", ReadResource("plan-visualizer.html"), StringComparison.Ordinal);
        var toolNavigation = string.Join("", new[] { (Route: "/", Label: "Documentation"), (Route: "/sql/playground", Label: "SQL playground"), (Route: "/tools/plan-visualizer", Label: "Plan visualizer") }.Select(tool =>
            $"<a href=\"{tool.Route}\"{((tool.Route == "/" ? !isPlayground && !isVisualizer : page.Route == tool.Route) ? " aria-current=\"page\"" : "")}>{tool.Label}</a>"));
        var statementRoutes = new[] { "/sql/select", "/sql/insert", "/sql/update", "/sql/delete", "/sql/create-table", "/sql/drop-table" };
        var sqlNavigation = page.Route == "/sql" || page.Route.StartsWith("/sql/", StringComparison.Ordinal) ?
            "<nav class=\"statement-nav\" aria-label=\"SQL reference\">" + string.Join("", Pages.Where(item => item.Route == "/sql" || item.Route.StartsWith("/sql/", StringComparison.Ordinal)).Select(item =>
                $"<a href=\"{item.Route}\"{(item.Route == page.Route ? " aria-current=\"page\"" : "")}>{WebUtility.HtmlEncode(item.Title)}</a>")) + "</nav>" : "";
        var navigation = string.Join("\n", Pages.Where(item => !statementRoutes.Contains(item.Route)).Select(item =>
            $"<a href=\"{item.Route}\"{(item.Route == page.Route ? " aria-current=\"page\"" : "")}>{WebUtility.HtmlEncode(item.Title)}</a>"));
        return $$"""
            <!doctype html>
            <html lang="en" data-theme="dtools">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{WebUtility.HtmlEncode(page.Title)}} · Curio docs</title>
              <link rel="stylesheet" href="/styles.css">
              {{(isPlayground || isVisualizer ? "<script src=\"/assets/plan-tree.js\" defer></script>" : "")}}
              {{(isPlayground ? "<script src=\"/assets/sql-playground.js\" defer></script>" : "")}}
              {{(isVisualizer ? "<script src=\"/assets/plan-visualizer.js\" defer></script>" : "")}}
            </head>
            <body{{(isVisualizer ? " class=\"tool-page\"" : "")}}>
              <a class="skip-link" href="#content">Skip to content</a>
              <header class="site-header">
                <a class="site-brand" href="/" aria-label="d / curio home">d / curio</a>
                <nav class="tool-nav" aria-label="Site tools">{{toolNavigation}}</nav>
              </header>
              <aside>
                <nav aria-label="Documentation">{{navigation}}</nav>
                <p class="note">Documentation &amp; SQL tools · no user database opened</p>
              </aside>
              <main id="content" tabindex="-1"><article>{{sqlNavigation}}{{content}}</article></main>
            </body>
            </html>
            """;
    }
}
