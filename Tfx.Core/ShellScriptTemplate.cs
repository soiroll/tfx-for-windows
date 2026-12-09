using System.Text;
using System.Text.RegularExpressions;

namespace Tfx;

public static class ShellScriptTemplate
{
    private static readonly Regex PathToken = new(@"\{(paths|path|cwd|dir|name|stem|ext)\}");
    private static readonly Regex Token = new(@"\{(paths|path|cwd|dir|name|stem|ext|scripts)\}");

    public static bool HasPathTokens(string template) => PathToken.IsMatch(template);

    public static string ExpandWindowsArguments(string template, IReadOnlyDictionary<string, string[]> values, string scriptsDir = "")
    {
        var result = new StringBuilder();
        var position = 0;
        var backslashes = 0;
        var quoted = false;
        foreach (Match match in Token.Matches(template))
        {
            for (var index = position; index < match.Index; index++)
            {
                var character = template[index];
                if (character == '"' && backslashes % 2 == 0) quoted = !quoted;
                backslashes = character == '\\' ? backslashes + 1 : 0;
            }
            var end = match.Index + match.Length;
            var key = match.Groups[1].Value;
            result.Append(template, position, match.Index - position);
            if (key == "scripts")
            {
                result.Append(scriptsDir);
            }
            else if (quoted || (match.Index > 0 && !IsWindowsSeparator(template[match.Index - 1]))
                || (end < template.Length && !IsWindowsSeparator(template[end])))
            {
                throw new ArgumentException("Path tokens must be complete, unquoted command arguments.");
            }
            else result.AppendJoin(' ', values[key].Select(ShellPath.WindowsArgument));
            backslashes = 0;
            position = end;
        }
        return result.Append(template, position, template.Length - position).ToString();
    }

    public static string Expand(string template, IReadOnlyDictionary<string, string[]> values, PathShell shell, string scriptsDir = "")
    {
        if (!HasPathTokens(template)) return template.Replace("{scripts}", scriptsDir, StringComparison.Ordinal);
        if (shell == PathShell.PowerShell && (template.Contains("@'", StringComparison.Ordinal)
            || template.Contains("@\"", StringComparison.Ordinal) || template.Contains("--%", StringComparison.Ordinal))
            || shell == PathShell.Bash && (template.Contains("<<", StringComparison.Ordinal)
                || template.Contains("$(", StringComparison.Ordinal) || template.Contains('`')))
            throw new ArgumentException("Path tokens require ordinary script arguments outside special shell syntax.");

        var result = new StringBuilder();
        var position = 0;
        var quote = '\0';
        foreach (Match match in Token.Matches(template))
        {
            for (var index = position; index < match.Index; index++)
            {
                var character = template[index];
                if (shell == PathShell.PowerShell && quote == '\0' && character == '<'
                    && index + 1 < match.Index && template[index + 1] == '#')
                {
                    var close = template.IndexOf("#>", index + 2, StringComparison.Ordinal);
                    if (close < 0 || close >= match.Index)
                        throw new ArgumentException("Path tokens cannot occur inside comments.");
                    index = close + 1;
                    continue;
                }
                if (quote == '\0' && character == '#' && shell != PathShell.Cmd
                    && (index == 0 || IsBoundary(template[index - 1])))
                {
                    var newline = template.IndexOf('\n', index);
                    if (newline < 0 || newline >= match.Index)
                        throw new ArgumentException("Path tokens cannot occur inside comments.");
                    index = newline;
                    continue;
                }
                if (quote != '\'' && ((shell == PathShell.PowerShell && character == '`')
                    || (shell == PathShell.Bash && character == '\\')
                    || (shell == PathShell.Cmd && quote == '\0' && character == '^')))
                {
                    if (index + 2 == match.Index && IsBoundary(template[index + 1]))
                        throw new ArgumentException("Path tokens cannot follow an escaped shell delimiter.");
                    index++;
                    continue;
                }
                var delimiter = QuoteDelimiter(character, shell);
                if (delimiter == '\0') continue;
                if (delimiter == quote) quote = '\0';
                else if (quote == '\0') quote = delimiter;
            }
            var end = match.Index + match.Length;
            var key = match.Groups[1].Value;
            result.Append(template, position, match.Index - position);
            if (key == "scripts")
            {
                result.Append(scriptsDir);
            }
            else if (quote != '\0'
                || (match.Index > 0 && !IsBoundary(template[match.Index - 1]))
                || (end < template.Length && !IsBoundary(template[end])))
            {
                throw new ArgumentException("Path tokens must be complete, unquoted arguments or expressions.");
            }
            else result.AppendJoin(' ', values[key].Select(value => ShellPath.Literal(value, shell)));
            position = end;
        }
        return result.Append(template, position, template.Length - position).ToString();
    }

    private static bool IsWindowsSeparator(char character) => character is ' ' or '\t';

    private static bool IsBoundary(char character) => char.IsWhiteSpace(character) || "=(),;|&<>".Contains(character);

    private static char QuoteDelimiter(char character, PathShell shell)
    {
        if (character == '"' || shell == PathShell.PowerShell && character is '\u201c' or '\u201d' or '\u201e' or '\u201f') return '"';
        if (shell != PathShell.Cmd && (character == '\'' || shell == PathShell.PowerShell && ShellPath.IsPowerShellSingleQuote(character))) return '\'';
        return '\0';
    }
}
