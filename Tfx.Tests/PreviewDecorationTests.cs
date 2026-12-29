using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Tfx.Tests;

public class PreviewDecorationTests
{
    [Fact]
    public void SourceHighlightingKeepsEveryCharacterAndEscapesHtml()
    {
        const string source = "public string Get() => \"<img src=x onerror=alert(1)>\"; // <script>\r\nvar number = 42;";
        var html = Assert.IsType<string>(SourcePreviewHighlighter.Highlight(source, ".cs"));
        Assert.Contains("<span class=\"syntax-keyword\">public</span>", html);
        Assert.Contains("<span class=\"syntax-function\">Get</span>", html);
        Assert.Contains("<span class=\"syntax-string\">", html);
        Assert.Contains("<span class=\"syntax-comment\">", html);
        Assert.Contains("<span class=\"syntax-number\">42</span>", html);
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Equal(source, WebUtility.HtmlDecode(Regex.Replace(html, "<span class=\"syntax-[a-z]+\">|</span>", "")));
    }

    [Theory]
    [InlineData("python", "if True: # comment", "syntax-comment")]
    [InlineData("typescript", "let x = `template`;", "syntax-string")]
    [InlineData("json", "{\"name\": \"value\"}", "syntax-property")]
    [InlineData("yaml", "key: value", "syntax-property")]
    [InlineData("sql", "select * from t -- comment", "syntax-comment")]
    [InlineData("html", "<img src=x>", "syntax-tag")]
    public void HighlightsCommonSourceFormats(string language, string source, string cssClass)
    {
        var html = Assert.IsType<string>(SourcePreviewHighlighter.Highlight(source, language));
        Assert.Contains($"class=\"{cssClass}\"", html);
    }

    [Fact]
    public void UnsupportedAndOversizedHighlightingFallBack()
    {
        Assert.Null(SourcePreviewHighlighter.Highlight("ordinary text", "txt"));
        Assert.Null(SourcePreviewHighlighter.Highlight(new string('x', 800_001), "cs"));
    }

    [Theory]
    [InlineData("NOTE", "Note")]
    [InlineData("TIP", "Tip")]
    [InlineData("IMPORTANT", "Important")]
    [InlineData("WARNING", "Warning")]
    [InlineData("CAUTION", "Caution")]
    public void DecoratesInitialMarkdownCalloutMarker(string kind, string title)
    {
        var original = $"<blockquote>\n<p>[!{kind}]\nA <strong>message</strong>.</p>\n</blockquote>";
        var html = MarkdownPreviewDecoration.Decorate(original);
        Assert.Equal($"<blockquote class=\"tfx-callout tfx-callout-{kind.ToLowerInvariant()}\"><p class=\"tfx-callout-title\">{title}</p><p>A <strong>message</strong>.</p>\n</blockquote>", html);
    }

    [Fact]
    public void KeepsCustomCalloutTitleAndSubsequentParagraphs()
    {
        const string original = "<blockquote>\n<p>[!WARNING] Watch &lt;input&gt;</p>\n<p>Message</p>\n</blockquote>";
        var html = MarkdownPreviewDecoration.Decorate(original);
        Assert.Contains("<p class=\"tfx-callout-title\">Watch &lt;input&gt;</p>\n<p>Message</p>", html);
        Assert.DoesNotContain("<input>", html);
    }

    [Fact]
    public void DoesNotChangeOrdinaryQuotesOrTreatFencedCodeAsMarkup()
    {
        const string ordinary = "<blockquote><p>Quoted [!NOTE] text</p></blockquote>";
        Assert.Equal(ordinary, MarkdownPreviewDecoration.Decorate(ordinary));

        const string code = "<pre><code class=\"language-html\">&lt;script&gt;alert(1)&lt;/script&gt;\n</code></pre>";
        var html = MarkdownPreviewDecoration.Decorate(code);
        Assert.Contains("syntax-tag", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }
}
