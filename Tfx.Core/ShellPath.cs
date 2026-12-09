namespace Tfx;

public enum PathShell { PowerShell, Cmd, Bash }

/// <summary>Formats complete path arguments for the supported interactive shells.</summary>
public static class ShellPath
{
    public static PathShell? ForExecutable(string executable)
    {
        var extension = Path.GetExtension(executable);
        if (extension.Length > 0 && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return null;

        return Path.GetFileNameWithoutExtension(executable).ToLowerInvariant() switch
        {
            "powershell" or "pwsh" => PathShell.PowerShell,
            "cmd" => PathShell.Cmd,
            "bash" or "sh" => PathShell.Bash,
            _ => null
        };
    }

    public static string Literal(string value, PathShell shell)
    {
        if (value.Any(char.IsControl))
            throw new ArgumentException("Paths containing control characters cannot be sent to a shell.");

        return shell switch
        {
            PathShell.PowerShell => PowerShellLiteral(value),
            PathShell.Bash => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'",
            PathShell.Cmd when value.IndexOfAny(['%', '!', '"', '^', '&', '|', '<', '>', '(', ')']) < 0 => "\"" + value + "\"",
            _ => throw new ArgumentException("This path cannot be safely passed to cmd. Use PowerShell or Bash.")
        };
    }

    internal static bool IsPowerShellSingleQuote(char character) =>
        character is '\'' or '\u2018' or '\u2019' or '\u201a' or '\u201b';

    private static string PowerShellLiteral(string value)
    {
        var result = new System.Text.StringBuilder("'");
        foreach (var character in value)
        {
            result.Append(character);
            if (IsPowerShellSingleQuote(character)) result.Append(character);
        }
        return result.Append('\'').ToString();
    }

    // Windows executable argument quoting, including trailing directory separators.
    public static string WindowsArgument(string value)
    {
        if (value.Any(char.IsControl))
            throw new ArgumentException("Paths containing control characters cannot be command arguments.");
        var result = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var character in value)
        {
            if (character == '\\') { slashes++; continue; }
            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character);
            slashes = 0;
        }
        result.Append('\\', slashes * 2);
        return result.Append('"').ToString();
    }
}
