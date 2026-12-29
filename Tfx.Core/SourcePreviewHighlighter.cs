using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Tfx;

/// <summary>
/// A bounded lexical highlighter for previewing source files without executing
/// scripts, downloading grammars, or treating source text as HTML.
/// </summary>
public static class SourcePreviewHighlighter
{
    private const int MaxHtmlLength = 800_000;
    private const string QuotedStrings = """
        "(?:\\[^\r\n]|[^"\\\r\n])*(?:"|$)|'(?:\\[^\r\n]|[^'\\\r\n])*(?:'|$)
        """;
    private const string Numbers = @"\b(?:0[xX][0-9a-fA-F_]+|0[bB][01_]+|[0-9][0-9_]*(?:\.[0-9_]+)?(?:[eE][+-]?[0-9_]+)?)\b";
    private const string Words = @"[\p{L}_$][\p{L}\p{M}\p{Nd}_$]*";
    private const string SlashComments = @"//[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)";
    private const string HashComments = @"\#[^\r\n]*";

    private static readonly HashSet<string> Keywords = new((
        "abstract alias and as assert async await base begin bool boolean break byte case catch char class " +
        "const continue decimal def default defer del do double elif else elseif end enum except export extends " +
        "false final finally float for foreach from func function global go goto if implements import in " +
        "instanceof int interface internal is lambda let long match mod module namespace new nil none not null " +
        "object of or out override package pass private protected public raise readonly record ref return " +
        "sealed self short static string struct super switch this throw throws trait true try type typeof uint " +
        "ulong union unsafe use using val var virtual void volatile when where while with yield " +
        "select insert update delete create drop alter table into values set join left right outer inner on " +
        "group order by having distinct limit offset asc desc union all then exists between like is null"
        ).Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    private static readonly Regex SlashLanguage = CreateLexer(SlashComments, QuotedStrings + "|`(?:\\\\[\\s\\S]|[^`\\\\])*`", Numbers);
    private static readonly Regex HashLanguage = CreateLexer(HashComments, QuotedStrings, Numbers);
    private static readonly Regex ConfigLanguage = CreateLexer(HashComments + @"|^[ \t]*;[^\r\n]*", QuotedStrings, Numbers);
    private static readonly Regex PythonLanguage = CreateLexer(HashComments, "\"\"\"[\\s\\S]*?(?:\"\"\"|\\z)|'''[\\s\\S]*?(?:'''|\\z)|" + QuotedStrings, Numbers);
    private static readonly Regex PowerShellLanguage = CreateLexer(@"<\#[\s\S]*?(?:\#>|\z)|" + HashComments, QuotedStrings, Numbers);
    private static readonly Regex SqlLanguage = CreateLexer(@"--[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)", QuotedStrings, Numbers);
    private static readonly Regex BatchLanguage = CreateLexer(@"^[ \t]*(?:(?i:rem)(?:[ \t]|$)|::)[^\r\n]*", QuotedStrings, Numbers);
    private static readonly Regex JsonLanguage = CreateLexer(null, QuotedStrings, Numbers);
    private static readonly Regex MarkupLanguage = CreateLexer(@"<!--[\s\S]*?(?:-->|\z)", null, null, @"</?[A-Za-z][^<>\r\n]*>|<![A-Za-z][^<>\r\n]*>|<\?[^<>\r\n]*\?>", includeWords: false);
    private static readonly Regex MarkdownLanguage = CreateLexer(null, @"`[^`\r\n]+`", null, @"^[ \t]{0,3}#{1,6}[ \t]+[^\r\n]*|\*\*[^*\r\n]+\*\*", includeWords: false);

    public static bool Supports(string language) => LexerFor(language) is not null;

    /// <summary>
    /// Returns encoded, styled HTML fragments for known languages. Null means
    /// the caller should show the original text in the plain source viewer.
    /// </summary>
    public static string? Highlight(string source, string language, CancellationToken token = default)
    {
        var lexer = LexerFor(language);
        if (lexer is null || source.Length > MaxHtmlLength)
        {
            return null;
        }

        var builder = new StringBuilder(source.Length);
        var previous = 0;
        foreach (Match match in lexer.Matches(source))
        {
            token.ThrowIfCancellationRequested();
            builder.Append(WebUtility.HtmlEncode(source[previous..match.Index]));

            var end = match.Index + match.Length;
            var cssClass = Classify(match, source, end, lexer);
            if (cssClass is not null)
            {
                builder.Append("<span class=\"").Append(cssClass).Append("\">");
            }
            builder.Append(WebUtility.HtmlEncode(match.Value));
            if (cssClass is not null)
            {
                builder.Append("</span>");
            }
            if (builder.Length > MaxHtmlLength)
            {
                return null;
            }
            previous = end;
        }

        token.ThrowIfCancellationRequested();
        builder.Append(WebUtility.HtmlEncode(source[previous..]));
        return builder.Length <= MaxHtmlLength ? builder.ToString() : null;
    }

    private static string? Classify(Match match, string source, int end, Regex lexer)
    {
        if (match.Groups["comment"].Success) return "syntax-comment";
        if (match.Groups["tag"].Success) return "syntax-tag";
        if (match.Groups["number"].Success) return "syntax-number";

        var next = end;
        while (next < source.Length && source[next] is ' ' or '\t') next++;
        var nextChar = next < source.Length ? source[next] : '\0';
        var property = (lexer == JsonLanguage || lexer == ConfigLanguage) && nextChar is ':' or '=';
        if (match.Groups["string"].Success) return property ? "syntax-property" : "syntax-string";
        if (property) return "syntax-property";
        if (Keywords.Contains(match.Value)) return "syntax-keyword";
        if (nextChar == '(') return "syntax-function";
        return null;
    }

    private static Regex CreateLexer(string? comments, string? strings, string? numbers,
        string? tags = null, bool includeWords = true)
    {
        var patterns = new List<string>();
        if (comments is not null) patterns.Add($"(?<comment>{comments})");
        if (strings is not null) patterns.Add($"(?<string>{strings})");
        if (numbers is not null) patterns.Add($"(?<number>{numbers})");
        if (tags is not null) patterns.Add($"(?<tag>{tags})");
        if (includeWords) patterns.Add($"(?<word>{Words})");
        return new Regex(string.Join("|", patterns), RegexOptions.NonBacktracking | RegexOptions.Multiline | RegexOptions.CultureInvariant);
    }

    private static Regex? LexerFor(string language) => language.TrimStart('.').ToLowerInvariant() switch
    {
        "cs" or "csharp" or "c" or "h" or "cpp" or "c++" or "hpp" or "java" or "kt" or "kotlin" or
        "js" or "javascript" or "jsx" or "ts" or "typescript" or "tsx" or "go" or "rs" or "rust" or
        "swift" or "css" or "scss" or "dart" or "php" => SlashLanguage,
        "py" or "python" => PythonLanguage,
        "rb" or "ruby" or "sh" or "bash" or "zsh" or "shell" or "fish" => HashLanguage,
        "ps1" or "psm1" or "powershell" => PowerShellLanguage,
        "bat" or "cmd" or "batch" => BatchLanguage,
        "sql" => SqlLanguage,
        "json" or "jsonc" => JsonLanguage,
        "yaml" or "yml" or "toml" or "ini" or "cfg" or "conf" or "env" or "dockerfile" or "gitignore" => ConfigLanguage,
        "html" or "htm" or "xml" or "xaml" or "svg" => MarkupLanguage,
        "md" or "markdown" => MarkdownLanguage,
        _ => null,
    };

    public static string Css(bool light) => light
        ? """
            .syntax-comment { color:#6e7781; } .syntax-keyword { color:#cf222e; }
            .syntax-string { color:#0a3069; } .syntax-number { color:#0550ae; }
            .syntax-function { color:#8250df; } .syntax-property { color:#0550ae; }
            .syntax-tag { color:#116329; }
            """
        : """
            .syntax-comment { color:#8b949e; } .syntax-keyword { color:#ff7b72; }
            .syntax-string { color:#a5d6ff; } .syntax-number { color:#79c0ff; }
            .syntax-function { color:#d2a8ff; } .syntax-property { color:#79c0ff; }
            .syntax-tag { color:#7ee787; }
            """;
}
