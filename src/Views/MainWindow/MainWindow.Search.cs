using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    private const int SubfolderSearchBatch = 50;
    private static readonly TimeSpan SubfolderStatusInterval = TimeSpan.FromMilliseconds(250);

    private CancellationTokenSource? _subfolderSearchCts;
    // True while the walker is running.
    private bool _subfolderSearchActive;
    // True from search start until the user leaves search mode (Esc, empty
    // Enter, navigation, reload). Covers the "complete" state too, so the
    // status line keeps the search summary while results are on screen.
    private bool _subfolderSearchShown;
    private Pane _subfolderSearchPane;
    private string _subfolderSearchRoot = "";
    private string _subfolderSearchQuery = "";
    private int _subfolderSearchMatches;
    private SubfolderSearchProgress? _subfolderSearchProgress;
    private readonly System.Diagnostics.Stopwatch _subfolderSearchStopwatch = new();
    private System.Windows.Threading.DispatcherTimer? _subfolderSearchTimer;
    private SearchOrderSession? _searchOrderSession;

    // Dispatcher-owned state. Only a matching revision may publish a worker's
    // output; file operations, new headers and navigation invalidate snapshots.
    private sealed class SearchOrderSession(Pane pane, FileItemComparer? comparer, bool includePermission, bool windowsAcl)
    {
        public Pane Pane { get; } = pane;
        public FileItemComparer? RequestedSort = comparer;
        public FileItemComparer? AppliedSort = comparer;
        // The batch reader uses only this flag across threads. The remaining
        // ordering state belongs to the dispatcher.
        public volatile bool SortRequested = comparer is not null;
        public bool OrderDirty;
        public long Revision;
        public SemaphoreSlim PublishGate { get; } = new(1);
        public HashSet<string> PrunePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> CaseOnlyRenamedPaths { get; } = new(StringComparer.Ordinal);
        public CancellationTokenSource? PruneRead;
        public bool PrunePending;
        public bool IncludePermission = includePermission;
        public bool WindowsAcl = windowsAcl;
        public bool PermissionRefreshPending;
        public CancellationTokenSource? PermissionRead;
        // Permission reads are serialized by PublishGate. Remember a failed
        // WSL distribution across batches of the same recursive search.
        public HashSet<string> UnavailablePermissionDistributions { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Shared between the walker thread and the UI: the number of entries
    /// enumerated so far (matching or not). Read on the UI thread by the
    /// status timer; written with Interlocked on the walker thread.
    /// </summary>
    private sealed class SubfolderSearchProgress
    {
        public long Scanned;
    }

    /// <summary>True when the active pane is showing subfolder-search results.</summary>
    private bool IsSearchStatusShown => _subfolderSearchShown && _subfolderSearchPane == ActivePane;

    /// <summary>
    /// Single source of the search status text: "Searching / Search complete",
    /// elapsed time, entries scanned, matches. UpdateStatus renders this while
    /// search results are shown, so no other status writer interleaves with it.
    /// </summary>
    private string BuildSearchStatusText()
    {
        var scanned = _subfolderSearchProgress is { } progress
            ? Interlocked.Read(ref progress.Scanned)
            : 0L;
        var elapsed = FormatSearchElapsed(_subfolderSearchStopwatch.Elapsed);
        var key = _subfolderSearchActive
            ? "Searching \"{0}\"  {1}  scanned {2:N0}  matched {3:N0}"
            : "Search complete \"{0}\"  {1}  scanned {2:N0}  matched {3:N0}";
        return Loc.F(key, _subfolderSearchQuery, elapsed, scanned, _subfolderSearchMatches);
    }

    private static string FormatSearchElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 60)
        {
            return Loc.F("{0:0.0}s", elapsed.TotalSeconds);
        }
        return Loc.F("{0}m {1:00}s", (int)elapsed.TotalMinutes, elapsed.Seconds);
    }

    private void FocusSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        // Running (or clearing) a search replaces the rows the quick preview
        // was opened on.
        if (e.Key is Key.Escape or Key.Enter)
        {
            CloseQuickPreview();
        }

        if (e.Key == Key.Escape)
        {
            if (_subfolderSearchShown)
            {
                LeaveSubfolderSearch();
            }
            else
            {
                // No search on screen: Esc just clears the box and refreshes.
                SearchBox.Text = "";
                foreach (var pane in VisiblePanes) Reload(GridOf(pane));
            }
            FocusActiveListing();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var query = SearchBox.Text.Trim();
            if (string.IsNullOrEmpty(query))
            {
                foreach (var pane in VisiblePanes) Reload(GridOf(pane));
            }
            else
            {
                StartSubfolderSearch(query);
            }
            e.Handled = true;
        }
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Up / Down / PageUp / PageDown drive the listing selection from the
        // search box when the box is empty, and also while search results are
        // on screen (the query text stays in the box after Enter, so the
        // empty-box rule alone left no way to step into the results).
        var forwardToListing = string.IsNullOrEmpty(SearchBox.Text) || _subfolderSearchShown;
        if (!forwardToListing || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        if (e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
        {
            MoveActiveListingSelection(e.Key);
            e.Handled = true;
        }
    }

    // ─── Recursive (subfolder) search ──────────────────────────────────────

    private void StartSubfolderSearch(string query)
    {
        var pane = ActivePane;
        var grid = GridOf(pane);
        var root = GetCurrentPath(grid);

        // Subfolder search is disabled inside zip archives — the existing
        // archive listing is already flat enough, and a recursive walk would
        // need to re-open the archive per visit.
        if (string.IsNullOrEmpty(root) || ArchivePath.Contains(root))
        {
            return;
        }

        var restoreOtherPane = _subfolderSearchShown && _subfolderSearchPane != pane;
        var previousPane = _subfolderSearchPane;
        CancelSubfolderSearch();
        if (restoreOtherPane)
        {
            ClearListing(previousPane);
            Reload(GridOf(previousPane));
        }

        InvalidateNavigation(pane);
        InvalidateListing(pane);
        ResetDimensionSort(pane);
        var cts = new CancellationTokenSource();
        var progress = new SubfolderSearchProgress();
        _subfolderSearchCts = cts;
        _subfolderSearchActive = true;
        _subfolderSearchShown = true;
        _subfolderSearchPane = pane;
        _subfolderSearchRoot = root;
        _subfolderSearchQuery = query;
        _subfolderSearchMatches = 0;
        _subfolderSearchProgress = progress;
        _subfolderSearchStopwatch.Restart();
        var session = new SearchOrderSession(pane, _paneSorts.GetValueOrDefault(pane),
            IsPermissionColumnVisible(), _config.WindowsAclEnabled);
        _searchOrderSession = session;
        var target = ItemsOf(pane);
        _syncingSelection = true;
        try
        {
            target.Clear();
            SuspendListingSort(pane);
        }
        finally
        {
            _syncingSelection = false;
        }
        _listingAnchorIndex = -1;
        _listingLeadIndex = -1;
        SchedulePreviewUpdate(ActiveSelectedItems());

        var showHidden = ShowHidden;
        UpdateStatus();
        StartSearchStatusTimer();

        _ = RunSubfolderSearchAsync(session, root, query, showHidden, progress, cts);
    }

    // Periodic status refresh on the UI thread. Decoupled from match arrival
    // so a search that finds nothing for a long stretch still shows elapsed
    // time and the scanned count moving.
    private void StartSearchStatusTimer()
    {
        if (_subfolderSearchTimer is null)
        {
            _subfolderSearchTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = SubfolderStatusInterval,
            };
            _subfolderSearchTimer.Tick += (_, _) =>
            {
                if (_subfolderSearchActive)
                {
                    UpdateStatus();
                }
                else
                {
                    _subfolderSearchTimer!.Stop();
                }
            };
        }
        _subfolderSearchTimer.Start();
    }

    private void StopSearchStatusTimer()
    {
        _subfolderSearchTimer?.Stop();
        _subfolderSearchStopwatch.Stop();
    }

    private async Task RunSubfolderSearchAsync(
        SearchOrderSession session,
        string root,
        string query,
        bool showHidden,
        SubfolderSearchProgress progress,
        CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            // Drain and batch on a worker too, even when the channel already
            // has data ready. Each publication is awaited for backpressure.
            await Task.Run(async () =>
            {
                await foreach (var batch in EnumerateMatchBatchesAsync(session, root, query, showHidden, progress, token))
                {
                    token.ThrowIfCancellationRequested();
                    await Dispatcher.InvokeAsync<Task>(() => PublishSearchRowsAsync(session, batch),
                        DispatcherPriority.Background, token).Task.Unwrap();
                }
            }, token);

            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                _subfolderSearchMatches = ItemsOf(session.Pane).Count;
                FinishSubfolderSearch(cts);
                UpdateStatus();
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancellation: leave whatever results we already streamed.
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_subfolderSearchCts, cts)) return;
                FinishSubfolderSearch(cts);
                SetStatus(ex.Message);
            });
        }
        finally
        {
            FinishSubfolderSearch(cts);
            cts.Dispose();
        }
    }

    // Marks the walker as finished (idempotent). Leaves _subfolderSearchShown
    // set: results stay on screen with the "Search complete" summary until the
    // user leaves search mode.
    private void FinishSubfolderSearch(CancellationTokenSource cts)
    {
        if (!ReferenceEquals(_subfolderSearchCts, cts))
        {
            return;
        }
        _subfolderSearchCts = null;
        _subfolderSearchActive = false;
        StopSearchStatusTimer();
    }

    private async void RequestSearchSort(FileItemComparer comparer)
    {
        if (_searchOrderSession is not { } session) return;
        session.RequestedSort = comparer;
        session.SortRequested = true;
        session.Revision++;
        try
        {
            await PublishSearchRowsAsync(session, []);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_searchOrderSession, session)) SetStatus(ex.Message);
        }
    }

    private async void UpdateSearchPermissionVisibility(bool visible)
    {
        var windowsAcl = _config.WindowsAclEnabled;
        if (_searchOrderSession is not { } session ||
            session.IncludePermission == visible && session.WindowsAcl == windowsAcl) return;
        session.IncludePermission = visible;
        session.WindowsAcl = windowsAcl;
        session.PermissionRefreshPending = visible;
        session.Revision++;
        session.PermissionRead?.Cancel();
        if (!visible)
        {
            return;
        }

        try
        {
            await PublishSearchRowsAsync(session, []);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_searchOrderSession, session)) SetStatus(ex.Message);
        }
    }

    private async Task<bool> ReadSearchPermissionsAsync(SearchOrderSession session, FileItem[] candidates, bool refresh)
    {
        using var read = new CancellationTokenSource();
        session.PermissionRead = read;
        try
        {
            var windowsAcl = session.WindowsAcl;
            var permissions = await RunListingReadAsync(session.Pane, () =>
                FilePermissionReader.ReadAll(candidates, windowsAcl, read.Token, session.UnavailablePermissionDistributions), read.Token);
            if (read.IsCancellationRequested || !ReferenceEquals(_searchOrderSession, session) || !session.IncludePermission)
                return false;

            foreach (var (item, permission) in permissions) item.SetPermission(permission);
            if (refresh && session.RequestedSort?.SortsByPermission == true) session.OrderDirty = true;
            return true;
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            session.PermissionRead = null;
        }
    }

    private bool IsBusyForSearchPublication(Pane pane)
    {
        var grid = GridOf(pane);
        // A right-click primes a potential drag, even if the context menu was
        // used instead. A stale pending item must not block results forever.
        var dragging = _pendingFileDragItem is not null &&
            (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed
                || _nativeRightDragInProgress);
        return !grid.IsReadOnly || dragging || _isRubberBandSelecting
            || grid.ContextMenu is { IsOpen: true } || IconViewOf(pane).ContextMenu is { IsOpen: true };
    }

    private async Task PublishSearchRowsAsync(SearchOrderSession session, FileItem[] incoming)
    {
        await session.PublishGate.WaitAsync();
        try
        {
            var incomingPermissionsRead = false;
            while (ReferenceEquals(_searchOrderSession, session))
            {
                if (session.IncludePermission && (session.PermissionRefreshPending || !incomingPermissionsRead && incoming.Length > 0))
                {
                    var refresh = session.PermissionRefreshPending;
                    session.PermissionRefreshPending = false;
                    var mutationRevision = _fileMutationRevision;
                    var candidates = refresh ? ItemsOf(session.Pane).Concat(incoming).ToArray() : incoming;
                    incomingPermissionsRead = await ReadSearchPermissionsAsync(session, candidates, refresh);
                    if (!ReferenceEquals(_searchOrderSession, session)) return;
                    if (refresh && session.IncludePermission && mutationRevision != _fileMutationRevision)
                        session.PermissionRefreshPending = true;
                    if (session.PermissionRefreshPending) continue;
                }

                if (incoming.Length == 0 && !session.OrderDirty
                    && ReferenceEquals(session.RequestedSort, session.AppliedSort)) return;

                if (IsBusyForSearchPublication(session.Pane))
                {
                    await Task.Delay(50);
                    continue;
                }

                var target = ItemsOf(session.Pane);
                var revision = session.Revision;
                var comparer = session.RequestedSort;
                // With no active sort, the source view can append matches
                // directly. Copying all existing rows would be unnecessary.
                FileItem[]? existing = null;
                if (comparer is not null)
                {
                    using (PerformanceTrace.Begin("Recursive search UI snapshot"))
                    {
                        existing = target.ToArray();
                    }
                }
                var alreadySorted = !session.OrderDirty && ReferenceEquals(comparer, session.AppliedSort);
                var prune = session.PrunePaths.Count == 0 ? null : new SearchPathSet(session.PrunePaths);
                var caseOnlyRenames = session.CaseOnlyRenamedPaths.ToArray();
                var rows = comparer is null && prune is null && caseOnlyRenames.Length == 0 ? incoming : await Task.Run(() =>
                {
                    // The walker may have queued a row just before a delete,
                    // move or rename. Never restore a now-obsolete result.
                    var batch = prune is null && caseOnlyRenames.Length == 0 ? incoming : incoming.Where(item =>
                        !caseOnlyRenames.Any(path => IsSameOrDescendantWithExactCase(path, item.FullPath))
                        && (!(prune?.ContainsOrIsAncestorOf(item.FullPath) ?? false)
                            || File.Exists(item.FullPath) || Directory.Exists(item.FullPath))).ToArray();
                    if (comparer is null) return batch;
                    using var trace = PerformanceTrace.Begin("Recursive search sort/merge");
                    return SearchResultOrdering.Combine(existing!, batch, comparer, alreadySorted);
                });

                while (ReferenceEquals(_searchOrderSession, session) && revision == session.Revision
                    && IsBusyForSearchPublication(session.Pane))
                {
                    await Task.Delay(50);
                }
                if (!ReferenceEquals(_searchOrderSession, session)) return;
                if (revision != session.Revision) continue;

                using (PerformanceTrace.Begin("Recursive search UI apply"))
                {
                    if (comparer is null)
                    {
                        foreach (var item in rows) target.Add(item);
                    }
                    else if (!alreadySorted || rows.Length != existing!.Length)
                    {
                        ReplacePublishedSearchRows(session.Pane, target, rows);
                    }
                }
                session.AppliedSort = comparer;
                session.OrderDirty = false;
                _subfolderSearchMatches = target.Count;
                UpdateStatus();
                return;
            }
        }
        finally
        {
            session.PublishGate.Release();
        }
    }

    private static bool IsSameOrDescendantWithExactCase(string root, string path) =>
        string.Equals(root, path, StringComparison.Ordinal)
        || (path.Length > root.Length && path.StartsWith(root, StringComparison.Ordinal)
            && (path[root.Length] == Path.DirectorySeparatorChar || path[root.Length] == Path.AltDirectorySeparatorChar));

    private void ReplacePublishedSearchRows(Pane pane, BulkObservableCollection<FileItem> target, FileItem[] rows)
    {
        var grid = GridOf(pane);
        var iconView = IconViewOf(pane);
        var gridSelection = grid.SelectedItems.Cast<FileItem>().ToArray();
        var iconSelection = iconView.SelectedItems.Cast<FileItem>().ToArray();

        // Remember the top visible row by reference. Reset changes indices
        // and the icon panel intentionally resets its offset to zero.
        var icons = _settings.ViewMode == ViewMode.Icons;
        var scroll = FindVisualChild<ScrollViewer>(icons ? iconView : grid);
        var columns = 1;
        var rowHeight = 1.0;
        if (icons && FindVisualChild<VirtualizingIconWrapPanel>(iconView) is { } panel)
        {
            columns = panel.ColumnCount;
            var rowCount = Math.Max(1, (target.Count + columns - 1) / columns);
            rowHeight = Math.Max(1.0, panel.ExtentHeight / rowCount);
        }
        var offset = scroll?.VerticalOffset ?? 0;
        var topIndex = (int)(offset / rowHeight) * columns;
        var topItem = offset > 0 && topIndex < target.Count ? target[topIndex] : null;
        var anchor = pane == ActivePane && _listingAnchorIndex >= 0 && _listingAnchorIndex < target.Count
            ? target[_listingAnchorIndex] : null;
        var lead = pane == ActivePane && _listingLeadIndex >= 0 && _listingLeadIndex < target.Count
            ? target[_listingLeadIndex] : null;
        var currentCell = grid.CurrentCell;

        var syncing = _syncingSelection;
        _syncingSelection = true;
        try
        {
            target.ReplaceAll(rows);
            if (currentCell.IsValid && currentCell.Item is FileItem current
                && !ReferenceEquals(grid.CurrentItem, current))
            {
                grid.CurrentCell = currentCell;
            }
            RestoreSearchSelection(grid.SelectedItems, gridSelection);
            RestoreSearchSelection(iconView.SelectedItems, iconSelection);
        }
        finally
        {
            _syncingSelection = syncing;
        }

        if (pane == ActivePane)
        {
            _listingAnchorIndex = anchor is null ? -1 : Array.IndexOf(rows, anchor);
            _listingLeadIndex = lead is null ? -1 : Array.IndexOf(rows, lead);
        }
        if (topItem is not null && scroll is not null)
        {
            var newIndex = Array.IndexOf(rows, topItem);
            if (newIndex >= 0)
            {
                scroll.ScrollToVerticalOffset(newIndex / columns * rowHeight + offset % rowHeight);
            }
        }
        else if (offset == 0)
        {
            scroll?.ScrollToVerticalOffset(0);
        }
    }

    private static void RestoreSearchSelection(System.Collections.IList actual, FileItem[] expected)
    {
        // WPF usually preserves selected references itself on Reset. Avoid
        // clearing and reselecting a potentially large multi-selection then.
        if (actual.Count == expected.Length
            && (expected.Length == 0 || actual.Cast<FileItem>().ToHashSet().SetEquals(expected))) return;
        actual.Clear();
        foreach (var item in expected)
        {
            actual.Add(item);
        }
    }

    private static async IAsyncEnumerable<FileItem[]> EnumerateMatchBatchesAsync(
        SearchOrderSession session,
        string root,
        string query,
        bool showHidden,
        SubfolderSearchProgress progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        // Bounded with backpressure: an unbounded channel let a search that
        // matches hundreds of thousands of entries grow memory without limit
        // while the UI consumed slower than the walker produced.
        var channel = System.Threading.Channels.Channel.CreateBounded<FileItem>(
            new System.Threading.Channels.BoundedChannelOptions(4096)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = System.Threading.Channels.BoundedChannelFullMode.Wait,
            });

        using var producerCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var producerToken = producerCancellation.Token;
        var producer = Task.Run(() =>
        {
            try
            {
                Walk(root, query, showHidden, progress, channel.Writer, producerToken);
                channel.Writer.TryComplete();
            }
            catch (OperationCanceledException) when (producerToken.IsCancellationRequested)
            {
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        });

        try
        {
            var published = 0;
            while (await channel.Reader.WaitToReadAsync(token))
            {
                var capacity = session.SortRequested
                    ? Math.Max(SubfolderSearchBatch, published / 2)
                    : SubfolderSearchBatch;
                var batch = new List<FileItem>(Math.Min(capacity, 4096));
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(SubfolderStatusInterval);

                try
                {
                    do
                    {
                        while (batch.Count < capacity && !deadline.IsCancellationRequested
                            && channel.Reader.TryRead(out var item))
                        {
                            batch.Add(item);
                        }
                    }
                    while (batch.Count < capacity && !deadline.IsCancellationRequested
                        && await channel.Reader.WaitToReadAsync(deadline.Token));
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
                {
                    // Publish a partial batch even when the walker is blocked
                    // in a directory with no matches, or on a slow share.
                }

                if (batch.Count == 0) continue;
                published += batch.Count;
                yield return batch.ToArray();
            }
        }
        finally
        {
            // A consumer that exits early must release a writer waiting on a full channel.
            producerCancellation.Cancel();
            await producer;
        }
    }

    private static void Walk(
        string root,
        string query,
        bool showHidden,
        SubfolderSearchProgress progress,
        System.Threading.Channels.ChannelWriter<FileItem> writer,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        // Single recursive enumeration via .NET's built-in walker. The
        // runtime hands one `FindFirstFile`-backed iterator per directory and
        // surfaces both files and folders together with their attributes
        // already populated — no extra stat per entry, no manual recursion
        // overhead. Critical for SMB / network shares where every round trip
        // is expensive.
        var skipAttrs = FileAttributes.ReparsePoint;
        if (!showHidden)
        {
            skipAttrs |= FileAttributes.Hidden | FileAttributes.System;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = skipAttrs,
            ReturnSpecialDirectories = false,
        };

        DirectoryInfo rootInfo;
        try
        {
            rootInfo = new DirectoryInfo(root);
        }
        catch
        {
            return;
        }

        IEnumerable<FileSystemInfo> enumerator;
        try
        {
            enumerator = rootInfo.EnumerateFileSystemInfos("*", options);
        }
        catch
        {
            return;
        }

        var compareInfo = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        var fileTypes = new Dictionary<string, (string Kind, string Glyph)>(StringComparer.Ordinal);
        const System.Globalization.CompareOptions matchOpts =
            System.Globalization.CompareOptions.IgnoreCase
            | System.Globalization.CompareOptions.IgnoreWidth
            | System.Globalization.CompareOptions.IgnoreKanaType;

        var iterator = enumerator.GetEnumerator();
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                bool moved;
                try
                {
                    moved = iterator.MoveNext();
                }
                catch
                {
                    // A single inaccessible entry threw during enumeration;
                    // bail this directory but keep results found so far.
                    break;
                }
                if (!moved) break;

                var info = iterator.Current;
                // Count every enumerated entry, matching or not: this is the
                // "scanned" figure in the status line.
                Interlocked.Increment(ref progress.Scanned);
                var name = info.Name;
                if (string.IsNullOrEmpty(name)) continue;

                // tfx hides dot-prefixed entries when ShowHidden is off
                // (independent of Windows Hidden attribute).
                if (!showHidden && name.Length > 1 && name[0] == '.') continue;

                if (compareInfo.IndexOf(name, query, matchOpts) < 0) continue;

                // Blocking write (the walker runs on its own Task.Run thread):
                // when the channel is full this waits for the UI to drain it
                // instead of dropping the match like TryWrite would.
                var write = writer.WriteAsync(BuildSearchResult(info, root, fileTypes), token);
                if (!write.IsCompletedSuccessfully)
                {
                    write.AsTask().GetAwaiter().GetResult();
                }
            }
        }
        finally
        {
            iterator.Dispose();
        }
    }

    private static FileItem BuildSearchResult(FileSystemInfo info, string root,
        Dictionary<string, (string Kind, string Glyph)>? fileTypes = null)
    {
        // The enumerated info already carries size/attributes/timestamps, so the
        // row is built without a second stat per match. Realized views request
        // association icons asynchronously, so skip synchronous icon loading.
        var rel = MakeRelative(root, info.FullName);
        // Use the relative path as the visible name so the user can see where
        // each match lives. FullPath is preserved so Open / Reveal continue
        // to work.
        return info is DirectoryInfo directory
            ? FileItem.FromDirectory(directory, loadSmallIcon: false, loadLargeIcon: false, includeOwner: false,
                searchName: rel)
            : FileItem.FromFile((FileInfo)info, loadSmallIcon: false, loadLargeIcon: false, includeOwner: false,
                fileTypes: fileTypes, searchName: rel);
    }

    private static string MakeRelative(string root, string fullPath)
    {
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(fullPath))
        {
            return Path.GetFileName(fullPath);
        }
        var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            var rel = fullPath[normalizedRoot.Length..];
            return rel.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        return fullPath;
    }

    /// <summary>
    /// User-initiated exit from search mode (Esc in the search box or in the
    /// listing): clears the box, stops the walk, and restores the real folder
    /// listing in the pane that held the results.
    /// </summary>
    private void LeaveSubfolderSearch()
    {
        var pane = _subfolderSearchPane;
        Reload(GridOf(pane));
    }

    /// <summary>True when <paramref name="pane"/> is showing subfolder-search results.</summary>
    private bool IsPaneInSearchMode(Pane pane) => _subfolderSearchShown && _subfolderSearchPane == pane;

    // ─── File operations while results are shown ──────────────────────────
    //
    // Rule: an operation that removes or renames result rows keeps the pane
    // in search mode and patches the rows in place (delete, move out, rename);
    // an operation that creates something in the searched folder itself
    // (paste / drop into it, new item, zip, extract) leaves search mode and
    // shows the real listing, since the results view cannot show the new item.

    /// <summary>
    /// After a delete / move, drops result rows whose entry no longer exists at
    /// its recorded path. Only rows at or under <paramref name="affectedPaths"/>
    /// are probed (one stat per candidate), so a large result set is not
    /// re-checked wholesale.
    /// </summary>
    private async void PruneSearchResults(Pane pane, IReadOnlyCollection<string> affectedPaths)
    {
        if (!IsPaneInSearchMode(pane) || affectedPaths.Count == 0 || _searchOrderSession is not { } session)
        {
            return;
        }

        session.PrunePaths.UnionWith(affectedPaths);
        session.Revision++;
        session.PrunePending = true;
        if (session.PruneRead is not null) return;

        using var read = new CancellationTokenSource();
        session.PruneRead = read;
        try
        {
            while (session.PrunePending && ReferenceEquals(_searchOrderSession, session))
            {
                session.PrunePending = false;
                var affected = new SearchPathSet(session.PrunePaths);
                var items = ItemsOf(pane);
                var candidates = items.Where(item => affected.ContainsOrIsAncestorOf(item.FullPath)).ToArray();
                var revision = _fileMutationRevision;
                var token = read.Token;
                var missing = await RunListingReadAsync(pane, () =>
                {
                    var result = new HashSet<FileItem>();
                    foreach (var candidate in candidates)
                    {
                        token.ThrowIfCancellationRequested();
                        try { File.GetAttributes(candidate.FullPath); }
                        catch (FileNotFoundException) { result.Add(candidate); }
                        catch (DirectoryNotFoundException) { result.Add(candidate); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    return result;
                }, token);
                if (!ReferenceEquals(_searchOrderSession, session) || token.IsCancellationRequested) return;
                if (revision != _fileMutationRevision)
                {
                    session.PrunePending = true;
                    continue;
                }

                session.Revision++;
                var removed = 0;
                for (var i = items.Count - 1; i >= 0; i--)
                {
                    if (!missing.Contains(items[i])) continue;
                    items.RemoveAt(i);
                    removed++;
                }
                if (removed > 0)
                {
                    _subfolderSearchMatches = Math.Max(0, _subfolderSearchMatches - removed);
                    UpdateStatus();
                }
            }
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_searchOrderSession, session)) SetStatus(ex.Message);
        }
        finally
        {
            session.PruneRead = null;
        }
    }

    /// <summary>
    /// After an in-place rename of a result row, rebuilds that row — and, for
    /// a renamed folder, every result beneath it — with the new path, keeping
    /// the pane in search mode. Returns the replacement row for the renamed
    /// item (null when the pane is not in search mode).
    /// </summary>
    private FileItem? ReplaceSearchResultAfterRename(Pane pane, FileItem renamed, string newFullPath)
    {
        if (!IsPaneInSearchMode(pane))
        {
            return null;
        }

        var items = ItemsOf(pane);
        if (!items.Contains(renamed))
        {
            return null;
        }
        var session = _searchOrderSession!;
        // Old paths normally fail the existence check. A case-only rename
        // still resolves on Windows, so exclude only the obsolete spelling.
        session.PrunePaths.Add(renamed.FullPath);
        session.CaseOnlyRenamedPaths.Remove(newFullPath);
        if (string.Equals(renamed.FullPath, newFullPath, StringComparison.OrdinalIgnoreCase))
        {
            session.CaseOnlyRenamedPaths.Add(renamed.FullPath);
        }
        session.Revision++;
        var root = _subfolderSearchRoot;
        var oldPath = renamed.FullPath;
        var oldPrefix = oldPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        FileItem? replacement = null;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            string? movedTo = null;
            if (ReferenceEquals(item, renamed) || FsHelpers.SamePath(item.FullPath, oldPath))
            {
                movedTo = newFullPath;
            }
            else if (renamed.IsDirectory && item.FullPath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                movedTo = Path.Combine(newFullPath, item.FullPath[oldPrefix.Length..]);
            }
            if (movedTo is null)
            {
                continue;
            }

            try
            {
                FileSystemInfo info = item.IsDirectory ? new DirectoryInfo(movedTo) : new FileInfo(movedTo);
                var rebuilt = BuildSearchResult(info, root);
                rebuilt.CopyPermissionFrom(item);
                items[i] = rebuilt;
                if (ReferenceEquals(item, renamed))
                {
                    replacement = rebuilt;
                }
            }
            catch
            {
                // Metadata for the new path could not be read (e.g. it vanished
                // right after the rename); leave the stale row rather than
                // dropping it silently.
            }
        }

        if (session.RequestedSort is { } comparer)
        {
            session.OrderDirty = true;
            RequestSearchSort(comparer);
        }
        return replacement;
    }

    /// <summary>
    /// Refreshes both panes after a shell copy / move finished. A pane in
    /// search mode either leaves it (the destination is the searched folder
    /// itself, so the new items must be shown) or prunes rows that moved away.
    /// </summary>
    private void RefreshPanesAfterShellOperation(string[] sources, string? destination)
    {
        foreach (var pane in VisiblePanes)
        {
            if (IsPaneInSearchMode(pane))
            {
                if (destination is not null && FsHelpers.SamePath(destination, _subfolderSearchRoot))
                {
                    LeaveSubfolderSearch();
                }
                else
                {
                    PruneSearchResults(pane, sources);
                }
            }
            else
            {
                _ = ReloadDiffAsync(GridOf(pane));
            }
        }
    }

    /// <summary>
    /// Leaves search mode: stops an in-flight walk and drops the "results
    /// shown" state so the status line returns to the normal folder summary.
    /// </summary>
    private void CancelSubfolderSearch()
    {
        _subfolderSearchCts?.Cancel();
        _searchOrderSession?.PruneRead?.Cancel();
        _searchOrderSession?.PermissionRead?.Cancel();
        _subfolderSearchCts = null;
        _subfolderSearchActive = false;
        _subfolderSearchShown = false;
        _searchOrderSession = null;
        _subfolderSearchProgress = null;
        StopSearchStatusTimer();
    }
}
