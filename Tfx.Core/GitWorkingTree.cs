namespace Tfx;

public static class GitWorkingTree
{
    public static string? NormalizeRoot(string path)
    {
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
        if (string.IsNullOrEmpty(path) || ArchivePath.Contains(path) || NormalizeRoot(path) is not { } fullPath)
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

    public static string? FindTrustedRoot(string? path, IReadOnlySet<string> trustedRoots)
    {
        if (trustedRoots.Count == 0)
        {
            return null;
        }

        var root = FindRoot(path);
        return root is not null && trustedRoots.Contains(root) ? root : null;
    }
}
