namespace Tfx;

/// <summary>Lexical identity of a directory in a WSL distribution.</summary>
public sealed record WslGitPath
{
    private WslGitPath(string distribution, string linuxPath)
    {
        Distribution = distribution;
        LinuxPath = linuxPath;
    }

    public string Distribution { get; }
    public string LinuxPath { get; }
    public string CanonicalPath => @"\\wsl.localhost\" + Distribution +
        (LinuxPath == "/" ? @"\" : LinuxPath.Replace('/', '\\'));

    public static bool IsWslPath(string? path) => path is not null &&
        (path.Equals(@"\\wsl.localhost", StringComparison.OrdinalIgnoreCase) ||
         path.Equals(@"\\wsl$", StringComparison.OrdinalIgnoreCase) ||
         path.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase) ||
         path.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase));

    public static WslGitPath? Parse(string? path)
    {
        if (!IsWslPath(path) || path is null || ArchivePath.Contains(path) || path.Any(char.IsControl))
            return null;

        var parts = path.Split('\\');
        if (parts.Length < 4 || !IsValidDistribution(parts[3]))
            return null;

        var segments = parts.Skip(4).ToArray();
        if (segments.Length > 0 && segments[^1].Length == 0)
            segments = segments[..^1];
        if (segments.Any(part => !IsValidSegment(part)))
            return null;

        return new WslGitPath(parts[3].ToLowerInvariant(), "/" + string.Join('/', segments));
    }

    public static WslGitPath? FromLinuxPath(string distribution, string linuxPath)
    {
        if (!IsValidDistribution(distribution) || !linuxPath.StartsWith('/') || linuxPath.Contains('\\'))
            return null;
        return Parse(@"\\wsl.localhost\" + distribution + linuxPath.Replace('/', '\\'));
    }

    public WslGitPath? Parent => LinuxPath == "/" ? null :
        new WslGitPath(Distribution, LinuxPath[..Math.Max(1, LinuxPath.LastIndexOf('/'))]);

    /// <summary>Returns the descendant's Git-relative path, or null outside this directory.</summary>
    public string? GetRelativePath(WslGitPath path)
    {
        if (!Distribution.Equals(path.Distribution, StringComparison.OrdinalIgnoreCase))
            return null;
        if (LinuxPath == path.LinuxPath)
            return "";
        var prefix = LinuxPath == "/" ? "/" : LinuxPath + "/";
        return path.LinuxPath.StartsWith(prefix, StringComparison.Ordinal) ? path.LinuxPath[prefix.Length..] : null;
    }

    private static bool IsValidDistribution(string value) => IsValidSegment(value) &&
        !value.StartsWith('-') && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static bool IsValidSegment(string value) => value.Length > 0 && value is not ("." or "..") &&
        !value.Contains('/') && !value.Contains('\\') && !value.Any(c => char.IsControl(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
}
