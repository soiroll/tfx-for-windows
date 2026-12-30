using System.IO;
using System.Windows.Media.Imaging;

namespace Tfx;

internal sealed record ImageDimensionKey(string Path, long Size, DateTime Modified, DateTime Created, FileAttributes Attributes)
{
    public static ImageDimensionKey FromItem(FileItem item) =>
        new(item.FullPath, item.Size, item.Modified, item.Created, item.FileSystemAttributes);
}

internal static class ImageDimensionReader
{
    private const FileAttributes SkipAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device;

    public static bool IsCandidate(FileItem item) => !item.IsParent && !item.IsDirectory && !item.IsSearchResult
        && (item.FileSystemAttributes & SkipAttributes) == 0
        && !ArchivePath.Contains(item.FullPath) && FsHelpers.IsImage(Path.GetExtension(item.Name).ToLowerInvariant());

    public static ImageDimensions? Read(ImageDimensionKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var info = new FileInfo(key.Path);
            // Skip entries reported as links or offline. Recheck the listing's
            // metadata before opening; this is best effort if another process
            // replaces the file concurrently.
            if ((info.Attributes & SkipAttributes) != 0 || !Matches(info, key)) return null;

            using var stream = File.OpenRead(key.Path);
            token.ThrowIfCancellationRequested();
            // Same dimension source as PreviewLoader, without creating a
            // display bitmap or requesting any pixel buffer from the decoder.
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            token.ThrowIfCancellationRequested();
            info.Refresh();
            return width > 0 && height > 0 && Matches(info, key) ? new ImageDimensions(width, height) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unsupported, corrupt, deleted or unreadable images are ordinary
            // listing entries. A failure here must not interrupt other rows.
            return null;
        }
    }

    private static bool Matches(FileInfo info, ImageDimensionKey key) =>
        info.Length == key.Size && info.LastWriteTime == key.Modified && info.CreationTime == key.Created
        && info.Attributes == key.Attributes;
}
