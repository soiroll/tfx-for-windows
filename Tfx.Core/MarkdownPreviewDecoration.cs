using System.Net;
using System.Text.RegularExpressions;

namespace Tfx;

/// <summary>
/// Decorates the known HTML emitted by the raw-HTML-disabled Markdown pipeline.
/// It adds only host-defined classes and HTML-escaped code fragments.
/// </summary>
public static class MarkdownPreviewDecoration
{
    private static readonly Regex Callout = new(
        """<blockquote>\s*<p>\[!(?<kind>note|tip|important|warning|caution|info|todo|success|question|failure|danger|bug|example|quote|abstract)\](?<title>[^\r\n<]*)(?<separator>\r?\n|<br\s*/?>\r?\n?|</p>)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex FencedCode = new(
        """<pre><code class="language-(?<language>[a-zA-Z0-9+_-]+)">(?<code>[\s\S]*?)</code></pre>""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static string Decorate(string html, CancellationToken token = default)
    {
        // Fenced code is escaped by Markdig, so a literal "<blockquote>" in a
        // code example does not match. Recognize only the initial paragraph
        // marker of an actual rendered quotation.
        var decorated = Callout.Replace(html, match =>
        {
            token.ThrowIfCancellationRequested();
            var kind = match.Groups["kind"].Value.ToLowerInvariant();
            var title = match.Groups["title"].Value.Trim();
            if (title.Length == 0)
            {
                title = char.ToUpperInvariant(kind[0]) + kind[1..];
            }
            // The optional title is already escaped Markdown output and the
            // pattern excludes HTML tags. The kind is from a fixed whitelist.
            var rest = match.Groups["separator"].Value == "</p>" ? "" : "<p>";
            return $"<blockquote class=\"tfx-callout tfx-callout-{kind}\"><p class=\"tfx-callout-title\">{title}</p>{rest}";
        });

        var remaining = 800_000 - decorated.Length;
        return FencedCode.Replace(decorated, match =>
        {
            token.ThrowIfCancellationRequested();
            if (remaining <= 0) return match.Value;
            var language = match.Groups["language"].Value;
            var highlighted = SourcePreviewHighlighter.Highlight(WebUtility.HtmlDecode(match.Groups["code"].Value), language, token);
            if (highlighted is null || highlighted.Length - match.Groups["code"].Length > remaining)
            {
                return match.Value;
            }
            remaining -= Math.Max(0, highlighted.Length - match.Groups["code"].Length);
            return $"<pre><code class=\"language-{language}\">{highlighted}</code></pre>";
        });
    }

    public static string Css(bool light) => (light ? """
        .tfx-callout { --callout-color:#0969da; }
        .tfx-callout-tip, .tfx-callout-success { --callout-color:#1a7f37; }
        .tfx-callout-important { --callout-color:#8250df; }
        .tfx-callout-warning, .tfx-callout-question { --callout-color:#9a6700; }
        .tfx-callout-caution, .tfx-callout-danger, .tfx-callout-failure, .tfx-callout-bug { --callout-color:#cf222e; }
        """ : """
        .tfx-callout { --callout-color:#4493f8; }
        .tfx-callout-tip, .tfx-callout-success { --callout-color:#3fb950; }
        .tfx-callout-important { --callout-color:#ab7df8; }
        .tfx-callout-warning, .tfx-callout-question { --callout-color:#d29922; }
        .tfx-callout-caution, .tfx-callout-danger, .tfx-callout-failure, .tfx-callout-bug { --callout-color:#f85149; }
        """) + """
        blockquote.tfx-callout { border-left-color:var(--callout-color); color:inherit; }
        .tfx-callout-title { color:var(--callout-color); font-weight:600; }
        """;
}
