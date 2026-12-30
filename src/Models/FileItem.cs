using System.ComponentModel;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Media;

namespace Tfx;

public sealed class FileItem : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    private string _kind = "";
    public required string Kind
    {
        get => _kind;
        set { if (_kind != value) { _kind = value; Raise(nameof(Kind)); } }
    }
    public bool IsDirectory { get; init; }
    public bool IsParent { get; init; }
    /// <summary>
    /// True for rows produced by the subfolder search. Their <see cref="Name"/>
    /// is the path relative to the searched folder, not the bare file name.
    /// </summary>
    public bool IsSearchResult { get; init; }
    private DateTime _created;
    public DateTime Created
    {
        get => _created;
        set
        {
            if (_created == value) return;
            _created = value;
            _createdText = null;
            InvalidateDimensions();
            Raise(nameof(Created));
            Raise(nameof(CreatedText));
        }
    }
    private string? _createdText;
    public string CreatedText => _createdText ??= FormatDate(Created);
    internal FileAttributes FileSystemAttributes { get; private set; }
    public ImageSource? Icon { get; init; }
    public ImageSource? LargeIcon { get; init; }

    private ImageSource? _associatedIcon;
    private ImageSource? _associatedLargeIcon;

    public ImageSource? AssociatedIcon
    {
        get => _associatedIcon;
        internal set
        {
            if (ReferenceEquals(_associatedIcon, value)) return;
            _associatedIcon = value;
            Raise(nameof(AssociatedIcon));
        }
    }

    public ImageSource? AssociatedLargeIcon
    {
        get => _associatedLargeIcon;
        internal set
        {
            if (ReferenceEquals(_associatedLargeIcon, value)) return;
            _associatedLargeIcon = value;
            Raise(nameof(AssociatedLargeIcon));
            Raise(nameof(TileImage));
        }
    }

    // Requested by realized views, independently for each display size.
    internal bool AssociatedIconRequested;
    internal bool AssociatedLargeIconRequested;

    public ImageSource? TileImage => Thumbnail ?? AssociatedLargeIcon;

    /// <summary>
    /// Monochrome, theme-colored glyph (Segoe MDL2 Assets / Segoe Fluent Icons)
    /// shown in the file list and icon view when no associated icon or thumbnail
    /// is displayed. Chosen by file kind so folders / text / code / media share
    /// one outline visual language.
    /// </summary>
    public string IconGlyph { get; init; } = DocumentGlyph;

    // These fields change when a file is modified externally. They use backing
    // fields with INPC so the DataGrid re-renders the row when DiffApply detects
    // a metadata change and calls UpdateMutableFrom.
    private long _size;
    private DateTime _modified;
    private string? _sizeText;
    private string? _modifiedText;
    private ImageDimensions? _dimensions;
    private bool _dimensionsPending;
    internal bool DimensionsLoaded { get; private set; }
    public long? PixelCount => _dimensions?.PixelCount;
    internal long? DimensionSortPixelCount { get; private set; }
    internal void CaptureDimensionSortValue() => DimensionSortPixelCount = PixelCount;
    public string DimensionsText => _dimensionsPending ? "…" : _dimensions?.ToString() ?? "—";

    internal void SetDimensionsPending(bool pending)
    {
        if (_dimensionsPending == pending) return;
        _dimensionsPending = pending;
        Raise(nameof(DimensionsText));
    }

    internal void SetDimensions(ImageDimensions? dimensions)
    {
        _dimensions = dimensions;
        DimensionsLoaded = true;
        _dimensionsPending = false;
        Raise(nameof(DimensionsText));
        Raise(nameof(PixelCount));
    }

    private void InvalidateDimensions()
    {
        if (!DimensionsLoaded && !_dimensionsPending) return;
        _dimensions = null;
        DimensionsLoaded = false;
        _dimensionsPending = false;
        Raise(nameof(DimensionsText));
        Raise(nameof(PixelCount));
    }
    private string _ownerText = "";
    private FilePermissionInfo _permission = FilePermissionInfo.Unavailable;
    public string PermissionText => IsParent ? "" : _permission.PermissionText;
    public string ModeText => IsParent ? "" : _permission.ModeText;
    internal FilePermissionInfo Permission => _permission;

    internal void SetPermission(FilePermissionInfo permission)
    {
        if (_permission == permission) return;
        _permission = permission;
        Raise(nameof(PermissionText));
        Raise(nameof(ModeText));
    }

    internal void CopyPermissionFrom(FileItem source) => SetPermission(source._permission);

    public long Size
    {
        get => _size;
        set
        {
            if (_size == value) return;
            _size = value;
            _sizeText = null;
            InvalidateDimensions();
            Raise(nameof(Size));
            Raise(nameof(SizeText));
        }
    }
    public DateTime Modified
    {
        get => _modified;
        set
        {
            if (_modified == value) return;
            _modified = value;
            _modifiedText = null;
            InvalidateDimensions();
            Raise(nameof(Modified));
            Raise(nameof(ModifiedText));
        }
    }
    // WPF realizes only visible rows. Keep refresh comparisons on raw values.
    public string SizeText => _sizeText ??= IsDirectory ? "" : FormatSize(Size);
    public string ModifiedText => _modifiedText ??= FormatDate(Modified);
    public string OwnerText
    {
        get => _ownerText;
        set { if (_ownerText != value) { _ownerText = value; Raise(nameof(OwnerText)); } }
    }
    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>
    /// Copies metadata that can change externally (size, modified time,
    /// kind, owner, permissions) from <paramref name="source"/> into this instance,
    /// raising <see cref="PropertyChanged"/> for any field that actually
    /// differs. Called by <c>DiffApply</c> when a same-named row is seen with
    /// new file-system metadata, so the DataGrid re-renders that single row
    /// without losing selection / focus.
    /// </summary>
    public void UpdateMutableFrom(FileItem source)
    {
        Kind = source.Kind;
        Created = source.Created;
        Size = source.Size;
        Modified = source.Modified;
        if (FileSystemAttributes != source.FileSystemAttributes)
        {
            FileSystemAttributes = source.FileSystemAttributes;
            InvalidateDimensions();
        }
        OwnerText = source.OwnerText;
        SetPermission(source._permission);
    }

    /// <summary>
    /// True when this row's externally-mutable metadata differs from
    /// <paramref name="other"/>'s. Drives the decision in
    /// <c>DiffApply</c> to call <see cref="UpdateMutableFrom"/>.
    /// </summary>
    public bool HasMutableDifferenceFrom(FileItem other) =>
        Kind != other.Kind
        || Created != other.Created
        || FileSystemAttributes != other.FileSystemAttributes
        || Size != other.Size
        || Modified != other.Modified
        || !string.Equals(OwnerText, other.OwnerText, StringComparison.Ordinal)
        || _permission != other._permission;

    private ImageSource? _thumbnail;

    /// <summary>
    /// Shell thumbnail shown by the icon view for image files. Loaded lazily
    /// (and evicted under memory pressure) by the thumbnail loader when the
    /// tile is realized; null falls back to the associated icon or font glyph.
    /// </summary>
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (!ReferenceEquals(_thumbnail, value))
            {
                _thumbnail = value;
                Raise(nameof(Thumbnail));
                Raise(nameof(TileImage));
            }
        }
    }

    /// <summary>Set once a thumbnail load has been queued, so re-realizing the
    /// tile (scrolling back and forth) doesn't queue duplicates.</summary>
    internal bool ThumbnailRequested;

    private bool _isDropTarget;

    /// <summary>
    /// True while a drag is hovering this folder's name and a drop would move/copy
    /// into it. Bound by the Name column to highlight the folder. Transient UI
    /// state — not persisted.
    /// </summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set { if (_isDropTarget != value) { _isDropTarget = value; Raise(nameof(IsDropTarget)); } }
    }

    private string _gitStatusText = "";

    /// <summary>
    /// One-character Git status badge (e.g. "M", "?", "A") — set externally
    /// after a `git status` run; bound by the Git column in the file list.
    /// </summary>
    public string GitStatusText
    {
        get => _gitStatusText;
        set
        {
            if (_gitStatusText == value)
            {
                return;
            }
            _gitStatusText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GitStatusText)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Segoe MDL2 Assets / Segoe Fluent Icons glyphs for the monochrome file-list
    // icons. Code points exist in both fonts so they render on Windows 10 and 11.
    private const string FolderGlyph = "";    // Folder
    private const string DocumentGlyph = "";  // Document (default file / text)

    /// <summary>Picks a glyph for a file name by extension category.</summary>
    internal static string GlyphForName(string name, bool isDirectory)
    {
        if (isDirectory)
        {
            return FolderGlyph;
        }

        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "txt" or "md" or "markdown" or "log" or "rtf" or "csv" or "tsv"
                or "ini" or "cfg" or "conf" or "toml" or "yaml" or "yml"
                or "xml" or "doc" or "docx" or "odt" or "pdf" => DocumentGlyph,
            "json" or "cs" or "js" or "mjs" or "ts" or "jsx" or "tsx" or "py" or "java"
                or "c" or "cc" or "cpp" or "h" or "hpp" or "go" or "rs" or "rb"
                or "php" or "lua" or "sh" or "ps1" or "psm1" or "bat" or "cmd"
                or "html" or "htm" or "css" or "scss" or "sql" or "vb" => "",   // Code
            "png" or "jpg" or "jpeg" or "gif" or "bmp" or "webp" or "svg"
                or "ico" or "tif" or "tiff" or "heic" or "heif" => "",          // Photo2
            "mp3" or "wav" or "flac" or "aac" or "ogg" or "oga" or "m4a"
                or "wma" or "mid" or "midi" => "",                              // MusicNote
            "mp4" or "mkv" or "mov" or "avi" or "wmv" or "webm" or "flv"
                or "m4v" or "mpg" or "mpeg" => "",                              // Video
            "zip" or "7z" or "rar" or "gz" or "tar" or "tgz" or "bz2" or "xz" => "",  // ZipFolder
            _ => DocumentGlyph,
        };
    }

    public static FileItem Parent(string path, bool loadSmallIcon, bool loadLargeIcon) => new()
    {
        Name = "..",
        FullPath = path,
        Kind = Loc.T("Parent folder"),
        IsDirectory = true,
        IsParent = true,
        IconGlyph = FolderGlyph,
        Icon = loadSmallIcon ? IconCache.GetFolderIcon() : null,
        LargeIcon = loadLargeIcon ? IconCache.GetFolderIconLarge() : null
    };

    public static FileItem FromDirectory(string path, bool loadSmallIcon, bool loadLargeIcon, bool includeOwner) =>
        FromDirectory(new DirectoryInfo(path), loadSmallIcon, loadLargeIcon, includeOwner);

    /// <summary>
    /// Builds a row from a <see cref="DirectoryInfo"/> that already carries its
    /// metadata (attributes, timestamps) — e.g. one produced by directory
    /// enumeration — so no extra file-system round trip happens per entry.
    /// </summary>
    public static FileItem FromDirectory(DirectoryInfo info, bool loadSmallIcon, bool loadLargeIcon, bool includeOwner) =>
        FromDirectory(info, loadSmallIcon, loadLargeIcon, includeOwner, null);

    internal static FileItem FromDirectory(DirectoryInfo info, bool loadSmallIcon, bool loadLargeIcon, bool includeOwner,
        string? searchName)
    {
        var modified = SafeWriteTime(info);
        var created = SafeCreationTime(info);
        return new FileItem
        {
            Name = searchName ?? info.Name,
            FullPath = info.FullName,
            Kind = FileKindReader.Describe(info, Loc.T("Folder")),
            FileSystemAttributes = info.Attributes,
            IsDirectory = true,
            IsSearchResult = searchName is not null,
            Modified = modified,
            Created = created,
            OwnerText = includeOwner ? SafeOwner(info) : "",
            // Search rows historically use the default document glyph.
            IconGlyph = searchName is null ? FolderGlyph : DocumentGlyph,
            Icon = loadSmallIcon ? IconCache.GetFolderIcon() : null,
            LargeIcon = loadLargeIcon ? IconCache.GetFolderIconLarge() : null
        };
    }

    public static FileItem FromArchiveEntry(
        string archiveFile,
        string entryPath,
        string name,
        bool isDirectory,
        long size,
        DateTime modified,
        bool loadSmallIcon,
        bool loadLargeIcon)
    {
        var fullPath = ArchivePath.Combine(archiveFile, entryPath);
        var ext = isDirectory ? "" : Path.GetExtension(name);
        var kind = isDirectory
            ? Loc.T("Folder")
            : string.IsNullOrWhiteSpace(ext)
                ? Loc.T("File")
                : Loc.F("{0} File", ext.TrimStart('.').ToUpperInvariant());
        return new FileItem
        {
            Name = name,
            FullPath = fullPath,
            Kind = kind,
            IsDirectory = isDirectory,
            Size = size,
            Modified = modified,
            Created = DateTime.MinValue,
            OwnerText = "",
            IconGlyph = GlyphForName(name, isDirectory),
            Icon = isDirectory
                ? (loadSmallIcon ? IconCache.GetFolderIcon() : null)
                : (loadSmallIcon ? IconCache.GetFileIcon(name) : null),
            LargeIcon = isDirectory
                ? (loadLargeIcon ? IconCache.GetFolderIconLarge() : null)
                : (loadLargeIcon ? IconCache.GetFileIconLarge(name) : null)
        };
    }

    public static FileItem FromFile(string path, bool loadSmallIcon, bool loadLargeIcon, bool includeOwner) =>
        FromFile(new FileInfo(path), loadSmallIcon, loadLargeIcon, includeOwner);

    /// <summary>
    /// Builds a row from a <see cref="FileInfo"/> that already carries its
    /// metadata (size, attributes, timestamps) — e.g. one produced by directory
    /// enumeration — so no extra file-system round trip happens per entry.
    /// </summary>
    public static FileItem FromFile(FileInfo info, bool loadSmallIcon, bool loadLargeIcon, bool includeOwner) =>
        FromFile(info, loadSmallIcon, loadLargeIcon, includeOwner, null);

    internal static FileItem FromFile(FileInfo info, bool loadSmallIcon, bool loadLargeIcon, bool includeOwner,
        Dictionary<string, (string Kind, string Glyph)>? fileTypes, string? searchName = null)
    {
        // Scope the cache to one listing or search so unusual extensions aren't retained.
        var extension = Path.GetExtension(info.Name.AsSpan());
        (string Kind, string Glyph) type;
        if (fileTypes is null || !fileTypes.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(extension, out type))
        {
            var key = extension.ToString();
            type = (key.Length == 0 ? Loc.T("File") : Loc.F("{0} File", key[1..].ToUpperInvariant()),
                GlyphForName(info.Name, false));
            if (fileTypes is not null) fileTypes[key] = type;
        }
        var modified = SafeWriteTime(info);
        var created = SafeCreationTime(info);
        return new FileItem
        {
            Name = searchName ?? info.Name,
            FullPath = info.FullName,
            Kind = FileKindReader.Describe(info, type.Kind),
            FileSystemAttributes = info.Attributes,
            IsSearchResult = searchName is not null,
            Size = info.Length,
            Modified = modified,
            Created = created,
            OwnerText = includeOwner ? SafeOwner(info) : "",
            IconGlyph = searchName is null || extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? type.Glyph : DocumentGlyph,
            Icon = loadSmallIcon ? IconCache.GetFileIcon(info.FullName) : null,
            LargeIcon = loadLargeIcon ? IconCache.GetFileIconLarge(info.FullName) : null
        };
    }

    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    public static string FormatSize(long bytes)
    {
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1000 && unit < SizeUnits.Length - 1)
        {
            size /= 1000;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{size:0.##} {SizeUnits[unit]}";
    }

    private static string FormatDate(DateTime value) =>
        value == DateTime.MinValue ? "" : value.ToString("yyyy-MM-dd HH:mm");

    private static DateTime SafeWriteTime(FileSystemInfo info)
    {
        try { return info.LastWriteTime; } catch { return DateTime.MinValue; }
    }

    private static DateTime SafeCreationTime(FileSystemInfo info)
    {
        try { return info.CreationTime; } catch { return DateTime.MinValue; }
    }

    internal static string SafeOwner(FileSystemInfo info)
    {
        try
        {
            FileSystemSecurity security = info is DirectoryInfo directory
                ? directory.GetAccessControl(AccessControlSections.Owner)
                : ((FileInfo)info).GetAccessControl(AccessControlSections.Owner);
            return security.GetOwner(typeof(NTAccount))?.Value ?? "";
        }
        catch
        {
            return "";
        }
    }
}
