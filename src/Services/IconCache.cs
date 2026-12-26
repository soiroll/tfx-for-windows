using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Tfx;

internal static class IconCache
{
    private static readonly Dictionary<string, ImageSource?> _extensionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, ImageSource?> _extensionCacheLarge = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _cacheLock = new();
    private static ImageSource? _folderIcon;
    private static ImageSource? _folderIconLarge;
    private static readonly ConcurrentDictionary<string, Lazy<ImageSource?>> _associatedIcons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Lazy<ImageSource?>> _associatedIconsLarge = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<int?> _genericIconIndex = new(() => GetGenericIconIndex(large: false));
    private static readonly Lazy<int?> _genericIconIndexLarge = new(() => GetGenericIconIndex(large: true));

    public static ImageSource? GetFolderIcon()
    {
        lock (_cacheLock)
        {
            return _folderIcon ??= LoadShellIcon("folder", isDirectory: true, large: false);
        }
    }

    public static ImageSource? GetFolderIconLarge()
    {
        lock (_cacheLock)
        {
            return _folderIconLarge ??= LoadShellIcon("folder", isDirectory: true, large: true);
        }
    }

    public static ImageSource? GetFileIcon(string path) => GetFileIconCached(path, _extensionCache, large: false);

    public static ImageSource? GetFileIconLarge(string path) => GetFileIconCached(path, _extensionCacheLarge, large: true);

    public static bool TryGetAssociatedFileIcon(string name, bool large, out ImageSource? icon)
    {
        icon = null;
        var extension = AssociatedFileIconPolicy.GetExtension(name);
        if (extension is null) return true;

        var cache = large ? _associatedIconsLarge : _associatedIcons;
        if (!cache.TryGetValue(extension, out var entry) || !entry.IsValueCreated)
        {
            return false;
        }

        icon = entry.Value;
        return true;
    }

    // Only called on the listing image worker. Cache negative results too.
    public static ImageSource? GetAssociatedFileIcon(string name, bool large)
    {
        var extension = AssociatedFileIconPolicy.GetExtension(name);
        if (extension is null) return null;

        var cache = large ? _associatedIconsLarge : _associatedIcons;
        return cache.GetOrAdd(extension, key => new Lazy<ImageSource?>(
            () => LoadAssociatedFileIcon(key, large))).Value;
    }

    private static ImageSource? GetFileIconCached(string path, Dictionary<string, ImageSource?> cache, bool large)
    {
        var ext = Path.GetExtension(path);
        var key = string.IsNullOrEmpty(ext) ? "__default__" : ext.ToLowerInvariant();

        lock (_cacheLock)
        {
            if (cache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var hint = key == "__default__" ? "file" : "file" + key;
            var icon = LoadShellIcon(hint, isDirectory: false, large: large);
            cache[key] = icon;
            return icon;
        }
    }

    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_LARGEICON = 0x0;
    private const uint SHGFI_SMALLICON = 0x1;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
    private const uint SHGFI_SYSICONINDEX = 0x4000;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint ASSOCF_NOFIXUPS = 0x100;
    private const uint ASSOCF_INIT_IGNOREUNKNOWN = 0x400;
    private const uint ASSOCSTR_PROGID = 20;
    private const int S_FALSE = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint apartment);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryStringW(uint flags, uint str, string association,
        IntPtr extra, IntPtr output, ref uint outputLength);

    private static bool HasFileAssociation(string extension)
    {
        // Query only the length of the registered ProgID. With a null output
        // buffer, S_FALSE reports the required size including the terminator.
        uint length = 0;
        var result = AssocQueryStringW(ASSOCF_INIT_IGNOREUNKNOWN | ASSOCF_NOFIXUPS,
            ASSOCSTR_PROGID, extension, IntPtr.Zero, IntPtr.Zero, ref length);
        return result == S_FALSE && length > 1;
    }

    private static int? GetGenericIconIndex(bool large)
    {
        // Extensionless files can themselves have an association. Use a fresh
        // synthetic extension and confirm it has no ProgID for the baseline.
        var extension = ".tfx-unassociated-" + Guid.NewGuid().ToString("N");
        if (HasFileAssociation(extension))
        {
            return null;
        }

        var info = new SHFILEINFO();
        var flags = SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON);
        var result = SHGetFileInfo("file" + extension, FILE_ATTRIBUTE_NORMAL, ref info,
            (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        return result == IntPtr.Zero ? null : info.iIcon;
    }

    private static ImageSource? LoadAssociatedFileIcon(string extension, bool large)
    {
        var info = new SHFILEINFO();
        var initialized = false;
        try
        {
            // SHGetFileInfo requires COM initialization on the calling thread.
            const uint COINIT_MULTITHREADED = 0;
            if (CoInitializeEx(IntPtr.Zero, COINIT_MULTITHREADED) < 0)
            {
                return null;
            }
            initialized = true;

            if (!HasFileAssociation(extension))
            {
                return null;
            }

            var genericIndex = (large ? _genericIconIndexLarge : _genericIconIndex).Value;
            if (genericIndex is null)
            {
                return null;
            }

            var flags = SHGFI_ICON | SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES
                | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON);
            var result = SHGetFileInfo("file" + extension, FILE_ATTRIBUTE_NORMAL, ref info,
                (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero || info.iIcon == genericIndex)
            {
                return null;
            }

            var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (info.hIcon != IntPtr.Zero)
            {
                DestroyIcon(info.hIcon);
            }
            if (initialized)
            {
                CoUninitialize();
            }
        }
    }

    private static ImageSource? LoadShellIcon(string path, bool isDirectory, bool large)
    {
        var info = new SHFILEINFO();
        var attr = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
        var flags = SHGFI_ICON | SHGFI_USEFILEATTRIBUTES | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON);

        var result = SHGetFileInfo(path, attr, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }
}
