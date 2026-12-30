using System.Collections;
using System.ComponentModel;
using System.Globalization;

namespace Tfx;

public sealed class FileItemComparer : IComparer, IComparer<FileItem>
{
    // string.Compare(..., CurrentCultureIgnoreCase) resolves the thread's
    // current culture and its CompareInfo on every call. This comparer runs
    // O(n log n) times per header click / sorted reload, so cache the
    // CompareInfo once — same ordering, less per-call overhead.
    private static readonly CompareInfo Culture = CultureInfo.CurrentCulture.CompareInfo;
    private const CompareOptions IgnoreCase = CompareOptions.IgnoreCase;

    private readonly string _path;
    private readonly ListSortDirection _direction;

    public FileItemComparer(string path, ListSortDirection direction)
    {
        _path = path;
        _direction = direction;
    }

    internal bool SortsByPermission => _path is nameof(FileItem.PermissionText) or nameof(FileItem.ModeText);
    internal bool SortsByDimensions => _path == nameof(FileItem.PixelCount);

    public int Compare(object? x, object? y) => Compare(x as FileItem, y as FileItem);

    public int Compare(FileItem? a, FileItem? b)
    {
        if (a is null || b is null)
        {
            return 0;
        }

        if (a.IsParent && !b.IsParent) return -1;
        if (!a.IsParent && b.IsParent) return 1;
        if (a.IsParent && b.IsParent) return 0;

        if (SortsByDimensions)
        {
            var pixels = ImageDimensions.ComparePixelCounts(a.DimensionSortPixelCount, b.DimensionSortPixelCount,
                _direction == ListSortDirection.Descending);
            if (pixels != 0) return pixels;
        }

        if (a.IsDirectory && !b.IsDirectory) return -1;
        if (!a.IsDirectory && b.IsDirectory) return 1;

        var cmp = _path switch
        {
            nameof(FileItem.Modified) => DateTime.Compare(a.Modified, b.Modified),
            nameof(FileItem.Created) => DateTime.Compare(a.Created, b.Created),
            nameof(FileItem.Size) => a.Size.CompareTo(b.Size),
            nameof(FileItem.Kind) => Culture.Compare(a.Kind, b.Kind, IgnoreCase),
            nameof(FileItem.OwnerText) => Culture.Compare(a.OwnerText, b.OwnerText, IgnoreCase),
            nameof(FileItem.PermissionText) => Culture.Compare(a.PermissionText, b.PermissionText, IgnoreCase),
            nameof(FileItem.ModeText) => CompareModes(a.ModeText, b.ModeText),
            _ => Culture.Compare(a.Name, b.Name, IgnoreCase)
        };

        if (cmp == 0 && _path != nameof(FileItem.Name))
        {
            cmp = Culture.Compare(a.Name, b.Name, IgnoreCase);
        }

        return _direction == ListSortDirection.Ascending ? cmp : -cmp;
    }

    private static int CompareModes(string a, string b)
    {
        var aOctal = PosixModeFormatter.TryParseMode(a, out var aMode);
        var bOctal = PosixModeFormatter.TryParseMode(b, out var bMode);
        if (aOctal && bOctal) return aMode.CompareTo(bMode);
        if (aOctal != bOctal) return aOctal ? -1 : 1;
        return Culture.Compare(a, b, IgnoreCase);
    }
}
