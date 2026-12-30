using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace Tfx;

public partial class MainWindow
{
    private const string DimensionsColumnId = "Dimensions";
    private const int DimensionReadBatchSize = 8;
    private const int DimensionCacheCapacity = 4096;

    // One worker across all panes. Keep the gate until an in-progress codec
    // or filesystem read returns, even if navigation has canceled its result.
    private readonly SemaphoreSlim _dimensionReadGate = new(1);
    private readonly Dictionary<Pane, DimensionReadSession> _dimensionReads = new();
    private readonly HashSet<Pane> _dimensionRowSubscriptions = new();
    private readonly HashSet<Pane> _dimensionRefreshQueued = new();
    private readonly Dictionary<ImageDimensionKey, ImageDimensions> _dimensionCache = new();
    private readonly Queue<ImageDimensionKey> _dimensionCacheOrder = new();

    private sealed record DimensionReadSession(
        CancellationTokenSource Cancellation, Dictionary<FileItem, ImageDimensionKey> Pending);

    private bool CanReadDimensions(Pane pane) => !_autoRefreshDisposed && IsPaneVisible(pane)
        && _settings.ViewMode == ViewMode.Details && IsFileColumnVisible(DimensionsColumnId)
        && !IsPaneInSearchMode(pane) && !string.IsNullOrEmpty(PathOf(pane)) && !ArchivePath.Contains(PathOf(pane));

    private bool SortsByDimensions(Pane pane) =>
        _paneSorts.TryGetValue(pane, out var comparer) && comparer.SortsByDimensions;

    private void UpdateDimensionColumnVisibility(bool visible)
    {
        foreach (var pane in AllPanes)
        {
            if (visible)
                RefreshListingDimensions(pane);
            else
            {
                CancelDimensionRead(pane);
                ResetDimensionSort(pane);
            }
        }
    }

    private void CancelDimensionRead(Pane pane)
    {
        if (!_dimensionReads.Remove(pane, out var session)) return;
        session.Cancellation.Cancel();
        foreach (var item in session.Pending.Keys) item.SetDimensionsPending(false);
    }

    private void RefreshListingDimensions(Pane pane, bool resort = false)
    {
        if (!CanReadDimensions(pane) || IsListingLoading(pane))
        {
            CancelDimensionRead(pane);
            return;
        }

        var grid = GridOf(pane);
        if (_dimensionRowSubscriptions.Add(pane))
        {
            grid.LoadingRow += DimensionRows_Changed;
            grid.UnloadingRow += DimensionRows_Changed;
        }

        if (!SortsByDimensions(pane))
        {
            QueueRealizedDimensionRefresh(pane);
            return;
        }

        // Sorting by dimensions needs a result for every candidate, even
        // when some rows are outside the viewport.
        RefreshDimensionRows(pane, grid.Items.OfType<FileItem>(), resort, sort: true);
    }

    private void DimensionRows_Changed(object? sender, DataGridRowEventArgs e)
    {
        if (sender is DataGrid grid) QueueRealizedDimensionRefresh(PaneOf(grid));
    }

