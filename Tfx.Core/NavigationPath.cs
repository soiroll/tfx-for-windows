using System.IO.Compression;

namespace Tfx;

public static class NavigationPath
{
    /// <summary>Validates a directory or an archive folder without constructing listing rows.</summary>
    public static bool Exists(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var exists = ArchivePath.TryParse(path, out var file, out var inner)
            ? ArchiveFolderExists(file, inner, token)
            : Directory.Exists(path);
        token.ThrowIfCancellationRequested();
        return exists;
    }

    private static bool ArchiveFolderExists(string file, string inner, CancellationToken token)
    {
        try
        {
            using var archive = ZipFile.OpenRead(file);
            // Accessing Entries validates the central directory even for a root
            // request. It does not read or decompress the entry contents.
            var entries = archive.Entries;
            if (inner.Length == 0)
            {
                return true;
            }

            // Match the archive browser's directory-prefix rules, including
            // implicit directories and case-insensitive names.
            var prefix = inner.TrimEnd('/') + "/";
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.FullName.Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}
