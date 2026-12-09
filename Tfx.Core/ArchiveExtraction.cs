using System.IO.Compression;

namespace Tfx;

/// <summary>Extracts ZIP entries into a newly created directory using Windows filename rules.</summary>
public static class ArchiveExtraction
{
    public const int TempMaxEntries = 100_000;
    public const long TempMaxBytes = 10L * 1024 * 1024 * 1024;

    public static List<string> ExtractSelectionToNewDirectory(
        ZipArchive archive,
        IEnumerable<string> selectedPaths,
        string destination,
        CancellationToken cancellationToken,
        Action<string>? onFileExtracted = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var selections = new Dictionary<string, string>(StringComparer.Ordinal);
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var selectedPath in selectedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = selectedPath.Replace('\\', '/');
            var relative = ValidateRelativePath(path);
            if (path.EndsWith('/') && !folders.TryAdd(path, path)) continue;
            if (selections.TryAdd(path, Path.GetFileName(relative)) && selections.Count > TempMaxEntries)
            {
                throw new InvalidDataException("ZIP selection exceeds the temporary extraction entry limit.");
            }
        }
        if (selections.Count == 0) return [];

        var plan = new List<(ZipArchiveEntry Entry, string RelativePath)>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        var longestFolder = folders.Count == 0 ? 0 : folders.Keys.Max(path => path.Length);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = entry.FullName.Replace('\\', '/');
            var folder = FindSelectedFolder(path, folders, longestFolder);
            var selection = folder ?? path;
            if (!selections.TryGetValue(selection, out var name)) continue;
            if (plan.Count >= TempMaxEntries)
            {
                throw new InvalidDataException("ZIP selection exceeds the temporary extraction entry limit.");
            }
            var relative = folder is null ? name : name + "/" + path[folder.Length..];
            plan.Add((entry, relative));
            found.Add(selection);
        }

        var result = new List<string>();
        var outputNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (selection, name) in selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!found.Contains(selection)) continue;
            if (!outputNames.Add(name))
            {
                throw new InvalidDataException("ZIP selections have conflicting output paths.");
            }
            result.Add(Path.Combine(destination, name));
        }
        if (result.Count > 0)
        {
            ExtractToNewDirectory(plan, destination, cancellationToken, onFileExtracted, TempMaxEntries, TempMaxBytes);
        }
        return result;
    }

    private static string? FindSelectedFolder(string path, Dictionary<string, string> folders, int longestFolder)
    {
        // The browser groups folders case-insensitively. The first matching
        // prefix also covers any separately selected descendants.
        var length = Math.Min(path.Length, longestFolder);
        for (var start = 0; start < length;)
        {
            var slash = path.IndexOf('/', start, length - start);
            if (slash < 0) break;
            start = slash + 1;
            if (folders.TryGetValue(path[..start], out var selection)) return selection;
        }
        return null;
    }

    public static string ValidateRelativePath(string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        var components = normalized.Split('/');
        foreach (var component in components)
        {
            if (component.Length == 0 || component is "." or ".." ||
                component.EndsWith('.') || component.EndsWith(' ') ||
                component.Any(c => c < 32 || "<>:\"|?*".Contains(c)))
            {
                throw new InvalidDataException("ZIP entry has an unsafe Windows path.");
            }

            var device = component.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) &&
                 "123456789¹²³".Contains(device[3])))
            {
                throw new InvalidDataException("ZIP entry uses a reserved Windows name.");
            }
        }
        return string.Join(Path.DirectorySeparatorChar, components);
    }

    /// <summary>Validates and stages a ZIP before publishing it at a fresh destination.</summary>
    /// <remarks>The file callback receives the staging path before publication.</remarks>
    public static void ExtractToNewDirectory(
        IEnumerable<(ZipArchiveEntry Entry, string RelativePath)> entries,
        string destination,
        CancellationToken cancellationToken,
        Action<string>? onFileExtracted = null,
        int maxEntries = int.MaxValue,
        long maxBytes = long.MaxValue)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new IOException("ZIP output directory already exists.");
        }

        var plan = BuildPlan(entries, root, cancellationToken, maxEntries, maxBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var parentDirectory = Path.GetDirectoryName(root) ?? throw new IOException("ZIP output needs a parent directory.");
        var staging = Path.Combine(parentDirectory, ".tfx-extract-" + Guid.NewGuid().ToString("N"));
        if (Path.Exists(staging)) throw new IOException("ZIP staging path already exists.");
        Directory.CreateDirectory(staging);
        try
        {
            long writtenBytes = 0;
            var buffer = new byte[81920];
            foreach (var (entry, relative, isDirectory) in plan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(staging, relative);
                RejectReparsePoints(target, staging);
                Directory.CreateDirectory(isDirectory ? target : Path.GetDirectoryName(target)!);
                if (isDirectory) continue;
                using (var input = entry.Open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    long entryBytes = 0;
                    int read;
                    while ((read = input.Read(buffer)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (read > maxBytes - writtenBytes || read > entry.Length - entryBytes)
                        {
                            throw new InvalidDataException("ZIP decompressed size exceeds its declared size or extraction limit.");
                        }
                        output.Write(buffer, 0, read);
                        writtenBytes += read;
                        entryBytes += read;
                    }
                    if (entryBytes != entry.Length)
                    {
                        throw new InvalidDataException("ZIP entry length does not match its declared size.");
                    }
                }
                File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
                onFileExtracted?.Invoke(target);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, root);
        }
        catch
        {
            // The destination may have been created by another operation.
            try { Directory.Delete(staging, recursive: true); } catch { }
            throw;
        }
    }

    private static List<(ZipArchiveEntry Entry, string RelativePath, bool IsDirectory)> BuildPlan(
        IEnumerable<(ZipArchiveEntry Entry, string RelativePath)> entries,
        string root, CancellationToken cancellationToken, int maxEntries, long maxBytes)
    {
        // Files, directories, and implicit parents share the same Windows namespace.
        var plan = new List<(ZipArchiveEntry Entry, string RelativePath, bool IsDirectory)>();
        var paths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var rootPrefix = root + Path.DirectorySeparatorChar;
        long declaredBytes = 0;
        foreach (var (entry, relativePath) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (plan.Count >= maxEntries || entry.Length > maxBytes - declaredBytes)
            {
                throw new InvalidDataException("ZIP extraction exceeds the entry or decompressed size limit.");
            }
            declaredBytes += entry.Length;
            var relative = ValidateRelativePath(relativePath);
            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("ZIP entry escapes its output directory.");
            }
            var isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            if (paths.TryGetValue(relative, out var wasDirectory) && (!wasDirectory || !isDirectory))
            {
                throw new InvalidDataException("ZIP entries have conflicting output paths.");
            }
            paths[relative] = isDirectory;
            for (var parent = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                if (paths.TryGetValue(parent, out var parentIsDirectory) && !parentIsDirectory)
                {
                    throw new InvalidDataException("ZIP file conflicts with a directory.");
                }
                paths[parent] = true;
            }
            plan.Add((entry, relative, isDirectory));
        }
        return plan;
    }

    private static void RejectReparsePoints(string path, string root)
    {
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("ZIP output path contains a link or reparse point.");
            }
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
        }
    }
}
