using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    // Dispatcher-owned generations distinguish even A → B → A requests.
    private readonly Dictionary<Pane, long> _navigationGenerations = new();
    private readonly Dictionary<Pane, long> _listingGenerations = new();
    private readonly Dictionary<Pane, (string Path, bool PushHistory, string? SelectName)> _pendingNavigation = new();
    private readonly Dictionary<Pane, CancellationTokenSource> _navigationValidations = new();

    private readonly Dictionary<Pane, string> _pendingNavigationPaths = new();
    private readonly SemaphoreSlim[] _listingReadGates =
        Enum.GetValues<Pane>().Select(_ => new SemaphoreSlim(2)).ToArray();
    private readonly CancellationTokenSource?[] _reloadTokens = new CancellationTokenSource?[4];
    private readonly string?[] _pendingSelectionNames = new string?[4];
    private readonly bool[] _pendingRenames = new bool[4];

    private string? PendingNavigationPath(Pane pane) => _pendingNavigationPaths.GetValueOrDefault(pane);

    private void ClearNavigationOwner(Pane pane)
    {
        _navigationGenerations[pane] = _navigationGenerations.GetValueOrDefault(pane) + 1;
        _navigationValidations.Remove(pane);
        _pendingNavigation.Remove(pane);
        var hadPending = _pendingNavigationPaths.Remove(pane);
        CancelCwdSyncForNavigation(pane);
        if (hadPending) UpdatePaneFooter(pane);
        ResumeDeferredRefresh(pane);
    }

    private long InvalidateNavigation(Pane pane)
    {
        if (_navigationValidations.TryGetValue(pane, out var previous))
        {
            // A superseded swap must detach both owners even if its worker is blocked.
            foreach (var owner in _navigationValidations
                         .Where(pair => ReferenceEquals(pair.Value, previous)).Select(pair => pair.Key).ToArray())
                ClearNavigationOwner(owner);
            previous.Cancel();
        }
        else
        {
            ClearNavigationOwner(pane);
        }
        return _navigationGenerations[pane];
    }

    private bool IsCurrentNavigation(Pane pane, long generation) =>
        _navigationGenerations.GetValueOrDefault(pane) == generation;

    private long BeginNavigationValidation(Pane pane, CancellationTokenSource validation, string path)
    {
        var generation = InvalidateNavigation(pane);
        _navigationValidations[pane] = validation;
        _pendingNavigationPaths[pane] = path;
        CancelDirectoryRefresh(pane);
        UpdatePaneFooter(pane);
        return generation;
    }

    private void FinishNavigationValidation(Pane pane, long generation)
    {
        if (IsCurrentNavigation(pane, generation))
        {
            _navigationValidations.Remove(pane);
            _pendingNavigation.Remove(pane);
            _pendingNavigationPaths.Remove(pane);
            UpdatePaneFooter(pane);
            ResumeDeferredRefresh(pane);
        }
    }

    private DirectoryLoadOptions ListingOptions()
    {
        var includePermission = IsPermissionColumnVisible();
        return new(ShowHidden, LoadSmallIcons: false, LoadLargeIcons: false, IsFileColumnVisible("Owner"),
            IncludePermission: includePermission, WindowsAcl: includePermission && _config.WindowsAclEnabled);
    }

    private bool IsPermissionColumnVisible() => IsFileColumnVisible("Attribute") || IsFileColumnVisible("Permission");

    // Hold the permit until synchronous I/O really exits. Cancellation can
    // remove queued work but cannot interrupt every filesystem operation.
    private async Task<T> RunListingReadAsync<T>(Pane pane, Func<T> read, CancellationToken token)
    {
        var gate = _listingReadGates[(int)pane];
        await gate.WaitAsync(token);
        try
        {
            return await Task.Run(read, token);
        }
        finally
        {
            gate.Release();
        }
    }

    private long _fileMutationRevision;

    private sealed record StagedListing(List<FileItem> Items, int HiddenCount,
        DirectoryLoadOptions Options, long MutationRevision);

    private bool IsCurrentListing(StagedListing listing) =>
        listing.Options == ListingOptions() && listing.MutationRevision == _fileMutationRevision;

    private async Task<StagedListing?> StageNavigationAsync(Pane pane, string path,
        CancellationToken token, Func<bool> isCurrent)
    {
        try
        {
            while (!token.IsCancellationRequested && isCurrent())
            {
                var options = ListingOptions();
                var revision = _fileMutationRevision;
                var (items, hiddenCount) = await RunListingReadAsync(pane,
                    () => DirectoryLoader.Load(path, options, token), token);
                if (token.IsCancellationRequested || !isCurrent()) return null;
                var result = new StagedListing(items, hiddenCount, options, revision);
                if (IsCurrentListing(result)) return result;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && isCurrent())
            {
                SetStatus(ex is DirectoryNotFoundException or FileNotFoundException
                    ? Loc.F("Folder not found: {0}", path) : ex.Message);
            }
        }
        return null;
    }

    private void Navigate(DataGrid grid, string path, bool pushHistory, string? selectName = "..")
    {
        var pane = PaneOf(grid);
        // Sidebar selection and mouse-up can both request the same folder.
        if (_pendingNavigation.TryGetValue(pane, out var pending)
            && string.Equals(pending.Path, path, StringComparison.Ordinal)
            && pending.PushHistory == pushHistory && pending.SelectName == selectName)
        {
            return;
        }
        _ = NavigateAsync(grid, path, pushHistory, selectName);
    }

    private async Task<bool> NavigateAsync(DataGrid grid, string path, bool pushHistory,
        string? selectName = "..", Action<PaneTab, string>? updateHistory = null, bool reloadSamePath = true,
        Func<bool>? isStillCurrent = null, bool fromFolderTree = false)
    {
        var pane = PaneOf(grid);
        using var validation = new CancellationTokenSource();
        var generation = BeginNavigationValidation(pane, validation, path);
        if (updateHistory is null && isStillCurrent is null && reloadSamePath)
        {
            _pendingNavigation[pane] = (path, pushHistory, selectName);
        }
        var tab = ActiveTab(pane);
        var current = GetCurrentPath(grid);
        bool IsCurrent() => !validation.IsCancellationRequested && IsCurrentNavigation(pane, generation)
            && ReferenceEquals(tab, ActiveTab(pane)) && (isStillCurrent?.Invoke() ?? true);
        StagedListing? staged;
        try
        {
            do
            {
                staged = await StageNavigationAsync(pane, path, validation.Token, IsCurrent);
            }
            while (IsCurrent() && staged is not null && !IsCurrentListing(staged));
        }
        finally
        {
            FinishNavigationValidation(pane, generation);
        }
        if (staged is null || !IsCurrent() || !IsCurrentListing(staged))
        {
            if (IsCurrent() && pane == ActivePane)
            {
                SyncPinnedSelectionToActivePane();
                SyncDiskSelectionToActivePane();
            }
            return false;
        }

        if (!reloadSamePath && string.Equals(current, path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A terminal instance request or an already pending navigation can
        // finish after the editor has opened. Keep the edit pinned until the
        // user has decided how to close it, before changing navigation history.
        if (!TryCloseEditorForPane(pane) || !IsCurrent() || !IsCurrentListing(staged))
        {
            return false;
        }

        // The old path was committed earlier. Revalidating it could stall a
        // move away from an offline share; validate when the user goes back.
        if (pushHistory && !string.Equals(current, path, StringComparison.OrdinalIgnoreCase))
        {
            tab.Back.Add(current);
            tab.Forward.Clear();
        }
        updateHistory?.Invoke(tab, current);
        CommitNavigation(grid, path, selectName, fromFolderTree, staged);
        return true;
    }

    // Startup already validates its paths before seeding tabs.
    private void CommitNavigation(DataGrid grid, string path, string? selectName = "..", bool fromFolderTree = false,
        StagedListing? staged = null)
    {
        var pane = PaneOf(grid);
        InvalidateNavigation(pane);
        InvalidateListing(pane);
        var pathChanged = !string.Equals(PathOf(pane), path, StringComparison.OrdinalIgnoreCase);
        if (pane == ActivePane)
        {
            ResetTypeAhead();
            CloseQuickPreview();
            if (!fromFolderTree && !pathChanged)
            {
                ResumeListingPreview();
            }
        }
        var tab = ActiveTab(pane);
        tab.Path = path;
        SetPathOf(pane, path);
        if (pathChanged || staged is not null)
        {
            tab.SelectedName = selectName;
            SetPendingRename(pane, false);
            ClearListing(pane, preserveTreePreview: fromFolderTree);
        }
        RebuildTabStrip(pane);

        if (staged is null)
        {
            Reload(grid, selectName);
        }
        else
        {
            SetPendingSelectionName(pane, selectName);
            ApplyLoadedListing(grid, pane, path, staged.Items, staged.HiddenCount);
        }
        UpdatePathText();
        if (grid == _activeGrid)
        {
            QueueFolderTreeSyncToActivePane();
            SyncPinnedSelectionToActivePane();
            SyncDiskSelectionToActivePane();
        }
        UpdateWatcherForPane(pane);
        RefreshGitStatusForPane(pane);
        SaveSettings();
    }

    // A committed path/tab change must not leave the previous rows actionable.
    // Same-folder reloads can keep their rows while refreshing the metadata.
    private void ClearListing(Pane pane, bool preserveTreePreview = false)
    {
        if (IsPaneInSearchMode(pane))
        {
            CancelSubfolderSearch();
            SearchBox.Text = "";
        }
        var grid = GridOf(pane);
        var iconView = IconViewOf(pane);
        var items = ItemsOf(pane);
        var syncing = _syncingSelection;
        _syncingSelection = true;
        try
        {
            if (_pendingFileDragItem is { } dragging && items.Contains(dragging))
            {
                ClearPendingFileDrag();
            }
            if (_isRubberBandSelecting && (_rubberBandGrid == grid || _rubberBandListBox == iconView))
            {
                FinishRubberBandSelection();
            }
            if (grid.ContextMenu is { IsOpen: true } gridMenu)
            {
                gridMenu.IsOpen = false;
            }
            if (iconView.ContextMenu is { IsOpen: true } iconMenu)
            {
                iconMenu.IsOpen = false;
            }
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
            grid.IsReadOnly = true;
            grid.SelectedItems.Clear();
            iconView.SelectedItems.Clear();
            items.Clear();
            RestoreListingSort(pane);
        }
        finally
        {
            _syncingSelection = syncing;
        }
        _hiddenCounts.Remove(pane);
        if (pane == ActivePane)
        {
            _listingAnchorIndex = -1;
            _listingLeadIndex = -1;
            if (!preserveTreePreview || _treePreviewPath is null)
            {
                SchedulePreviewUpdate(Array.Empty<FileItem>());
            }
        }
        UpdateStatus();
    }

    private async void Reload(DataGrid grid, string? selectName = null)
    {
        var pane = PaneOf(grid);
        var path = GetCurrentPath(grid);
        InvalidateListing(pane);
        var generation = ListingGeneration(pane);
        // A full reload replaces search results with the real listing, so the
        // pane leaves search mode (status summary, search box) at the same time.
        if (_subfolderSearchShown && pane == _subfolderSearchPane)
        {
            ClearListing(pane, preserveTreePreview: _treePreviewPath is not null);
        }
        // A same-folder refresh keeps its rows. Navigation and tab switching
        // clear their old rows when committing the new path.
        var tab = ActiveTab(pane);
        // Association icons are requested asynchronously by realized views,
        // so skip synchronous icon loading during enumeration.
        var options = ListingOptions();
        SetPendingSelectionName(pane, selectName);
        // Capture the token here: the lambda below reads it on the thread pool,
        // by which time a rapid re-navigation may have disposed the source
        // (cts.Token would then throw ObjectDisposedException).
        var cts = new CancellationTokenSource();
        SetReloadToken(pane, cts);
        var token = cts.Token;

        try
        {
            var (items, hiddenCount) = await RunListingReadAsync(pane, () => DirectoryLoader.Load(path, options, token), token);
            if (token.IsCancellationRequested || ListingGeneration(pane) != generation
                || !ReferenceEquals(tab, ActiveTab(pane)) || options != ListingOptions()
                || !string.Equals(GetCurrentPath(grid), path, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ApplyLoadedListing(grid, pane, path, items, hiddenCount);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (ListingGeneration(pane) == generation)
            {
                SetStatus(ex.Message);
            }
        }
        finally
        {
            if (ListingGeneration(pane) == generation)
            {
                SetReloadToken(pane, null);
                // Resume dimension reads for the current rows, including
                // the retained listing if this reload failed or was canceled.
                RefreshListingDimensions(pane, resort: true);
                ResumeDeferredRefresh(pane);
            }
            cts.Dispose();
        }
    }

    private void ApplyLoadedListing(DataGrid grid, Pane pane, string path, List<FileItem> items, int hiddenCount)
    {
        CancelDimensionRead(pane);
        if (ArchivePath.Contains(path)) ResetDimensionSort(pane);
        var target = ItemsOf(pane);
        // Single Reset swap: with a column sort active, per-item Add would
        // sorted-insert into the ListCollectionView (O(n²) for the folder)
        // and invalidate the view once per row.
        _hiddenCounts[pane] = (path, hiddenCount);
        var syncing = _syncingSelection;
        _syncingSelection = syncing || pane != ActivePane || _treePreviewPath is not null;
        try
        {
            target.ReplaceAll(items);
            RestoreListingSort(pane);
        }
        finally
        {
            _syncingSelection = syncing;
        }

        ApplyPendingSelection(grid, pane);
        RefreshListingDimensions(pane, resort: true);
        ApplyGitBadges(pane);
        // Keep the FOLDERS tree's realized node in sync with the fresh
        // listing (folders created / renamed / deleted since last load).
        SyncTreeNodeToListing(path, items);
        // Refresh the pinned-list highlight so it matches the freshly
        // loaded folder (or clears if the path no longer corresponds to
        // any pinned entry). Without this the pinned list stays stuck on
        // the last-clicked entry, making re-click a no-op.
        if (PaneOf(grid) == ActivePane)
        {
            SyncPinnedSelectionToActivePane();
            SyncDiskSelectionToActivePane();
        }

        // First successful reload of the left pane after startup: force
        // focus onto the ".." row (or the first entry at a drive root)
        // so the user can immediately use Up / Down. This is the reliable
        // event-driven path; the Loaded handler in MainWindow.xaml.cs is
        // a belt-and-braces backup.
        if (!_initialLeftFocusDone && grid == LeftGrid && grid.Items.Count > 0)
        {
            _initialLeftFocusDone = true;
            if (grid.SelectedItem is null && (pane != ActivePane || _treePreviewPath is null))
            {
                SetPendingSelectionName(pane, ((FileItem)grid.Items[0]).Name);
                ApplyPendingSelection(grid, pane);
            }
            if (pane == ActivePane && !IsFocusInTerminal() && _treePreviewPath is null)
            {
                FocusPane(Pane.Left);
            }
        }

        UpdateStatus();
    }

    private long ListingGeneration(Pane pane) => _listingGenerations.GetValueOrDefault(pane);

    private CancellationTokenSource? ReloadToken(Pane pane) =>
        _reloadTokens[(int)pane];

    private bool IsListingLoading(Pane pane) => ReloadToken(pane) is not null;

    private void InvalidateListing(Pane pane)
    {
        _listingGenerations[pane] = ListingGeneration(pane) + 1;
        CancelDimensionRead(pane);
        CancelDirectoryRefresh(pane);
        var previous = ReloadToken(pane);
        SetReloadToken(pane, null);
        previous?.Cancel();
    }

    private void SetReloadToken(Pane pane, CancellationTokenSource? token) =>
        _reloadTokens[(int)pane] = token;

    private bool IsFileColumnVisible(string id) =>
        _settings.VisibleFileColumns.Any(column => string.Equals(column, id, StringComparison.OrdinalIgnoreCase));

    private void SetPendingSelectionName(Pane pane, string? name) =>
        _pendingSelectionNames[(int)pane] = name;

    private string? TakePendingSelectionName(Pane pane)
    {
        var value = _pendingSelectionNames[(int)pane];
        _pendingSelectionNames[(int)pane] = null;
        return value;
    }

    private void ApplyPendingSelection(DataGrid grid, Pane pane)
    {
        var name = TakePendingSelectionName(pane);
        if (string.IsNullOrWhiteSpace(name))
        {
            TakePendingRename(pane);
            return;
        }

        var source = ItemsOf(pane);
        var item = source.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (item is null)
        {
            TakePendingRename(pane);
            return;
        }

        var iconView = IconViewOf(pane);
        _syncingSelection = true;
        try
        {
            grid.SelectedItems.Clear();
            grid.SelectedItem = item;
            grid.ScrollIntoView(item);

            iconView.SelectedItems.Clear();
            iconView.SelectedItem = item;
            iconView.ScrollIntoView(item);
        }
        finally
        {
            _syncingSelection = false;
        }

        var renaming = TakePendingRename(pane);
        if (grid == _activeGrid)
        {
            if (renaming)
            {
                // Explorer-style new item: go straight to inline rename. The normal
                // focus-retry queue is intentionally skipped here — it refocuses the
                // cell/row at ContextIdle/ApplicationIdle right after BeginEdit and
                // would drop us back out of edit mode.
                Dispatcher.BeginInvoke(() => BeginRenameNewItem(grid, item, 0), DispatcherPriority.Background);
            }
            else
            {
                // The rows restored after loading are a programmatic selection.
                // A newer, explicit tree selection still owns the preview.
                if (_treePreviewPath is not null)
                {
                    return;
                }
                if (!IsFocusInTerminal())
                {
                    FocusSelectedListingItem(grid, iconView, item);
                }
                SchedulePreviewUpdate(item);
            }
        }
    }

    /// <summary>
    /// Selects the row, makes its name cell current, and enters inline edit mode.
    /// Retries at Background priority until the row container is realized and
    /// <see cref="DataGrid.BeginEdit()"/> succeeds (virtualized rows are not
    /// generated until a layout pass after the items are added).
    /// </summary>
    private void BeginRenameNewItem(DataGrid grid, FileItem item, int attempt)
    {
        if (!grid.Items.Contains(item) || EditorOwnsPane(PaneOf(grid))) return;
        var nameColumn = NameColumnOf(PaneOf(grid));

        grid.IsReadOnly = false;
        grid.SelectedItem = item;
        grid.ScrollIntoView(item);
        grid.UpdateLayout();

        var realized = grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow;
        if (realized)
        {
            grid.CurrentCell = new DataGridCellInfo(item, nameColumn);
            grid.Focus();
            if (grid.BeginEdit())
            {
                return;
            }
        }

        // A failed BeginEdit does not raise CellEditEnding. Release the
        // editing guard before retrying, including on the final attempt.
        grid.IsReadOnly = true;
        if (attempt < 8)
        {
            Dispatcher.BeginInvoke(() => BeginRenameNewItem(grid, item, attempt + 1), DispatcherPriority.Background);
        }
    }

    private void SetPendingRename(Pane pane, bool value) =>
        _pendingRenames[(int)pane] = value;

    private bool TakePendingRename(Pane pane)
    {
        var value = _pendingRenames[(int)pane];
        _pendingRenames[(int)pane] = false;
        return value;
    }

    private void FocusSelectedListingItem(DataGrid grid, ListBox iconView, FileItem item)
    {
        if (EditorOwnsPane(PaneOf(grid))) return;
        var listing = _settings.ViewMode == ViewMode.Icons ? (Control)iconView : grid;
        listing.Focus();

        QueueSelectedListingItemFocus(grid, iconView, item, DispatcherPriority.Input);
        QueueSelectedListingItemFocus(grid, iconView, item, DispatcherPriority.ContextIdle);
        QueueSelectedListingItemFocus(grid, iconView, item, DispatcherPriority.ApplicationIdle);
    }

    private void QueueSelectedListingItemFocus(DataGrid grid, ListBox iconView, FileItem item, DispatcherPriority priority)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // A retry must not reclaim focus after the user enters the terminal
            // or moves to a different listing item.
            if (!IsFocusInTerminal() && IsFocusInActiveListing()
                && ReferenceEquals(ActiveListingSelectedItem(), item))
            {
                FocusSelectedListingItemNow(grid, iconView, item);
            }
        }, priority);
    }

    private void FocusSelectedListingItemNow(DataGrid grid, ListBox iconView, FileItem item)
    {
        if (grid != _activeGrid || EditorOwnsPane(PaneOf(grid)))
        {
            return;
        }

        if (_settings.ViewMode == ViewMode.Icons)
        {
            iconView.UpdateLayout();
            if (iconView.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem listBoxItem)
            {
                FocusElement(listBoxItem);
                return;
            }

            FocusElement(iconView);
            return;
        }

        grid.UpdateLayout();
        if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row)
        {
            if (FocusCurrentFileCell(grid, row, item))
            {
                return;
            }

            FocusElement(row);
            return;
        }

        FocusElement(grid);
    }

    private bool FocusCurrentFileCell(DataGrid grid, DataGridRow row, FileItem item)
    {
        var column = grid.CurrentCell.Column;
        if (column is null || column.Visibility != Visibility.Visible)
        {
            return false;
        }

        row.ApplyTemplate();

        var presenter = FindVisualChild<DataGridCellsPresenter>(row);
        if (presenter is null)
        {
            grid.UpdateLayout();
            presenter = FindVisualChild<DataGridCellsPresenter>(row);
        }

        if (presenter?.ItemContainerGenerator.ContainerFromIndex(grid.Columns.IndexOf(column)) is not DataGridCell cell)
        {
            return false;
        }

        grid.CurrentCell = new DataGridCellInfo(item, column);
        cell.IsSelected = true;
        FocusElement(cell);
        return Keyboard.FocusedElement == cell;
    }

    private void FocusActiveListing()
    {
        if (TryFocusEditor(ActivePane)) return;
        var iconView = IconViewOf(ActivePane);
        var selected = _settings.ViewMode == ViewMode.Icons
            ? iconView.SelectedItem as FileItem
            : _activeGrid.SelectedItem as FileItem;
        if (selected is not null)
        {
            FocusSelectedListingItemNow(_activeGrid, iconView, selected);
            return;
        }

        FocusElement(_settings.ViewMode == ViewMode.Icons ? iconView : _activeGrid);
    }

    // Range-selection state for Shift+Up/Down/PageUp/PageDown in the listing.
    // _anchor is the fixed end of the range; _lead is the moving (focused) end.
    private int _listingAnchorIndex = -1;
    private int _listingLeadIndex = -1;

    /// <summary>The smallest active-listing index among the given items (0 if none).</summary>
    private int FirstSelectedListingIndex(IReadOnlyList<FileItem> selection)
    {
        var items = _settings.ViewMode == ViewMode.Icons ? IconViewOf(ActivePane).Items : _activeGrid.Items;
        if (selection.Count == 0) return 0;
        if (selection.Count == 1) return Math.Max(0, items.IndexOf(selection[0]));

        // Walk the sorted, filtered view once even for Select All.
        var selected = new HashSet<FileItem>(selection);
        var index = 0;
        foreach (var item in items)
        {
            if (item is FileItem row && selected.Contains(row)) return index;
            index++;
        }
        return 0;
    }

    private void SelectAndFocusActiveIndex(int index)
    {
        var iconView = IconViewOf(ActivePane);
        var items = _settings.ViewMode == ViewMode.Icons ? iconView.Items : _activeGrid.Items;
        if (items.Count == 0)
        {
            FocusActiveListing();
            return;
        }

        var i = Math.Clamp(index, 0, items.Count - 1);
        if (items[i] is not FileItem item)
        {
            FocusActiveListing();
            return;
        }

        _syncingSelection = true;
        try
        {
            _activeGrid.SelectedItems.Clear();
            _activeGrid.SelectedItem = item;
            _activeGrid.ScrollIntoView(item);

            iconView.SelectedItems.Clear();
            iconView.SelectedItem = item;
            iconView.ScrollIntoView(item);
        }
        finally
        {
            _syncingSelection = false;
        }

        FocusSelectedListingItemNow(_activeGrid, iconView, item);
    }

    private void MoveActiveListingSelection(Key key, bool extend = false)
    {
        var iconView = IconViewOf(ActivePane);
        var items = _settings.ViewMode == ViewMode.Icons ? iconView.Items : _activeGrid.Items;
        if (items.Count == 0)
        {
            FocusActiveListing();
            return;
        }

        var lastIndex = items.Count - 1;
        var current = _settings.ViewMode == ViewMode.Icons
            ? iconView.SelectedItem
            : _activeGrid.SelectedItem;
        var currentIndex = current is null ? -1 : items.IndexOf(current);

        // Re-anchor when the selection moved outside keyboard navigation (e.g. a
        // mouse click), so a following Shift+arrow extends from the new spot.
        if (_listingLeadIndex != currentIndex)
        {
            _listingAnchorIndex = currentIndex;
            _listingLeadIndex = currentIndex;
        }

        var leadIndex = _listingLeadIndex;

        int nextIndex;
        if (leadIndex < 0)
        {
            // No selection (e.g. just after a rename or focus loss): land on the
            // first item (the ".." parent row when one exists).
            nextIndex = 0;
        }
        else if (!extend && key == Key.Up && leadIndex == 0)
        {
            // ".." + Up wraps to the bottom of the listing (single-select only).
            nextIndex = lastIndex;
        }
        else if (!extend && key == Key.Down && leadIndex == lastIndex)
        {
            // Last entry + Down wraps to ".." (single-select only).
            nextIndex = 0;
        }
        else
        {
            // Icon mode lays items out in a grid: Up/Down move a whole row
            // (± the current column count), Left/Right move within the row.
            // Details mode is a single column, so the same math degrades to
            // ±1 per Up/Down.
            var columns = 1;
            var rowsPerPage = 10;
            if (_settings.ViewMode == ViewMode.Icons
                && FindVisualChild<VirtualizingIconWrapPanel>(iconView) is { } panel)
            {
                columns = Math.Max(1, panel.ColumnCount);
                rowsPerPage = Math.Max(1, panel.RowsPerViewport);
            }

            var step = key switch
            {
                Key.Left => -1,
                Key.Right => 1,
                Key.Up => -columns,
                Key.PageUp => columns == 1 ? -10 : -columns * rowsPerPage,
                Key.PageDown => columns == 1 ? 10 : columns * rowsPerPage,
                _ => columns, // Down
            };
            nextIndex = Math.Clamp(leadIndex + step, 0, lastIndex);
        }

        if (items[nextIndex] is not FileItem item)
        {
            FocusActiveListing();
            return;
        }

        var extending = extend && _listingAnchorIndex >= 0 && _listingAnchorIndex <= lastIndex;

        _syncingSelection = true;
        try
        {
            if (extending)
            {
                SelectListingRange(items, iconView, _listingAnchorIndex, nextIndex, item);
            }
            else
            {
                _listingAnchorIndex = nextIndex;
                _activeGrid.SelectedItems.Clear();
                _activeGrid.SelectedItem = item;
                _activeGrid.ScrollIntoView(item);

                iconView.SelectedItems.Clear();
                iconView.SelectedItem = item;
                iconView.ScrollIntoView(item);
            }
            _listingLeadIndex = nextIndex;
        }
        finally
        {
            _syncingSelection = false;
        }

        if (extending)
        {
            // Do NOT focus the lead cell/row here: focusing a cell makes the
            // DataGrid/ListBox collapse the Extended selection back to that single
            // row. Focus is already inside the listing, so subsequent Shift+arrow
            // keys keep working via the tracked anchor/lead indices.
            SchedulePreviewUpdate(SelectedItems(_activeGrid));
        }
        else
        {
            FocusSelectedListingItemNow(_activeGrid, iconView, item);
            SchedulePreviewUpdate(item);
        }
        UpdateStatus();
    }

    /// <summary>Selects the inclusive range [anchor, lead] in both listing views.</summary>
    private void SelectListingRange(ItemCollection items, ListBox iconView, int anchor, int lead, FileItem leadItem)
    {
        var lo = Math.Min(anchor, lead);
        var hi = Math.Max(anchor, lead);
        var range = new List<FileItem>();
        for (var i = lo; i <= hi; i++)
        {
            if (items[i] is FileItem fi)
            {
                range.Add(fi);
            }
        }

        // Set SelectedItem FIRST: the Selector.SelectedItem setter collapses the
        // selection to that single item, so it must run before adding the rest of
        // the range (doing it last would wipe the range). leadItem stays the
        // primary/current item, which keeps the anchor/lead bookkeeping correct.
        _activeGrid.SelectedItem = leadItem;
        foreach (var fi in range)
        {
            if (!ReferenceEquals(fi, leadItem))
            {
                _activeGrid.SelectedItems.Add(fi);
            }
        }
        _activeGrid.ScrollIntoView(leadItem);

        iconView.SelectedItem = leadItem;
        foreach (var fi in range)
        {
            if (!ReferenceEquals(fi, leadItem))
            {
                iconView.SelectedItems.Add(fi);
            }
        }
        iconView.ScrollIntoView(leadItem);
    }

    private static void FocusElement(IInputElement element)
    {
        if (element is Control control)
        {
            control.Focus();
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(control), control);
        }

        Keyboard.Focus(element);
    }

    private void NavigateParent()
    {
        var current = GetCurrentPath(_activeGrid);
        if (ArchivePath.TryParse(current, out var archive, out var inner))
        {
            var parent = ArchivePath.GetParent(current);
            if (string.IsNullOrEmpty(parent))
            {
                return;
            }
            var selectName = string.IsNullOrEmpty(inner)
                ? Path.GetFileName(archive)
                : (inner.TrimEnd('/').Split('/').LastOrDefault() ?? "");
            Navigate(_activeGrid, parent, true, selectName);
            return;
        }

        var parentDir = Directory.GetParent(current);
        if (parentDir is not null)
        {
            Navigate(_activeGrid, parentDir.FullName, true, Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        }
    }

    private void NavigateBack()
    {
        var tab = ActiveTab(ActivePane);
        if (tab.Back.Count == 0)
        {
            return;
        }

        var path = tab.Back[^1];
        _ = NavigateAsync(_activeGrid, path, false, updateHistory: (active, current) =>
        {
            active.Back.RemoveAt(active.Back.Count - 1);
            active.Forward.Add(current);
        });
    }

    private void NavigateForward()
    {
        var tab = ActiveTab(ActivePane);
        if (tab.Forward.Count == 0)
        {
            return;
        }

        var path = tab.Forward[^1];
        _ = NavigateAsync(_activeGrid, path, false, updateHistory: (active, current) =>
        {
            active.Forward.RemoveAt(active.Forward.Count - 1);
            active.Back.Add(current);
        });
    }

    private void Back_Click(object sender, RoutedEventArgs e) => NavigateBack();

    private void Forward_Click(object sender, RoutedEventArgs e) => NavigateForward();

    private void Parent_Click(object sender, RoutedEventArgs e) => NavigateParent();

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        foreach (var pane in VisiblePanes) Reload(GridOf(pane));
    }
}
