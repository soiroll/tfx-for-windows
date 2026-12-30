using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Markdig;
using Microsoft.Web.WebView2.Core;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    private static bool IsPreviewBoundaryKey(KeyEventArgs e) =>
        Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Home or Key.End;

    private bool IsFocusInNativePreview() =>
        (HtmlPreview.IsVisible && (((IKeyboardInputSink)HtmlPreview).HasFocusWithin() || HtmlPreview.IsKeyboardFocusWithin))
        || (CsvPreview.IsVisible && CsvPreview.IsKeyboardFocusWithin)
        || (PreviewScroll.IsVisible && PreviewScroll.IsKeyboardFocusWithin)
        || (PreviewInfoScroll.IsVisible && PreviewInfoScroll.IsKeyboardFocusWithin);

    private bool HandlePreviewBoundaryKey(KeyEventArgs e)
    {
        if (!IsPreviewBoundaryKey(e))
            return false;

        var toEnd = e.Key == Key.End;
        if (PreviewInfoScroll.IsVisible && PreviewInfoScroll.IsKeyboardFocusWithin)
        {
            if (toEnd) PreviewInfoScroll.ScrollToBottom();
            else PreviewInfoScroll.ScrollToTop();
            return true;
        }
        if (PreviewScroll.IsVisible && PreviewScroll.IsKeyboardFocusWithin)
        {
            ScrollPreviewBoundary(PreviewScroll, TextPreview, toEnd);
            return true;
        }

        // Space preview initially leaves keyboard focus on the listing.
        if (IsQuickPreviewOpen && QuickPreviewScroll.IsVisible
            && (IsFocusInActiveListing() || QuickPreviewOverlay.IsKeyboardFocusWithin))
        {
            ScrollPreviewBoundary(QuickPreviewScroll, QuickPreviewText, toEnd);
            return true;
        }

        return false;
    }

    private static void ScrollPreviewBoundary(ScrollViewer scroll, TextBox text, bool toEnd)
    {
        // Move the caret as usual when selecting preview text, then scroll the
        // outer viewer which owns the actual document's vertical offset.
        if (text.IsKeyboardFocusWithin)
            text.Select(toEnd ? text.Text.Length : 0, 0);

        if (toEnd)
            scroll.ScrollToBottom();
        else
            scroll.ScrollToTop();
    }

    private void PreviewScroll_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Clicking metadata, an image, or empty space must also establish
        // preview focus. A TextBox still handles its own click and selection.
        if (sender is ScrollViewer viewer && !viewer.IsKeyboardFocusWithin)
            viewer.Focus();
    }

    // DisableHtml(): strip raw HTML / inline scripts / event-handler attributes from
    // Markdown. Without it a malicious .md could drop a <script> or an
    // <img onerror=...> that the rendered WebView2 would execute. We still allow
    // advanced Markdown features (tables, math, etc.).
    private static readonly MarkdownPipeline MarkdownPipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().DisableHtml().Build();
    private static readonly TimeSpan PreviewDebounce = TimeSpan.FromMilliseconds(120);

    private FileItem? _previewItem;
    private bool _isRenderedPreview;
    // Allows external (https) images for the *current* preview render only. Reset
    // on every UpdatePreview so the permission is never remembered — the user
    // must press the "Load images" button again for each preview, even when
    // re-selecting the same file.
    private bool _allowExternalImagesOnce;
    private readonly PreviewNavigation _previewNavigation = new();
    private (string Text, bool IsRendered)? _renderedPreviewFallback;
    private bool _pendingExternalImages;
    private Task<bool>? _webViewInitTask;
    private DispatcherTimer? _previewDebounceTimer;
    private IReadOnlyList<FileItem> _pendingPreviewSelection = Array.Empty<FileItem>();
    private string? _treePreviewPath;

    private sealed class PreviewMetadataState(FileItem item)
    {
        public FileItem Item { get; } = item;
        public FilePermissionInfo Permission { get; set; } = item.Permission;
        public string OwnerText { get; set; } = item.OwnerText;
        public string? EncodingName { get; set; }
        public string? NewlineName { get; set; }
        public string? Dimensions { get; set; }
    }

    private void SchedulePreviewUpdate(FileItem? item) =>
        SchedulePreviewUpdate(item is null ? Array.Empty<FileItem>() : new[] { item });

    private void SchedulePreviewUpdate(IEnumerable<FileItem> selection)
    {
        _treePreviewPath = null;
        _pendingPreviewSelection = selection.Where(i => !i.IsParent).ToArray();
        SchedulePendingPreview();
    }

    private void ScheduleTreePreview(string path)
    {
        _treePreviewPath = path;
        _pendingPreviewSelection = Array.Empty<FileItem>();
        SchedulePendingPreview();
    }

    private void ResumeListingPreview()
    {
        if (_treePreviewPath is not null)
        {
            SchedulePreviewUpdate(ActiveSelectedItems());
        }
    }

    private void SchedulePendingPreview()
    {
        // Immediately, not after the debounce: the quick preview must not keep
        // showing the old item while the selection has already moved on.
        CloseQuickPreviewIfSelectionMoved(_pendingPreviewSelection);

        if (PreviewHost.Visibility != Visibility.Visible)
        {
            return;
        }

        // Cancel the old render immediately, including its one-shot WebView2
        // authorization. The debounce delays only the new load.
        CancelPersistentPreview();
        if (_previewDebounceTimer is null)
        {
            _previewDebounceTimer = new DispatcherTimer { Interval = PreviewDebounce };
            _previewDebounceTimer.Tick += (_, _) =>
            {
                _previewDebounceTimer!.Stop();
                UpdatePreview(_pendingPreviewSelection, treeFolderPath: _treePreviewPath);
            };
        }
        _previewDebounceTimer.Stop();
        _previewDebounceTimer.Start();
    }

    private PreviewSecurityOptions BuildPreviewSecurityOptions() => new(
        EnablePdfPreview: _settings.EnablePdfPreview,
        PdfMaxBytes: _settings.PdfPreviewMaxBytes,
        Pdf: new PdfPreviewOptions(
            UserRendererPath: _settings.PdfRendererPath,
            AutoDetectRenderer: _settings.AutoDetectPdfRenderer,
            AllowShellThumbnailGenerate: _settings.AllowShellPdfThumbnail));

    private async void UpdatePreview(IReadOnlyList<FileItem> selection, bool allowExternalImages = false,
        string? treeFolderPath = null)
    {
        _previewDebounceTimer?.Stop();
        if (PreviewHost.Visibility != Visibility.Visible)
        {
            return;
        }

        // Capture the token immediately: lambdas and later awaits read it after
        // a newer preview may have disposed `cts` (cts.Token would then throw).
        var cts = ReplacePreviewToken();
        var token = cts.Token;
        // The external-image permission is per-render. Only LoadImages_Click
        // passes true for its explicit one-shot request.
        LoadImagesButton.Visibility = Visibility.Collapsed;
        ImagePreview.Visibility = Visibility.Collapsed;
        MultiImagePreview.Visibility = Visibility.Collapsed;
        MultiImagePreview.Children.Clear();
        TextPreview.Visibility = Visibility.Collapsed;
        TextPreview.Text = "";
        ImagePreview.Source = null;
        HideHtmlPreview();
        HideCsvPreview();
        ClearPreviewMetadata();
        PreviewScroll.ScrollToTop();
        PreviewScroll.ScrollToLeftEnd();
        PreviewInfoScroll.ScrollToTop();

        if (treeFolderPath is not null)
        {
            _previewItem = null;
            UpdateRenderedToggleVisibility(null);
            SetPreviewStatus(treeFolderPath);
            try
            {
                // Tree nodes carry only paths. Read the same folder metadata as
                // listing rows without blocking the dispatcher on slow drives.
                var includeOwner = _config.PreviewFields.Contains("owner", StringComparer.OrdinalIgnoreCase);
                var folder = await Task.Run(() =>
                {
                    var directory = new DirectoryInfo(treeFolderPath);
                    if (!directory.Exists)
                    {
                        throw new DirectoryNotFoundException(Loc.F("Folder not found: {0}", treeFolderPath));
                    }
                    token.ThrowIfCancellationRequested();
                    return FileItem.FromDirectory(directory, loadSmallIcon: false,
                        loadLargeIcon: false, includeOwner: includeOwner);
                }, token);
                if (token.IsCancellationRequested)
                {
                    return;
                }
                selection = new[] { folder };
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    AppendPreviewStatus(Loc.F("Preview error: {0}", ex.Message));
                }
                return;
            }
        }

        if (selection.Count == 0)
        {
            _previewItem = null;
            ClearPreviewMetadata();
            UpdateRenderedToggleVisibility(null);
            return;
        }

        if (selection.Count > 1)
        {
            _previewItem = null;
            UpdateRenderedToggleVisibility(null);
            SetPreviewStatus(BuildMultiSelectionSummary(selection));
            MultiImagePreview.Visibility = Visibility.Visible;
            var security = BuildPreviewSecurityOptions();
            foreach (var selected in selection)
            {
                if (token.IsCancellationRequested) return;
                MultiImagePreview.Children.Add(new TextBlock { Text = selected.Name, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4), Foreground = (Brush)FindResource("TfxForeground") });
                if (selected.IsDirectory || !FsHelpers.IsImage(Path.GetExtension(selected.FullPath).ToLowerInvariant()) || ArchivePath.Contains(selected.FullPath)) continue;
                try
                {
                    var image = await Task.Run(() => PreviewLoader.Load(selected.FullPath, security, token), token);
                    if (token.IsCancellationRequested) return;
                    if (image.Image is not null) MultiImagePreview.Children.Add(new Image { Source = image.Image, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 8) });
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    MultiImagePreview.Children.Add(new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap });
                }
            }
            return;
        }

        var item = selection[0];
        _previewItem = item;
        UpdateRenderedToggleVisibility(item);
        var metadata = new PreviewMetadataState(item);
        SetPreviewStatus("");
        RenderPreviewMetadata(metadata);

        if (ArchivePath.Contains(item.FullPath))
        {
            SetPreviewStatus(Loc.T("No preview inside archives."));
            return;
        }
        if (item.IsParent) return;

        var loadAccess = _config.PreviewFields.Contains("access", StringComparer.OrdinalIgnoreCase)
            && (_config.WindowsAclEnabled || WslGitPath.IsWslPath(item.FullPath))
            && metadata.Permission == FilePermissionInfo.Unavailable;
        var loadOwner = _config.PreviewFields.Contains("owner", StringComparer.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(metadata.OwnerText);
        if (loadAccess || loadOwner)
        {
            // Directory rows may omit ACL metadata queries when the columns
            // are hidden. Read just the selected item, independently of content.
            _ = LoadPreviewAccessAsync(metadata, loadAccess, loadOwner, token);
        }

        // Skip the File.Exists check on the UI thread: it can stall on slow
        // network shares. PreviewLoader will throw if the file actually went
        // away, and the catch below surfaces the error.

        try
        {
            var path = item.FullPath;
            if (item.IsDirectory)
            {
                var folderText = await Task.Run(() => FolderPreviewReader.Read(path, token), token);
                if (!token.IsCancellationRequested)
                {
                    TextPreview.Text = folderText;
                    TextPreview.Visibility = Visibility.Visible;
                }
                return;
            }

            var security = BuildPreviewSecurityOptions();
            var preview = await Task.Run(() => PreviewLoader.Load(path, security, token), token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            metadata.EncodingName = preview.EncodingName;
            metadata.NewlineName = preview.NewlineName;
            metadata.Dimensions = preview.Width is { } width && preview.Height is { } height ? $"{width} × {height}" : null;
            RenderPreviewMetadata(metadata);
            if (preview.Kind != PreviewKind.Text && !string.IsNullOrEmpty(preview.ExtraInfo))
            {
                AppendPreviewStatus(preview.ExtraInfo);
            }

            if (preview.Kind == PreviewKind.Image && preview.Image is not null)
            {
                ImagePreview.Source = preview.Image;
                ImagePreview.Visibility = Visibility.Visible;
            }
            else if (preview.Kind == PreviewKind.Text)
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (_settings.RenderMarkdownHtml && IsRenderable(extension))
                {
                    await ShowRenderedAsync(path, extension, preview.Text ?? "", allowExternalImages, token);
                }
                else
                {
                    await ShowSourceAsync(path, extension, preview.Text ?? "", token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                SetRenderedPreview(false);
                AppendPreviewStatus(Loc.F("Preview error: {0}", ex.Message));
            }
        }
    }

    private async Task LoadPreviewAccessAsync(PreviewMetadataState metadata, bool loadAccess, bool loadOwner,
        CancellationToken token)
    {
        try
        {
            var item = metadata.Item;
            var windowsAcl = _config.WindowsAclEnabled;
            var (access, owner) = await Task.Run(() =>
            {
                var permission = loadAccess
                    ? FilePermissionReader.Read(item.FullPath, item.IsDirectory, windowsAcl, token)
                    : metadata.Permission;
                token.ThrowIfCancellationRequested();
                var ownerText = loadOwner
                    ? FileItem.SafeOwner(item.IsDirectory ? new DirectoryInfo(item.FullPath) : new FileInfo(item.FullPath))
                    : metadata.OwnerText;
                return (permission, ownerText);
            }, token);
            if (token.IsCancellationRequested) return;
            metadata.Permission = access;
            metadata.OwnerText = owner;
            RenderPreviewMetadata(metadata);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // The footer already has the unavailable value. Permission
            // metadata failure must not prevent displaying the file itself.
        }
    }

    private void RenderPreviewMetadata(PreviewMetadataState metadata)
    {
        var item = metadata.Item;
        PreviewMetadata.Children.Clear();
        PreviewMetadata.RowDefinitions.Clear();
        PreviewMetadata.ColumnDefinitions.Clear();
        PreviewMetadata.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        PreviewMetadata.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var location = ArchivePath.Contains(item.FullPath) ? ArchivePath.GetParent(item.FullPath) : Path.GetDirectoryName(item.FullPath);
        var name = item.IsSearchResult ? Path.GetFileName(item.Name) : item.Name;
        foreach (var field in _config.PreviewFields)
        {
            var key = field.ToLowerInvariant();
            var (label, value) = key switch
            {
                "name" => ("", name),
                "kind" => (Loc.T("Type"), item.Kind),
                "size" => (Loc.T("Size"), item.SizeText),
                "dimensions" => (Loc.T("Dimensions"), metadata.Dimensions),
                "location" => (Loc.T("Location"), location ?? item.FullPath),
                "created" => (Loc.T("Date created"), item.CreatedText),
                "modified" => (Loc.T("Date modified"), item.ModifiedText),
                "access" => (Loc.T("Access"), _config.WindowsAclEnabled || WslGitPath.IsWslPath(item.FullPath)
                    ? metadata.Permission.FormatAccess(_config.ShowWindowsPermissionDetails) : "—"),
                "owner" => (Loc.T("Owner"), metadata.OwnerText),
                "encoding" => (Loc.T("Encoding"), metadata.EncodingName),
                "newline" => (Loc.T("Newline"), metadata.NewlineName),
                _ => (null, null),
            };
            if (label is null || (value is null && key is "encoding" or "newline" or "dimensions"))
            {
                continue;
            }

            var row = PreviewMetadata.RowDefinitions.Count;
            PreviewMetadata.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var valueBlock = new TextBlock
            {
                Text = string.IsNullOrEmpty(value) ? "—" : value,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 1),
            };
            valueBlock.SetResourceReference(TextBlock.ForegroundProperty, "TfxForeground");
            Grid.SetRow(valueBlock, row);
            if (label.Length == 0)
            {
                valueBlock.FontWeight = FontWeights.SemiBold;
                Grid.SetColumnSpan(valueBlock, 2);
            }
            else
            {
                var labelBlock = new TextBlock { Text = label, Margin = new Thickness(0, 1, 10, 1) };
                labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "TfxMuted");
                Grid.SetRow(labelBlock, row);
                PreviewMetadata.Children.Add(labelBlock);
                Grid.SetColumn(valueBlock, 1);
            }
            PreviewMetadata.Children.Add(valueBlock);
        }
        UpdatePreviewFooterVisibility();
    }

    private void ClearPreviewMetadata()
    {
        _isRenderedPreview = false;
        PreviewMetadata.Children.Clear();
        PreviewMetadata.RowDefinitions.Clear();
        SetPreviewStatus("");
    }

    private void SetPreviewStatus(string text)
    {
        InfoPreview.Text = text;
        InfoPreview.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        UpdatePreviewFooterVisibility();
    }

    private void AppendPreviewStatus(string text) =>
        SetPreviewStatus(string.IsNullOrEmpty(InfoPreview.Text) ? text : $"{InfoPreview.Text}\n{text}");

    private void SetRenderedPreview(bool isRendered)
    {
        _isRenderedPreview = isRendered;
        UpdatePreviewFooterVisibility();
    }

    private void UpdatePreviewFooterVisibility()
    {
        var showMetadata = PreviewMetadata.Children.Count > 0 && !(_config.HideMetadataWhenRendered && _isRenderedPreview);
        PreviewMetadata.Visibility = showMetadata ? Visibility.Visible : Visibility.Collapsed;
        PreviewInfoHost.Visibility = showMetadata || InfoPreview.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PreviewInfoScroll is not null)
        {
            PreviewInfoScroll.MaxHeight = Math.Min(260, e.NewSize.Height * .45);
        }
    }

    private static bool IsRenderable(string extension) =>
        extension is ".md" or ".markdown" or ".html" or ".htm" or ".csv" or ".tsv" or ".json";

    private static bool IsCsvLike(string extension) =>
        extension is ".csv" or ".tsv";

    private static string BuildMultiSelectionSummary(IReadOnlyList<FileItem> selection)
    {
        var totalSize = selection.Where(i => !i.IsDirectory).Sum(i => i.Size);
        return Loc.F("{0} items selected ({1})", selection.Count, FileItem.FormatSize(totalSize));
    }

    private void UpdateRenderedToggleVisibility(FileItem? item)
    {
        // Decide visibility from the FileItem alone — never call File.Exists
        // here. The item came from a recent directory enumeration and may sit
        // on a slow network share; the toggle is harmless even if the file
        // has since been removed.
        var visible = item is { IsDirectory: false, IsParent: false } &&
                      IsRenderable(Path.GetExtension(item.FullPath).ToLowerInvariant());
        RenderedToggle.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        RenderedToggle.IsChecked = _settings.RenderMarkdownHtml;
    }

    private async Task ShowSourceAsync(string path, string extension, string text, CancellationToken token, bool isRendered = false)
    {
        // Keep the ordinary TextBox as the fallback for unsupported formats,
        // unavailable WebView2, or an unusually large highlighted document.
        var language = string.IsNullOrEmpty(extension) ? Path.GetFileName(path) : extension;
        try
        {
            if (SourcePreviewHighlighter.Supports(language) && await EnsureWebViewAsync())
            {
                if (token.IsCancellationRequested) return;
                var highlighted = await Task.Run(() => SourcePreviewHighlighter.Highlight(text, language, token), token);
                if (token.IsCancellationRequested) return;
                if (highlighted is not null)
                {
                    var css = BuildSourceCss();
                    var html = BuildMarkdownDocument($"<pre><code>{highlighted}</code></pre>", css, false);
                    SetRenderedPreview(isRendered);
                    await ShowHtmlDocumentAsync(html, text, allowExternalImages: false, offerImages: false, token,
                        fallbackIsRendered: isRendered);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception)
        {
            if (!token.IsCancellationRequested) HideHtmlPreview();
        }
        if (!token.IsCancellationRequested)
        {
            TextPreview.Text = text;
            TextPreview.Visibility = Visibility.Visible;
            SetRenderedPreview(isRendered);
        }
    }

    private async Task ShowRenderedAsync(string path, string extension, string text, bool allowExternalImages, CancellationToken token)
    {
        if (IsCsvLike(extension))
        {
            await ShowCsvPreviewAsync(text, extension, token);
            return;
        }

        if (extension == ".json")
        {
            string? pretty;
            try
            {
                pretty = await Task.Run(() => JsonPrettyPrinter.TryPrettyPrint(text), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (token.IsCancellationRequested)
            {
                return;
            }
            await ShowSourceAsync(path, extension, pretty ?? text, token, isRendered: pretty is not null);
            return;
        }

        if (!await EnsureWebViewAsync())
        {
            if (token.IsCancellationRequested)
            {
                return;
            }
            TextPreview.Text = text;
            TextPreview.Visibility = Visibility.Visible;
            AppendPreviewStatus(Loc.F("WebView2 runtime is unavailable: {0}", "Microsoft Edge WebView2 Runtime"));
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var baseDir = Path.GetDirectoryName(path) ?? "";
            string fullHtml;
            if (extension is ".md" or ".markdown")
            {
                var css = BuildMarkdownCss();
                try
                {
                    fullHtml = await Task.Run(() =>
                    {
                        var bodyHtml = MarkdownPreviewDecoration.Decorate(Markdown.ToHtml(text, MarkdownPipeline), token);
                        if (allowExternalImages)
                        {
                            bodyHtml = EmbedLocalImages(bodyHtml, baseDir, token);
                        }
                        return BuildMarkdownDocument(bodyHtml, css, allowExternalImages);
                    }, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (token.IsCancellationRequested)
                {
                    return;
                }
            }
            else
            {
                // Don't Navigate() to file:// — that would re-enable same-origin
                // file:// fetches inside the page. Load the HTML as a string
                // (script-disabled WebView2 settings, see InitWebViewAsync)
                // instead, with a strict CSP wrapper so external requests and
                // inline scripts can't execute even if WebView2 settings drift.
                // Local <img> sources are resolved and inlined as data: URIs by
                // us (trusted C# code) rather than by relaxing the CSP to allow
                // file: — the WebView itself never gets file:// access.
                var htmlSource = text;
                if (allowExternalImages)
                {
                    try
                    {
                        htmlSource = await Task.Run(() => EmbedLocalImages(htmlSource, baseDir, token), token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                }
                fullHtml = BuildHtmlPreviewDocument(htmlSource, allowExternalImages);
            }
            SetRenderedPreview(true);
            await ShowHtmlDocumentAsync(fullHtml, text, allowExternalImages, offerImages: true, token);
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                ShowRenderedNavigationError(text);
            }
        }
    }

    private async Task ShowHtmlDocumentAsync(string fullHtml, string source, bool allowExternalImages,
        bool offerImages, CancellationToken token, bool fallbackIsRendered = false)
    {
        PreviewScroll.Visibility = Visibility.Collapsed;
        HtmlPreview.Visibility = Visibility.Visible;
        NavigatePreview(fullHtml, (source, fallbackIsRendered), allowExternalImages);
        LoadImagesButton.Visibility = offerImages && !allowExternalImages ? Visibility.Visible : Visibility.Collapsed;

        // If the runtime never starts the exact authorized navigation,
        // avoid leaving an empty preview visible indefinitely.
        await Task.Delay(TimeSpan.FromSeconds(5), token);
        if (!token.IsCancellationRequested && _renderedPreviewFallback is { } fallback && _previewNavigation.IsWaitingForStart)
        {
            ShowRenderedNavigationError(fallback.Text, isRendered: fallback.IsRendered);
        }
    }

    private const int CsvPreviewRowCap = 2000;
    private const int CsvPreviewColumnCap = 64;

    private async Task ShowCsvPreviewAsync(string text, string extension, CancellationToken token)
    {
        try
        {
            var delimiter = CsvParser.DetectDelimiter(extension);
            var (header, dataRows, totalDataRows, totalColumns) = await Task.Run(() =>
                CsvParser.ParsePreview(text, delimiter, CsvPreviewRowCap, CsvPreviewColumnCap, token), token);

            if (token.IsCancellationRequested)
            {
                return;
            }

            CsvPreview.Columns.Clear();
            if (header.Length == 0)
            {
                CsvPreview.ItemsSource = null;
                PreviewScroll.Visibility = Visibility.Collapsed;
                CsvPreview.Visibility = Visibility.Visible;
                SetRenderedPreview(true);
                return;
            }

            var columnCount = header.Length;
            for (var i = 0; i < columnCount; i++)
            {
                CsvPreview.Columns.Add(new DataGridTextColumn
                {
                    Header = header[i],
                    Binding = new Binding($"[{i}]"),
                });
            }

            CsvPreview.ItemsSource = dataRows;
            PreviewScroll.Visibility = Visibility.Collapsed;
            CsvPreview.Visibility = Visibility.Visible;
            SetRenderedPreview(true);

            if (totalDataRows > dataRows.Count || totalColumns > columnCount)
            {
                var msg = totalDataRows > dataRows.Count
                    ? Loc.F("Showing {0} of {1} rows", dataRows.Count, totalDataRows)
                    : "";
                if (totalColumns > columnCount)
                {
                    msg = string.IsNullOrEmpty(msg)
                        ? Loc.F("Showing {0} of {1} columns", columnCount, totalColumns)
                        : msg + " / " + Loc.F("Showing {0} of {1} columns", columnCount, totalColumns);
                }
                AppendPreviewStatus(msg);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                SetRenderedPreview(false);
                HideCsvPreview();
                TextPreview.Text = text;
                TextPreview.Visibility = Visibility.Visible;
                AppendPreviewStatus(Loc.F("Preview error: {0}", ex.Message));
            }
        }
    }

    private void HideCsvPreview()
    {
        CsvPreview.Visibility = Visibility.Collapsed;
        CsvPreview.ItemsSource = null;
        CsvPreview.Columns.Clear();
        if (HtmlPreview.Visibility == Visibility.Collapsed)
        {
            PreviewScroll.Visibility = Visibility.Visible;
        }
    }

    private Task<bool> EnsureWebViewAsync()
    {
        if (_webViewInitTask != null)
        {
            return _webViewInitTask;
        }
        _webViewInitTask = InitWebViewAsync();
        return _webViewInitTask;
    }

    private async Task<bool> InitWebViewAsync()
    {
        try
        {
            var env = await EnsureWebView2EnvironmentAsync();
            await HtmlPreview.EnsureCoreWebView2Async(env);
            if (HtmlPreview.CoreWebView2 is { } cw2)
            {
                // Disable JavaScript / form fills / DevTools in the preview
                // WebView2. Markdown rendering doesn't need any of these, and
                // turning them off neutralises an entire class of attacks
                // (XSS in rendered HTML, file:// fetches, drive-by navigation).
                cw2.Settings.IsScriptEnabled = false;
                cw2.Settings.AreDefaultScriptDialogsEnabled = false;
                cw2.Settings.IsWebMessageEnabled = false;
                cw2.Settings.AreDevToolsEnabled = false;
                cw2.Settings.AreHostObjectsAllowed = false;
                cw2.Settings.IsBuiltInErrorPageEnabled = false;
                cw2.Settings.IsGeneralAutofillEnabled = false;
                cw2.Settings.IsPasswordAutosaveEnabled = false;
                // Only the exact, single-use document URI generated by the host
                // may navigate. A document cannot open a URL or refresh itself.
                cw2.NavigationStarting += (_, e) =>
                {
                    e.Cancel = !_previewNavigation.TryStart(e.Uri, e.NavigationId, e.IsRedirected, e.IsUserInitiated);
                    if (!e.Cancel)
                    {
                        _allowExternalImagesOnce = _pendingExternalImages;
                    }
                };
                cw2.NavigationCompleted += (_, e) =>
                {
                    if (!_previewNavigation.TryComplete(e.NavigationId))
                    {
                        return;
                    }
                    var fallback = _renderedPreviewFallback;
                    _renderedPreviewFallback = null;
                    if (!e.IsSuccess && fallback is { } content)
                    {
                        ShowRenderedNavigationError(content.Text, e.WebErrorStatus.ToString(), content.IsRendered);
                    }
                };
                cw2.FrameNavigationStarting += (_, e) => e.Cancel = true;
                cw2.NewWindowRequested += (_, e) => e.Handled = true;
                cw2.DownloadStarting += (_, e) => e.Cancel = true;
                cw2.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
                cw2.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                cw2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                    CoreWebView2WebResourceRequestSourceKinds.All);
                cw2.WebResourceRequested += (_, e) =>
                {
                    if (_allowExternalImagesOnce && e.ResourceContext == CoreWebView2WebResourceContext.Image
                        && Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
                        && uri.Scheme == Uri.UriSchemeHttps)
                    {
                        return;
                    }
                    if (!e.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(e.Request.Uri, "about:blank", StringComparison.OrdinalIgnoreCase))
                    {
                        e.Response = env.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    }
                };
            }
            return HtmlPreview.CoreWebView2 != null;
        }
        catch
        {
            return false;
        }
    }

    private void HideHtmlPreview(bool clearBrowser = true)
    {
        var wasVisible = HtmlPreview.Visibility == Visibility.Visible;
        HtmlPreview.Visibility = Visibility.Collapsed;
        PreviewScroll.Visibility = Visibility.Visible;
        _previewNavigation.Reset();
        _renderedPreviewFallback = null;
        _pendingExternalImages = false;
        _allowExternalImagesOnce = false;
        // Only clear WebView2 when it was actually showing something, to avoid
        // flooding the navigation queue on selection changes.
        if (clearBrowser && wasVisible && HtmlPreview.CoreWebView2 != null)
        {
            try
            {
                var inputColor = CssColor("TfxInput");
                NavigatePreview($"<html><body style='background:{inputColor};'></body></html>", null, false);
            }
            catch
            {
            }
        }
    }

    private void NavigatePreview(string html, (string Text, bool IsRendered)? fallback, bool allowExternalImages)
    {
        var uri = _previewNavigation.Prepare(html);
        if (uri is null)
        {
            throw new InvalidOperationException("The rendered preview exceeds the navigation size limit.");
        }
        _renderedPreviewFallback = fallback;
        _pendingExternalImages = allowExternalImages;
        try
        {
            HtmlPreview.CoreWebView2.Navigate(uri);
        }
        catch
        {
            _previewNavigation.Reset();
            _renderedPreviewFallback = null;
            _pendingExternalImages = false;
            _allowExternalImagesOnce = false;
            throw;
        }
    }

    private void ShowRenderedNavigationError(string source, string? status = null, bool isRendered = false)
    {
        // A pretty-printed JSON document is still rendered when syntax
        // highlighting fails and it falls back to the ordinary text control.
        SetRenderedPreview(isRendered);
        HideHtmlPreview();
        LoadImagesButton.Visibility = Visibility.Collapsed;
        TextPreview.Text = source;
        TextPreview.Visibility = Visibility.Visible;
        var message = Loc.T("Rendered preview unavailable. Showing source instead.");
        AppendPreviewStatus(status is null ? message : $"{message} ({status})");
    }

    private string BuildSourceCss()
    {
        var scheme = ColorSchemeForCss();
        // Escape every character of configured family names before using them
        // inside CSS strings; a family can never terminate the style element.
        var families = TextPreview.FontFamily.Source.Split(',').Select(family =>
            "'" + string.Concat(family.Trim().Select(character => $"\\{(int)character:X} ")) + "'");
        var font = string.Join(",", families) + ", monospace";
        var size = TextPreview.FontSize.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $$"""
            :root { color-scheme: {{scheme}}; }
            body { margin:10px; background:{{CssColor("TfxInput")}}; color:{{CssColor("TfxForeground")}}; }
            pre, code { font-family: {{font}}; font-size:{{size}}px; margin:0; }
            pre { white-space:pre-wrap; overflow-wrap:anywhere; line-height:1.45; tab-size:4; }
            {{SourcePreviewHighlighter.Css(scheme == "light")}}
            """;
    }

    private string BuildMarkdownCss()
    {
        var scheme = ColorSchemeForCss();
        return $$"""
:root { color-scheme: {{scheme}}; }
body { background:{{CssColor("TfxInput")}}; color:{{CssColor("TfxForeground")}}; font-family:'Yu Gothic UI', Consolas, sans-serif; padding:16px; line-height:1.55; word-break:break-word; }
h1,h2,h3,h4,h5,h6 { color:{{CssColor("TfxForeground")}}; border-bottom:1px solid {{CssColor("TfxBorder")}}; padding-bottom:.2em; margin-top:1.2em; }
code { background:{{CssColor("TfxPanel")}}; padding:1px 4px; border-radius:3px; font-family:Consolas, monospace; }
pre { background:{{CssColor("TfxPanel")}}; padding:10px; border-radius:4px; overflow:auto; }
pre code { padding:0; background:transparent; }
a { color:{{CssColor("TfxAccent")}}; }
table { border-collapse:collapse; }
th, td { border:1px solid {{CssColor("TfxBorder")}}; padding:4px 8px; }
blockquote { color:{{CssColor("TfxMuted")}}; border-left:3px solid {{CssColor("TfxBorder")}}; padding-left:10px; margin-left:0; }
hr { border:0; border-top:1px solid {{CssColor("TfxBorder")}}; }
img { max-width:100%; }
{{SourcePreviewHighlighter.Css(scheme == "light")}}
{{MarkdownPreviewDecoration.Css(scheme == "light")}}
""";
    }

    private string BuildMarkdownDocument(string bodyHtml, string css, bool allowExternalImages)
    {
        // Defense-in-depth CSP: even though DisableHtml() strips inline scripts
        // and `javascript:` URLs at the Markdig level, set a strict policy in
        // case some future pipeline change re-enables raw HTML. Allows our own
        // inline <style> block but forbids scripts entirely and blocks all
        // network fetches (so a leak-via-image / fetch is impossible).
        var csp = $"default-src 'none'; {ImgSrcDirective(allowExternalImages)} style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none';";
        return $"<!doctype html><html><head><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"{csp}\"><style>{css}</style></head><body>{bodyHtml}</body></html>";
    }

    /// <summary>
    /// The CSP <c>img-src</c> directive for the preview. Data URIs are always
    /// allowed — this is also what lets local images through, since
    /// <see cref="EmbedLocalImages"/> inlines them as data: URIs before the HTML
    /// ever reaches the WebView; <c>https:</c> is added on top only when the user
    /// pressed "Load images" for the current render (never remembered).
    /// </summary>
    private static string ImgSrcDirective(bool allowExternalImages) =>
        allowExternalImages ? "img-src data: https:;" : "img-src data:;";

    private static readonly Regex ImgSrcRegex =
        new("""(<img\b[^>]*?\bsrc\s*=\s*)("([^"]*)"|'([^']*)')""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Leave room for the document wrapper and encoded navigation URI.
    private const int MaxPreviewHtmlChars = 1_000_000;
    private const int PreviewWrapperAllowance = 32 * 1024;

    private static readonly HashSet<string> LocalImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".svg" };

    /// <summary>
    /// Inlines local (non-http/https/data) &lt;img&gt; sources as data: URIs,
    /// resolved relative to <paramref name="baseDir"/>. Only called for the
    /// current render when the user pressed "Load images" — the WebView itself
    /// never gets file:// access; we read the bytes ourselves in trusted code
    /// and hand the page an already-embedded data: URI.
    /// </summary>
    private static string EmbedLocalImages(string html, string baseDir, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var remaining = MaxPreviewHtmlChars - PreviewWrapperAllowance - html.Length;
        if (remaining <= 64) return html;
        var result = ImgSrcRegex.Replace(html, match =>
        {
            token.ThrowIfCancellationRequested();
            var prefix = match.Groups[1].Value;
            var src = match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
            var dataUri = TryLoadLocalImageAsDataUri(src, baseDir, remaining, token);
            if (dataUri is null)
            {
                return match.Value;
            }
            remaining -= Math.Max(0, dataUri.Length - src.Length);
            var quote = match.Groups[3].Success ? '"' : '\'';
            return $"{prefix}{quote}{dataUri}{quote}";
        });
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static string? TryLoadLocalImageAsDataUri(string src, string baseDir, int remainingChars, CancellationToken token)
    {
        if (remainingChars <= 64 || string.IsNullOrWhiteSpace(src) ||
            src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            var decoded = Uri.UnescapeDataString(src);
            string fullPath;
            if (decoded.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                fullPath = new Uri(decoded).LocalPath;
            }
            else if (Path.IsPathRooted(decoded))
            {
                fullPath = decoded;
            }
            else if (!string.IsNullOrEmpty(baseDir))
            {
                fullPath = Path.GetFullPath(Path.Combine(baseDir, decoded));
            }
            else
            {
                return null;
            }

            fullPath = Path.GetFullPath(fullPath);
            if (!IsLocalPreviewImagePath(fullPath, token))
            {
                return null;
            }
            var extension = Path.GetExtension(fullPath).ToLowerInvariant();
            token.ThrowIfCancellationRequested();
            if (!LocalImageExtensions.Contains(extension) || !File.Exists(fullPath))
            {
                return null;
            }

            var mime = extension switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".bmp" => "image/bmp",
                ".webp" => "image/webp",
                ".ico" => "image/x-icon",
                ".svg" => "image/svg+xml",
                _ => "application/octet-stream",
            };
            token.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(fullPath);
            var length = stream.Length;
            if (length > (remainingChars - 64) / 4 * 3)
            {
                return null;
            }
            token.ThrowIfCancellationRequested();
            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            token.ThrowIfCancellationRequested();
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsLocalPreviewImagePath(string path, CancellationToken token)
    {
        // Reject UNC, device names, alternate streams and mapped network
        // drives before probing the file. Reparse components can redirect an
        // otherwise local path to a remote share, so skip those images too.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
            || path[2] != '\\' || path.AsSpan(2).Contains(':'))
        {
            return false;
        }
        var root = path[..3];
        token.ThrowIfCancellationRequested();
        var driveType = new DriveInfo(root).DriveType;
        if (driveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
        {
            return false;
        }
        var current = root;
        foreach (var component in path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            token.ThrowIfCancellationRequested();
            current = Path.Combine(current, component);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
        }
        return true;
    }

    private string ColorSchemeForCss()
    {
        if (FindResource("TfxInput") is SolidColorBrush brush)
        {
            var luminance = (0.299 * brush.Color.R) + (0.587 * brush.Color.G) + (0.114 * brush.Color.B);
            return luminance > 140 ? "light" : "dark";
        }

        return "dark";
    }

    private string CssColor(string resourceKey)
    {
        if (FindResource(resourceKey) is SolidColorBrush brush)
        {
            return $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}";
        }

        return "#000000";
    }

    /// <summary>
    /// Wraps a user-supplied .html / .htm document with a strict CSP so that any
    /// inline scripts, <c>file://</c> fetches, or third-party resource loads it
    /// tries to perform are blocked. WebView2 also has JavaScript disabled at
    /// the settings level (see <see cref="InitWebViewAsync"/>), so this is a
    /// belt-and-braces measure for the rendered view.
    /// </summary>
    private string BuildHtmlPreviewDocument(string htmlSource, bool allowExternalImages)
    {
        var csp = $"default-src 'none'; {ImgSrcDirective(allowExternalImages)} style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none';";
        // Wrap the original document inside our shell — the CSP <meta> in the
        // head we control wins because it appears first.
        return $"<!doctype html><html><head><meta charset='utf-8'><meta http-equiv='Content-Security-Policy' content=\"{csp}\"></head><body>{htmlSource}</body></html>";
    }

    private CancellationTokenSource ReplacePreviewToken()
    {
        var next = new CancellationTokenSource();
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = next;
        return next;
    }

    private void CancelPersistentPreview(bool clearBrowser = true)
    {
        _previewDebounceTimer?.Stop();
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
        _previewItem = null;
        ClearPreviewMetadata();
        LoadImagesButton.Visibility = Visibility.Collapsed;
        RenderedToggle.Visibility = Visibility.Collapsed;
        HideHtmlPreview(clearBrowser);
        if (CsvPreview.Visibility == Visibility.Visible)
        {
            HideCsvPreview();
        }
    }

    private void SetPreviewVisible(bool visible)
    {
        PreviewColumn.MinWidth = visible ? 240 : 0;
        var previewWidth = _settings.PreviewWidth >= 240 ? _settings.PreviewWidth : 320;
        PreviewColumn.Width = visible ? new GridLength(previewWidth) : new GridLength(0);
        PreviewHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdatePaneLayout();
        PreviewButton.IsChecked = visible;
        ClampPreviewWidth();

        if (visible)
        {
            // The selection may have changed while hidden (including a pane
            // switch), so read the live selection instead of the last render.
            UpdatePreview(ActiveSelectedItems().Where(i => !i.IsParent).ToArray(),
                treeFolderPath: _treePreviewPath);
        }
        else
        {
            CancelPersistentPreview();
            ImagePreview.Source = null;
            TextPreview.Text = "";
            HideCsvPreview();
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => ClampPreviewWidth();

    /// <summary>
    /// Keeps the preview pane inside the window so it never overflows the right
    /// edge — which would clip content and let the WebView2 (a child HWND) cover
    /// the window's right resize grip. Caps the preview column to the space left
    /// after the sidebar and the main pane's minimum width. Safe to run on every
    /// size change: the window is no longer grown when the preview opens, so
    /// there is no window-resize logic to fight, and it only ever shrinks the
    /// column.
    /// </summary>
    private void ClampPreviewWidth()
    {
        if (PreviewColumn.Width.Value <= 0)
        {
            return; // preview hidden
        }

        var available = ActualWidth; // window width (client ≈ window for the borderless chrome)
        if (available <= 0)
        {
            return; // not laid out yet
        }

        var sidebar = SidebarColumn.Width.Value;
        var splitters = PreviewSplitterColumn.Width.Value + SidebarSplitterColumn.Width.Value;
        var maxPreview = available - sidebar - splitters - MainPaneColumn.MinWidth;
        if (maxPreview < PreviewColumn.MinWidth)
        {
            maxPreview = PreviewColumn.MinWidth;
        }

        if (PreviewColumn.Width.Value > maxPreview)
        {
            PreviewColumn.Width = new GridLength(maxPreview);
        }
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => TogglePreview();

    private void TogglePreview()
    {
        // Fixed window, split width: toggling the preview only shows/hides the
        // preview column. The window position and size never change; the main
        // file pane (the star column) gives up / reclaims the width.
        var willBeVisible = PreviewColumn.Width.Value == 0;
        SetPreviewVisible(willBeVisible);
        SaveSettings();
    }

    private void RenderedToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.RenderMarkdownHtml = RenderedToggle.IsChecked == true;
        SaveSettings();
        UpdatePreview(_previewItem is null ? Array.Empty<FileItem>() : new[] { _previewItem });
    }

    /// <summary>
    /// Re-renders the current preview with external (https) images allowed, for
    /// this render only. UpdatePreview resets the flag, so selecting any file
    /// (including re-selecting this one) requires pressing the button again.
    /// </summary>
    private void LoadImages_Click(object sender, RoutedEventArgs e)
    {
        if (_previewItem is null || PreviewHost.Visibility != Visibility.Visible)
        {
            return;
        }
        // Re-run the preview pipeline with consent captured for this render.
        UpdatePreview(new[] { _previewItem }, allowExternalImages: true);
    }
}
