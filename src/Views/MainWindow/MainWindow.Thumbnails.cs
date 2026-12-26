using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    // Dispatcher-owned queue, at most one pending request per realized element.
    private readonly Dictionary<FrameworkElement, (FileItem Item, bool Large)> _listingImages = new();
    private DispatcherTimer? _listingImageTimer;
    private bool _listingImageRunning;
    private bool _listingImagesPaused;
    private bool _listingImagesClosed;

    // FIFO of items currently holding a decoded thumbnail. Caps memory on
    // huge photo folders (96px BGRA ≈ 36 KB each): the oldest thumbnails are
    // dropped and simply reload if the user scrolls back to them.
    private readonly Queue<FileItem> _thumbnailCache = new();
    private const int ThumbnailCacheCap = 512;
    private const int ThumbnailPixelSize = 96;

    /// <summary>
    /// Extensions worth asking the shell for. The request uses ThumbnailOnly,
    /// so anything without a real thumbnail (no provider installed, an Office
    /// file saved without its preview picture) cleanly falls back to the
    /// associated icon or font glyph. The list avoids a pointless COM call per
    /// source-code file in large folders. Video/HEIC/SVG availability depends on the codecs /
    /// shell extensions installed; PDF respects the same safety setting as
    /// the preview pane (PDF shell handlers are third-party code).
    /// </summary>
    private bool CanShowThumbnail(string extension) => extension switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff"
            or ".ico" or ".heic" or ".heif" or ".svg" => true,
        ".mp4" or ".m4v" or ".mkv" or ".mov" or ".avi" or ".wmv" or ".webm"
            or ".flv" or ".mpg" or ".mpeg" or ".3gp" => true,
        ".docx" or ".xlsx" or ".pptx" or ".doc" or ".xls" or ".ppt" => true,
        ".pdf" => _settings.AllowShellPdfThumbnail,
        _ => false,
    };

    private void FileIcon_Loaded(object sender, RoutedEventArgs e) => QueueListingImage(sender, false);
    private void FileIcon_Changed(object sender, DependencyPropertyChangedEventArgs e) => QueueListingImage(sender, false);
    private void IconTile_Loaded(object sender, RoutedEventArgs e) => QueueListingImage(sender, true);
    private void IconTile_Changed(object sender, DependencyPropertyChangedEventArgs e) => QueueListingImage(sender, true);

    private void ListingImage_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            _listingImages.Remove(element);
        }
    }

    private static bool IsCurrentImageRequest(FrameworkElement element, FileItem item) =>
        element.IsLoaded && element.IsVisible && ReferenceEquals(element.DataContext, item);

    private bool NeedsThumbnail(FileItem item) =>
        !item.ThumbnailRequested && !ArchivePath.Contains(item.FullPath)
        && CanShowThumbnail(Path.GetExtension(item.FullPath).ToLowerInvariant());

    private static bool NeedsAssociatedIcon(FileItem item, bool large) =>
        !(large ? item.AssociatedLargeIconRequested : item.AssociatedIconRequested);

    private static void SetAssociatedIcon(FileItem item, bool large, ImageSource? icon)
    {
        if (large)
        {
            item.AssociatedLargeIconRequested = true;
            item.AssociatedLargeIcon = icon;
        }
        else
        {
            item.AssociatedIconRequested = true;
            item.AssociatedIcon = icon;
        }
    }

    private void QueueListingImage(object sender, bool large)
    {
        if (sender is not FrameworkElement element) return;

        _listingImages.Remove(element);
        if (_listingImagesClosed || element.DataContext is not FileItem item
            || !IsCurrentImageRequest(element, item) || item.IsDirectory || item.IsParent)
        {
            return;
        }

        // Both positive and negative cache hits require no background task.
        if (NeedsAssociatedIcon(item, large)
            && IconCache.TryGetAssociatedFileIcon(item.Name, large, out var icon))
        {
            SetAssociatedIcon(item, large, icon);
        }

        if (NeedsAssociatedIcon(item, large) || (large && NeedsThumbnail(item)))
        {
            _listingImages[element] = (item, large);
            ScheduleListingImages();
        }
    }

    private void ScheduleListingImages(bool continuing = false)
    {
        if (_listingImagesClosed || _listingImagesPaused || _listingImageRunning || _listingImages.Count == 0)
        {
            return;
        }

        if (_listingImageTimer is null)
        {
            // Give layout, rendering and input priority over Shell image work.
            _listingImageTimer = new DispatcherTimer(DispatcherPriority.Background);
            _listingImageTimer.Tick += ProcessListingImage;
        }
        if (!_listingImageTimer.IsEnabled)
        {
            // Delay the first request, then drain at background priority.
            _listingImageTimer.Interval = TimeSpan.FromMilliseconds(continuing ? 1 : 50);
            _listingImageTimer.Start();
        }
    }

    private async void ProcessListingImage(object? sender, EventArgs e)
    {
        _listingImageTimer?.Stop();
        if (_listingImagesPaused || _listingImagesClosed || _listingImageRunning) return;

        _listingImageRunning = true;
        try
        {
            // Bound synchronous cache-hit work in one dispatcher turn.
            for (var count = 0; count < 32 && _listingImages.Count > 0; count++)
            {
                // Association icons take priority over thumbnail generation.
                var request = _listingImages.FirstOrDefault(pair =>
                    NeedsAssociatedIcon(pair.Value.Item, pair.Value.Large));
                if (request.Key is null) request = _listingImages.First();

                var element = request.Key;
                var (item, large) = request.Value;
                _listingImages.Remove(element);
                if (!IsCurrentImageRequest(element, item)) continue;

                if (NeedsAssociatedIcon(item, large))
                {
                    if (!IconCache.TryGetAssociatedFileIcon(item.Name, large, out var icon))
                    {
                        icon = await Task.Run(() => IconCache.GetAssociatedFileIcon(item.Name, large));
                        if (!_listingImagesClosed && IsCurrentImageRequest(element, item))
                        {
                            SetAssociatedIcon(item, large, icon);
                            QueueListingImage(element, large);
                        }
                        break;
                    }
                    SetAssociatedIcon(item, large, icon);
                    QueueListingImage(element, large);
                    continue;
                }

                if (large && NeedsThumbnail(item))
                {
                    var thumbnail = await Task.Run(() =>
                        ShellThumbnail.TryGetThumbnail(item.FullPath, ThumbnailPixelSize, cacheOnly: false));
                    if (!_listingImagesClosed && IsCurrentImageRequest(element, item))
                    {
                        item.ThumbnailRequested = true;
                        if (thumbnail is not null)
                        {
                            item.Thumbnail = thumbnail;
                            _thumbnailCache.Enqueue(item);
                            while (_thumbnailCache.Count > ThumbnailCacheCap)
                            {
                                var evicted = _thumbnailCache.Dequeue();
                                evicted.Thumbnail = null;
                                evicted.ThumbnailRequested = false;
                            }
                        }
                    }
                    break;
                }
            }
        }
        finally
        {
            _listingImageRunning = false;
            ScheduleListingImages(continuing: true);
        }
    }

    private void PauseListingImages(bool paused)
    {
        _listingImagesPaused = paused;
        if (paused)
        {
            _listingImageTimer?.Stop();
        }
        else
        {
            ScheduleListingImages();
        }
    }

    private void CloseListingImages()
    {
        _listingImagesClosed = true;
        _listingImageTimer?.Stop();
        _listingImages.Clear();
    }
}
