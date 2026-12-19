using System.Text;

namespace Tfx;

/// <summary>The directly launched WSL session eligible for path insertion.</summary>
public sealed record WslPathDrop(string Distribution, string? User, string? WorkingDirectory)
{
    public static WslPathDrop? Parse(string commandLine, string systemWsl)
        => Parse(commandLine, systemWsl, out _);

    public static WslPathDrop? Parse(string commandLine, string systemWsl, out string launchCommandLine)
    {
        launchCommandLine = commandLine;
        var args = SplitArguments(commandLine, out var argumentStart);
        if (args is null || args.Count == 0)
            return null;
        if (!args[0].Equals("wsl.exe", StringComparison.OrdinalIgnoreCase) &&
            !args[0].Equals("wsl", StringComparison.OrdinalIgnoreCase) &&
            !args[0].Equals(systemWsl, StringComparison.OrdinalIgnoreCase))
            return null;

        string? distribution = null, user = null, directory = null;
        for (var i = 1; i < args.Count; i += 2)
        {
            if (i + 1 >= args.Count || args[i + 1].Length == 0 || args[i + 1].StartsWith('-'))
                return null;
            var value = args[i + 1];
            switch (args[i])
            {
                case "-d" or "--distribution" when distribution is null:
                    distribution = value;
                    break;
                case "-u" or "--user" when user is null:
                    user = value;
                    break;
                case "--cd" when directory is null:
                    directory = value;
                    break;
                default:
                    return null;
            }
        }
        if (distribution is null)
            return null;

        // WSL has its own command-line parser. Retain the configured option
        // spelling and quoting, while binding the executable to System32.
        launchCommandLine = ShellPath.WindowsArgument(systemWsl) + " " + commandLine[argumentStart..].TrimStart();
        return new WslPathDrop(distribution, user, directory);
    }

    // A conservative subset of Windows argument syntax. Accept complete quoted
    // or unquoted arguments, including Windows backslash-before-quote rules.
    // Mixed quoting and literal double quotes are not needed by these options.
    private static List<string>? SplitArguments(string line, out int argumentStart)
    {
        argumentStart = 0;
        if (line.Length >= 32767 || line.Any(c => char.IsControl(c) && c != '\t'))
            return null;
        var args = new List<string>();
        for (var i = 0; i < line.Length;)
        {
            if (line[i] is ' ' or '\t') { i++; continue; }
            var quoted = line[i] == '"';
            if (quoted) i++;
            var value = new StringBuilder();
            var closed = !quoted;
            while (i < line.Length)
            {
                var c = line[i++];
                if (!quoted && c is ' ' or '\t') break;
                if (c == '"')
                {
                    if (!quoted) return null;
                    closed = true;
                    break;
                }
                if (c == '\\' && quoted)
                {
                    var count = 1;
                    while (i < line.Length && line[i] == '\\') { count++; i++; }
                    if (i < line.Length && line[i] == '"')
                    {
                        if (count % 2 != 0) return null;
                        value.Append('\\', count / 2);
                        continue;
                    }
                    value.Append('\\', count);
                    continue;
                }
                if (char.IsControl(c)) return null;
                value.Append(c);
            }
            if (!closed || (quoted && i < line.Length && line[i] is not (' ' or '\t')))
                return null;
            args.Add(value.ToString());
            if (args.Count == 1) argumentStart = i;
        }
        return args;
    }

    public IEnumerable<string> SessionArguments()
    {
        yield return "--distribution";
        yield return Distribution;
        if (User is not null)
        {
            yield return "--user";
            yield return User;
        }
    }

    public static bool IsDrivePath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
        path[2] == '\\' && !path.Any(char.IsControl) &&
        path.AsSpan(2).IndexOfAny(":*?<>|\"") < 0;

    public string[] PreparePaths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var path in paths)
        {
            if (IsDrivePath(path))
            {
                result.Add(path);
                continue;
            }

            var parts = path.Split('\\');
            if (parts.Length < 4 || parts[0].Length != 0 || parts[1].Length != 0 ||
                !(parts[2].Equals("wsl.localhost", StringComparison.OrdinalIgnoreCase) ||
                  parts[2].Equals("wsl$", StringComparison.OrdinalIgnoreCase)) ||
                !parts[3].Equals(Distribution, StringComparison.OrdinalIgnoreCase) ||
                path.Any(char.IsControl) ||
                parts.Skip(4).Any(part => part is "." or ".." || part.Contains('/')) ||
                parts.Skip(4).SkipLast(1).Any(string.IsNullOrEmpty))
                throw new ArgumentException("WSL path drops require absolute Windows drive paths or paths in the configured WSL distribution.");

            result.Add("/" + string.Join("/", parts.Skip(4)));
        }
        return result.ToArray();
    }

    public static bool IsSupportedShell(string shell) =>
        shell is "/bin/bash" or "/usr/bin/bash" or "/bin/sh" or "/usr/bin/sh" or "/bin/zsh" or "/usr/bin/zsh";

    // The fixed helper emits one newline-terminated shell name and one path
    // per argument. Reject malformed, extra or partial results as a unit.
    public static string? FormatResult(string output, int pathCount)
    {
        if (pathCount <= 0 || !output.EndsWith('\n'))
            return null;
        var lines = output.Split('\n');
        if (lines.Length != pathCount + 2 || !IsSupportedShell(lines[0]))
            return null;
        var paths = lines.Skip(1).Take(pathCount).ToArray();
        if (paths.Any(p => !p.StartsWith('/') || p.Any(char.IsControl)))
            return null;
        return string.Join(" ", paths.Select(path => ShellPath.Literal(path, PathShell.Bash))) + " ";
    }
}
