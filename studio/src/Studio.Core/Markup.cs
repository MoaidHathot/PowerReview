using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace PowerReviewer.Studio;

public static class Markup
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions()
        .UsePreciseSourceLocation().DisableHtml().Build();
    private static readonly MarkdownPipeline Discussions = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    public static string Render(string source, bool discussion = false)
    {
        if (source.Length > 4_000_000) throw new ArgumentException("Markdown is too large.");
        // Hosted comments frequently mix Markdown and HTML. This intermediate
        // result goes through Studio's restrictive DOMPurify policy before display.
        if (discussion) return Markdown.ToHtml(source, Discussions);
        var document = Markdown.Parse(source, Pipeline);
        foreach (var element in document.Descendants())
        {
            var attrs = element.GetAttributes();
            attrs.Properties?.RemoveAll(pair => pair.Key.StartsWith("data-pr-", StringComparison.OrdinalIgnoreCase));
            attrs.AddProperty("data-pr-start", element.Span.Start.ToString());
            attrs.AddProperty("data-pr-end", (element.Span.End + 1).ToString());
        }
        using var output = new StringWriter();
        var renderer = new Markdig.Renderers.HtmlRenderer(output);
        Pipeline.Setup(renderer);
        renderer.ObjectWriteBefore += (r, obj) =>
        {
            if (obj is LiteralInline && renderer.EnableHtmlForInline)
                renderer.Write($"<span data-pr-start=\"{obj.Span.Start}\" data-pr-end=\"{obj.Span.End + 1}\" data-pr-text=\"1\">");
        };
        renderer.ObjectWriteAfter += (r, obj) =>
        {
            if (obj is LiteralInline && renderer.EnableHtmlForInline) renderer.Write("</span>");
        };
        renderer.Render(document);
        return output.ToString();
    }
}