    private void QueueRealizedDimensionRefresh(Pane pane)
    {
        if (!CanReadDimensions(pane) || IsListingLoading(pane) || SortsByDimensions(pane)
            || !_dimensionRefreshQueued.Add(pane)) return;

        // Row containers are recycled as the viewport changes. Coalesce
        // their notifications and inspect the resulting layout, not the rows
        // being removed or prepared inside the event.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _dimensionRefreshQueued.Remove(pane);
            if (CanReadDimensions(pane) && !IsListingLoading(pane) && !SortsByDimensions(pane))
                RefreshDimensionRows(pane, RealizedDimensionRows(GridOf(pane)), resort: false, sort: false);
        }));
    }

    private void RefreshDimensionRows(Pane pane, IEnumerable<FileItem> items, bool resort, bool sort)
    {
        var grid = GridOf(pane);
        var pending = new Dictionary<FileItem, ImageDimensionKey>();
        foreach (var item in items)
        {
            if (sort && item.PixelCount != item.DimensionSortPixelCount) resort = true;
            if (item.DimensionsLoaded || !ImageDimensionReader.IsCandidate(item)) continue;
            var key = ImageDimensionKey.FromItem(item);
            if (_dimensionCache.TryGetValue(key, out var cached))
            {
                item.SetDimensions(cached);
                resort = true;
            }
            else
                pending.Add(item, key);
        }

        // Unchanged auto-refreshes must not restart a worker that is already
        // loading exactly these rows. Changed snapshots cancel stale results.
        if (_dimensionReads.TryGetValue(pane, out var current)
            && current.Pending.Count == pending.Count
            && pending.All(pair => current.Pending.TryGetValue(pair.Key, out var key) && key == pair.Value)) return;

        CancelDimensionRead(pane);
        if (pending.Count == 0)
        {
            if (!resort || !_paneSorts.TryGetValue(pane, out var comparer) || !comparer.SortsByDimensions) return;
            if (!IsBusyForRefresh(grid))
            {
                ApplyDimensionSort(pane);
                return;
            }
            // A cached or empty listing can also finish during an edit. Let
            // the session wait for a safe refresh in the same way as a read.
        }

        var session = new DimensionReadSession(new CancellationTokenSource(), pending);
        _dimensionReads[pane] = session;
        foreach (var item in pending.Keys) item.SetDimensionsPending(true);

        KeyValuePair<FileItem, ImageDimensionKey>[] requests;
        if (sort)
        {
            // During a full dimension sort, give realized rows priority.
            var realized = RealizedDimensionRows(grid);
            requests = pending.Where(pair => realized.Contains(pair.Key))
                .Concat(pending.Where(pair => !realized.Contains(pair.Key))).ToArray();
        }
        else
            requests = pending.ToArray();
        _ = ReadListingDimensionsAsync(pane, session, requests);
    }

    private static HashSet<FileItem> RealizedDimensionRows(DataGrid grid)
    {
        var realized = new HashSet<FileItem>();
        if (FindVisualChild<DataGridRowsPresenter>(grid) is not { } presenter) return realized;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(presenter); i++)
        {
            if (VisualTreeHelper.GetChild(presenter, i) is DataGridRow row
                && grid.ItemContainerGenerator.ItemFromContainer(row) is FileItem item) realized.Add(item);
        }
        return realized;
    }

    private async Task ReadListingDimensionsAsync(Pane pane, DimensionReadSession session,
        KeyValuePair<FileItem, ImageDimensionKey>[] requests)
    {
        var token = session.Cancellation.Token;
        try
        {
            foreach (var batch in requests.Chunk(DimensionReadBatchSize))
            {
                await _dimensionReadGate.WaitAsync(token);
                ImageDimensions?[] results;
                try
                {
                    results = await Task.Run(() => batch.Select(pair => ImageDimensionReader.Read(pair.Value, token)).ToArray(), token);
                }
                finally
                {
                    _dimensionReadGate.Release();
                }

                if (token.IsCancellationRequested || !CanReadDimensions(pane)) return;
                for (var i = 0; i < batch.Length; i++)
                {
                    var (item, key) = batch[i];
                    if (key == ImageDimensionKey.FromItem(item))
                    {
                        item.SetDimensions(results[i]);
                        if (results[i] is { } dimensions) CacheDimensions(key, dimensions);
                    }
                    session.Pending.Remove(item);
                }
            }

            // A dimension-sort request keeps the previous view order until
            // every result is known. Avoid refreshing during a drag/edit/menu.
            while (_paneSorts.TryGetValue(pane, out var comparer) && comparer.SortsByDimensions
                   && IsBusyForRefresh(GridOf(pane))) await Task.Delay(150, token);
            token.ThrowIfCancellationRequested();
            ApplyDimensionSort(pane);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_dimensionReads.TryGetValue(pane, out var current) && ReferenceEquals(current, session))
            {
                _dimensionReads.Remove(pane);
                foreach (var item in session.Pending.Keys) item.SetDimensionsPending(false);
            }
            session.Cancellation.Dispose();
        }
    }

    private void CacheDimensions(ImageDimensionKey key, ImageDimensions dimensions)
    {
        if (!_dimensionCache.ContainsKey(key))
        {
            if (_dimensionCache.Count >= DimensionCacheCapacity) _dimensionCache.Remove(_dimensionCacheOrder.Dequeue());
            _dimensionCacheOrder.Enqueue(key);
        }
        _dimensionCache[key] = dimensions;
    }

    private void ApplyDimensionSort(Pane pane)
    {
        if (!CanReadDimensions(pane) || !_paneSorts.TryGetValue(pane, out var comparer) || !comparer.SortsByDimensions
            || CollectionViewSource.GetDefaultView(GridOf(pane).ItemsSource) is not ListCollectionView view) return;

        var syncing = _syncingSelection;
        _syncingSelection = true;
        try
        {
            // Freeze comparison keys until the next completed dimension
            // read. Updating cell text must not reorder an active sort.
            foreach (var item in ItemsOf(pane)) item.CaptureDimensionSortValue();
            if (ReferenceEquals(view.CustomSort, comparer)) view.Refresh();
            else view.CustomSort = comparer;
            if (pane == ActivePane)
            {
                _listingAnchorIndex = -1;
                _listingLeadIndex = -1;
            }
        }
        finally
        {
            _syncingSelection = syncing;
        }
    }

    private void ResetDimensionSort(Pane pane)
    {
        if (!_paneSorts.TryGetValue(pane, out var previous) || !previous.SortsByDimensions) return;
        var grid = GridOf(pane);
        var comparer = new FileItemComparer(nameof(FileItem.Name), ListSortDirection.Ascending);
        _paneSorts[pane] = comparer;
        foreach (var column in grid.Columns) column.SortDirection = column == NameColumnOf(pane) ? ListSortDirection.Ascending : null;

        if (IsPaneInSearchMode(pane)) RequestSearchSort(comparer);
        else if (!_searchOrderedPanes.Contains(pane)
                 && CollectionViewSource.GetDefaultView(grid.ItemsSource) is ListCollectionView view) view.CustomSort = comparer;
    }
}
