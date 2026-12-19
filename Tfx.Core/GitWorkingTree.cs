namespace Tfx;

public static class GitWorkingTree
{
    public static string? NormalizeRoot(string path)
    {
        if (WslGitPath.IsWslPath(path))
            return WslGitPath.Parse(path)?.CanonicalPath;

        try
        {
            return Path.IsPathFullyQualified(path)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    public static string? FindRoot(string? path)
    {
        if (string.IsNullOrEmpty(path) || ArchivePath.Contains(path) ||
            (!OperatingSystem.IsWindows() && WslGitPath.IsWslPath(path)) ||
            NormalizeRoot(path) is not { } fullPath)
        {
            return null;
        }

        try
        {
            for (var directory = new DirectoryInfo(fullPath); directory is not null; directory = directory.Parent)
            {
                var metadata = Path.Combine(directory.FullName, ".git");
                if (Directory.Exists(metadata) || File.Exists(metadata))
                {
                    return directory.FullName;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

}
