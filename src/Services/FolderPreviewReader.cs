using System.IO;
using System.Text;

namespace Tfx;

internal static class FolderPreviewReader
{
    private const int EntryCap = 500;
    private const int EnumerationCap = 5000;

    public static string Read(string path, CancellationToken token)
    {
        // Bound work on very large folders and slow shares, as in the existing
        // quick preview. Display folders and files together in name order.
        var entries = new List<FileSystemInfo>();
        var enumerationCapped = false;
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (entries.Count >= EnumerationCap)
            {
                enumerationCapped = true;
                break;
            }
            entries.Add(entry);
        }

        if (entries.Count == 0)
        {
            return Loc.T("(empty folder)");
        }

        var ordered = entries.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .Take(EntryCap).ToArray();
        var builder = new StringBuilder();
        foreach (var entry in ordered)
        {
            token.ThrowIfCancellationRequested();
            builder.Append(entry.Name);
            if (entry is DirectoryInfo) builder.Append(Path.DirectorySeparatorChar);
            builder.AppendLine();
        }

        if (enumerationCapped || entries.Count > ordered.Length)
        {
            builder.Append(Loc.F("... first {0} entries shown", ordered.Length));
        }
        return builder.ToString().TrimEnd('\r', '\n');
    }
}
