using Markdig.Renderers;
using Markdig.Renderers.Html.Inlines;
using Markdig.Syntax.Inlines;

namespace ACM.Curio.Cli.Documentation;

/// <summary>Inline only trusted bundled diagrams so they inherit the document's theme tokens.</summary>
public sealed class DocsDiagramRenderer : LinkInlineRenderer
{
    protected override void Write(HtmlRenderer renderer, LinkInline link)
    {
        var asset = DocsCatalog.SvgAssets.FirstOrDefault(name => link.Url == "/assets/" + name);
        if (link.IsImage && asset is not null)
        {
            renderer.Write(DocsCatalog.ReadResource("Assets." + asset));
            return;
        }
        base.Write(renderer, link);
    }
}
