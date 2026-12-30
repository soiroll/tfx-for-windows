using System.IO;
using Path = System.IO.Path;

namespace Tfx;

internal sealed record DirectoryLoadOptions(
    bool ShowHidden,
    bool LoadSmallIcons,
    bool LoadLargeIcons,
    bool IncludeOwner,
    bool IncludePermission = false,
    bool WindowsAcl = true);

internal static class DirectoryLoader
{
    public static (List<FileItem> Items, int HiddenCount) Load(string path, DirectoryLoadOptions options, CancellationToken cancellationToken)
    {
        using var _ = PerformanceTrace.Begin($"DirectoryLoader.Load({Path.GetFileName(path)})");

        if (ArchivePath.TryParse(path, out var archiveFile, out var innerPath))
        {
            return (ArchiveBrowser.Load(archiveFile, innerPath, options, cancellationToken), 0);
        }

        var items = new List<FileItem>();
        var hiddenCount = 0;

        var parent = Directory.GetParent(path);
        if (parent is not null)
        {
            items.Add(FileItem.Parent(parent.FullName, options.LoadSmallIcons, options.LoadLargeIcons));
        }

        // One FindFirstFile-backed pass that surfaces every entry with its
        // attributes, size and timestamps already populated. Building rows from
        // these infos avoids the per-entry stat calls (hidden check + FileInfo
        // metadata) that dominate load time on large folders and SMB shares.
        var directories = new List<DirectoryInfo>();
        var files = new List<FileInfo>();
        var enumerationOptions = new EnumerationOptions
        {
            // A failed directory enumeration must reach the caller. Treating
            // it as an empty listing would hide the error and remove rows on
            // auto-refresh even though the files may still exist.
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.None,
        };
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", enumerationOptions))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!options.ShowHidden && FsHelpers.IsHidden(entry))
            {
                hiddenCount++;
                continue;
            }

            if (entry is DirectoryInfo directory)
            {
                directories.Add(directory);
            }
            else if (entry is FileInfo file)
            {
                files.Add(file);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        directories.Sort((a, b) => comparer.Compare(a.Name, b.Name));
        files.Sort((a, b) => comparer.Compare(a.Name, b.Name));
        items.EnsureCapacity(items.Count + directories.Count + files.Count);

        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(FileItem.FromDirectory(directory, options.LoadSmallIcons, options.LoadLargeIcons, options.IncludeOwner));
        }

        var fileTypes = new Dictionary<string, (string Kind, string Glyph)>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(FileItem.FromFile(file, options.LoadSmallIcons, options.LoadLargeIcons, options.IncludeOwner, fileTypes));
        }

        if (options.IncludePermission) FilePermissionReader.Populate(items, options.WindowsAcl, cancellationToken);
        return (items, hiddenCount);
    }
}
