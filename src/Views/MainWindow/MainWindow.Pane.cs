using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Tfx;

internal enum Pane
{
    Left,
    Right,
    BottomLeft,
    BottomRight
}

public partial class MainWindow
{
    private static readonly Pane[] AllPanes = [Pane.Left, Pane.Right, Pane.BottomLeft, Pane.BottomRight];
    private IEnumerable<Pane> VisiblePanes => AllPanes.Where(IsPaneVisible);
    private bool IsPaneVisible(Pane pane) => BorderOf(pane).Visibility == Visibility.Visible;
    private Pane PaneOf(DataGrid grid) => AllPanes.First(pane => GridOf(pane) == grid);

    private DataGrid GridOf(Pane pane) => pane switch
    {
        Pane.Left => LeftGrid, Pane.Right => RightGrid,
        Pane.BottomLeft => BottomLeftGrid, Pane.BottomRight => BottomRightGrid,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private ListBox IconViewOf(Pane pane) => pane switch
    {
        Pane.Left => LeftIconView, Pane.Right => RightIconView,
        Pane.BottomLeft => BottomLeftIconView, Pane.BottomRight => BottomRightIconView,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private Border BorderOf(Pane pane) => pane switch
    {
        Pane.Left => LeftPaneBorder, Pane.Right => RightPaneBorder,
        Pane.BottomLeft => BottomLeftPaneBorder, Pane.BottomRight => BottomRightPaneBorder,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private BulkObservableCollection<FileItem> ItemsOf(Pane pane) => pane switch
    {
        Pane.Left => LeftItems, Pane.Right => RightItems,
        Pane.BottomLeft => BottomLeftItems, Pane.BottomRight => BottomRightItems,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private string PathOf(Pane pane) => pane switch
    {
        Pane.Left => _leftPath, Pane.Right => _rightPath,
        Pane.BottomLeft => _bottomLeftPath, Pane.BottomRight => _bottomRightPath,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private void SetPathOf(Pane pane, string value)
    {
        switch (pane)
        {
            case Pane.Left: _leftPath = value; break;
            case Pane.Right: _rightPath = value; break;
            case Pane.BottomLeft: _bottomLeftPath = value; break;
            case Pane.BottomRight: _bottomRightPath = value; break;
        }
    }

    private Pane ActivePane => PaneOf(_activeGrid);

    private void Grid_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is DataGrid grid)
        {
            UpdateActivePane(grid);
            if (!_syncingSelection)
            {
                ResumeListingPreview();
            }
        }
    }

    private void UpdateActivePane(DataGrid grid)
    {
        var paneChanged = _activeGrid != grid;
        _activeGrid = grid;
        if (paneChanged)
        {
            EndCwdSync();
            ResetTypeAhead();
            _listingAnchorIndex = -1;
            _listingLeadIndex = -1;
        }
        foreach (var pane in AllPanes)
            BorderOf(pane).Background = grid == GridOf(pane) ? _activeBrush : _inactiveBrush;
        UpdatePaneBorderColors();
        if (paneChanged && IsQuickPreviewOpen)
        {
            // The panel shows the previous pane's item; commands now target the
            // new active pane, so close it rather than let the two disagree.
            CloseQuickPreview();
        }
        UpdatePathText();
        QueueFolderTreeSyncToActivePane();
        UpdateGitBranchText();
        SyncPinnedSelectionToActivePane();
        SyncDiskSelectionToActivePane();
        if (paneChanged)
        {
            SchedulePreviewUpdate(ActiveSelectedItems());
            UpdateStatus();
        }
    }

    private void UpdatePaneLayout()
    {
        var thickness = _config.PaneBorderThickness;
        var sidebarVisible = SidebarBorder.Visibility == Visibility.Visible;
        var splitVisible = RightPaneBorder.Visibility == Visibility.Visible;
        var previewVisible = PreviewHost.Visibility == Visibility.Visible;
        var terminalVisible = TerminalHost.Visibility == Visibility.Visible;

        UpdatePaneBorderColors();

        var horizontalVisible = IsPaneVisible(Pane.BottomLeft);
        foreach (var pane in AllPanes)
        {
            var left = pane is Pane.Left or Pane.BottomLeft;
            var top = pane is Pane.Left or Pane.Right;
            BorderOf(pane).BorderThickness = horizontalVisible
                ? new Thickness(thickness)
                : new Thickness(left && !sidebarVisible ? thickness : 0, top ? thickness : 0,
                    (left && splitVisible) || previewVisible ? 0 : thickness, thickness);
        }
        HorizontalSplitterRow.Height = new GridLength(horizontalVisible ? thickness : 0);
        HorizontalPaneSplitter.Visibility = horizontalVisible ? Visibility.Visible : Visibility.Collapsed;
        HorizontalPaneSplitter.Height = Math.Max(8, thickness);
        var extraHeight = (HorizontalPaneSplitter.Height - thickness) / 2;
        HorizontalPaneSplitter.Margin = new Thickness(0, -extraHeight, 0, -extraHeight);
        SidebarBorder.BorderThickness = new Thickness(0, 0, 0, terminalVisible ? thickness : 0);
        PreviewHost.BorderThickness = new Thickness(0, thickness, thickness, thickness);

        // Leave only the visible line in the layout. The transparent splitters
        // extend over the adjacent pane edges, preserving a wider drag target.
        var previousOuterWidth = SidebarSplitterColumn.Width.Value + PreviewSplitterColumn.Width.Value;
        SetVerticalDivider(SidebarSplitterColumn, SidebarSplitter, sidebarVisible, thickness);
        SetVerticalDivider(PaneSplitterColumn, FilePaneSplitter, splitVisible, thickness);
        SetVerticalDivider(PreviewSplitterColumn, PreviewSplitter, previewVisible, thickness, extendLeft: true);
        if (SidebarSplitterColumn.Width.Value + PreviewSplitterColumn.Width.Value > previousOuterWidth)
        {
            ClampPreviewWidth();
        }

        // The upper panes' bottom borders form the terminal divider, so its
        // splitter owns only a hit target in the zero-height row between them.
        var terminalDragTop = Math.Max(4, thickness);
        const double terminalDragBottom = 4;
        TerminalSplitter.Height = terminalDragTop + terminalDragBottom;
        TerminalSplitter.Margin = new Thickness(0, -terminalDragTop, 0, -terminalDragBottom);
    }

    private void UpdatePaneBorderColors()
    {
        var focusBrush = (Brush)FindResource("TfxFocusBorder");
        var defaultBrush = (Brush)FindResource("TfxBorder");
        var leftActive = ActivePane is Pane.Left or Pane.BottomLeft;
        var rightmostActive = RightPaneBorder.Visibility == Visibility.Visible ? !leftActive : leftActive;
        var horizontalVisible = IsPaneVisible(Pane.BottomLeft);

        // Each interior divider completes the frame of the adjoining active pane.
        foreach (var pane in AllPanes)
            BorderOf(pane).BorderBrush = pane == ActivePane ? focusBrush : defaultBrush;
        SidebarDivider.Background = !horizontalVisible && leftActive ? focusBrush : defaultBrush;
        PaneDivider.Background = horizontalVisible ? defaultBrush : focusBrush;
        HorizontalPaneDivider.Background = defaultBrush;
        PreviewDivider.Background = !horizontalVisible && rightmostActive ? focusBrush : defaultBrush;
    }

    private static void SetVerticalDivider(ColumnDefinition column, GridSplitter splitter,
        bool visible, double thickness, bool extendLeft = false)
    {
        column.Width = new GridLength(visible ? thickness : 0);
        splitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        splitter.Width = Math.Max(8, thickness);
        var extra = splitter.Width - thickness;
        // The preview's native WebView2 can cover WPF hit targets. Keep the
        // extra drag area on the file-pane side of that boundary.
        splitter.Margin = extendLeft
            ? new Thickness(-extra, 0, 0, 0)
            : new Thickness(-extra / 2, 0, -extra / 2, 0);
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection)
        {
            return;
        }

        if (sender is DataGrid grid)
        {
            UpdateActivePane(grid);
            SchedulePreviewUpdate(SelectedItems(grid));
            UpdateStatus();
        }
    }

    private void FileGrid_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (sender is not DataGrid { IsReadOnly: true } grid
            || e.TargetObject is not DependencyObject target
            || FindVisualAncestor<DataGridCell>(target) is not { } cell
            || FindVisualAncestor<DataGridRow>(cell) is not { } row
            || FindVisualChild<ScrollViewer>(grid) is not { } viewer)
        {
            return;
        }

        // Keep the current horizontal viewport while allowing the row to scroll vertically.
        var x = viewer.TranslatePoint(new Point(viewer.ActualWidth / 2, 0), row).X;
        e.Handled = true;
        row.BringIntoView(new Rect(x, 0, 1, row.ActualHeight));
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && grid.SelectedItem is FileItem item
            && FindVisualAncestor<DataGridColumnHeader>(e.OriginalSource as DependencyObject) is null)
        {
            OpenItem(grid, item);
        }
    }

    private void DiscardPane(Pane pane, Pane fallback)
    {
        if (ActivePane == pane)
        {
            UpdateActivePane(GridOf(fallback));
            FocusPane(fallback);
        }
        BorderOf(pane).Visibility = Visibility.Collapsed;
        InvalidateNavigation(pane);
        InvalidateListing(pane);
        ClearListing(pane);
        ClearPaneTabs(pane);
        SetPathOf(pane, "");
        SetPendingRename(pane, false);
        SetPendingSelectionName(pane, null);
        _hiddenCounts.Remove(pane);
        UpdateWatcherForPane(pane);
        RefreshGitStatusForPane(pane);
    }

    private void CreatePane(Pane pane, Pane source, bool restoreTabs = false)
    {
        BorderOf(pane).Visibility = Visibility.Visible;
        if (restoreTabs)
        {
            var (paths, activeIndex, savedPath) = pane == Pane.BottomLeft
                ? (_settings.BottomLeftTabs, _settings.BottomLeftActiveTab, _settings.BottomLeftPath)
                : (_settings.BottomRightTabs, _settings.BottomRightActiveTab, _settings.BottomRightPath);
            var fallbackPath = IsPathRestorable(savedPath) ? savedPath : PathOf(source);
            SeedPaneTabs(pane, paths, activeIndex, fallbackPath);
        }
        else
        {
            CommitNavigation(GridOf(pane), PathOf(source));
        }
    }

    private void SetSplitVisible(bool visible)
    {
        if (!visible && _editorSession is not null &&
            (_editorPane is Pane.Right or Pane.BottomRight) && !TryCloseEditor())
        {
            SplitButton.IsChecked = IsPaneVisible(Pane.Right);
            return;
        }
        if (visible)
        {
            LeftPaneColumn.MinWidth = RightPaneColumn.MinWidth = 80;
            ApplyPaneSplitRatio();
            if (!IsPaneVisible(Pane.Right))
                CreatePane(Pane.Right, Pane.Left);
            if (IsPaneVisible(Pane.BottomLeft) && !IsPaneVisible(Pane.BottomRight))
                CreatePane(Pane.BottomRight, Pane.BottomLeft);
        }
        else
        {
            if (IsPaneVisible(Pane.BottomRight))
                DiscardPane(Pane.BottomRight, Pane.BottomLeft);
            if (IsPaneVisible(Pane.Right))
                DiscardPane(Pane.Right, Pane.Left);
            LeftPaneColumn.MinWidth = RightPaneColumn.MinWidth = 0;
            RightPaneColumn.Width = new GridLength(0);
        }
        UpdatePaneLayout();
        SplitButton.IsChecked = visible;
    }

    private void SetHorizontalSplitVisible(bool visible, bool restorePaths = false)
    {
        if (!visible && _editorSession is not null &&
            (_editorPane is Pane.BottomLeft or Pane.BottomRight) && !TryCloseEditor())
        {
            HorizontalSplitButton.IsChecked = IsPaneVisible(Pane.BottomLeft);
            return;
        }
        if (visible)
        {
            TopPaneRow.MinHeight = BottomPaneRow.MinHeight = 70;
            var ratio = Math.Clamp(_settings.TopPaneRatio, 0.15, 0.85);
            TopPaneRow.Height = new GridLength(ratio, GridUnitType.Star);
            BottomPaneRow.Height = new GridLength(1 - ratio, GridUnitType.Star);
            if (!IsPaneVisible(Pane.BottomLeft))
                CreatePane(Pane.BottomLeft, Pane.Left, restoreTabs: restorePaths);
            if (IsPaneVisible(Pane.Right) && !IsPaneVisible(Pane.BottomRight))
                CreatePane(Pane.BottomRight, Pane.Right, restoreTabs: restorePaths);
        }
        else
        {
            if (IsPaneVisible(Pane.BottomRight))
                DiscardPane(Pane.BottomRight, Pane.Right);
            if (IsPaneVisible(Pane.BottomLeft))
                DiscardPane(Pane.BottomLeft, Pane.Left);
            TopPaneRow.MinHeight = BottomPaneRow.MinHeight = 0;
            BottomPaneRow.Height = new GridLength(0);
        }
        UpdatePaneLayout();
        HorizontalSplitButton.IsChecked = visible;
    }

    private void FolderTree_Click(object sender, RoutedEventArgs e) => ToggleFolderTree();

    private void ToggleFolderTree()
    {
        SetFolderTreeVisible(SidebarColumn.Width.Value == 0); // hidden → show
        SaveSettings();
    }

    /// <summary>
    /// Shows or hides the left sidebar (pinned folders + folder tree). Hiding it
    /// collapses the column and its splitter so the file panes get the space.
    /// </summary>
    private void SetFolderTreeVisible(bool visible)
    {
        if (visible)
        {
            var width = _settings.SidebarWidth >= 180 ? _settings.SidebarWidth : 260;
            SidebarColumn.MinWidth = 180;
            SidebarColumn.Width = new GridLength(width);
        }
        else
        {
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
        }
        SidebarBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdatePaneLayout();
        FolderTreeButton.IsChecked = visible;
    }

    private void ApplyPaneSplitRatio()
    {
        var ratio = Math.Clamp(_settings.LeftPaneRatio, 0.15, 0.85);
        LeftPaneColumn.Width = new GridLength(ratio, GridUnitType.Star);
        RightPaneColumn.Width = new GridLength(1 - ratio, GridUnitType.Star);
    }

    private void SwapPanes_Click(object sender, RoutedEventArgs e) => SwapPanes();

    private async void SwapPanes()
    {
        if (RightPaneColumn.Width.Value <= 0)
        {
            // Single-pane view: nothing to swap.
            return;
        }

        var bottom = ActivePane is Pane.BottomLeft or Pane.BottomRight;
        var left = bottom ? Pane.BottomLeft : Pane.Left;
        var right = bottom ? Pane.BottomRight : Pane.Right;
        var oldLeftPath = PathOf(left);
        var oldRightPath = PathOf(right);
        var activeWasLeft = ActivePane == left;

        if (string.Equals(oldLeftPath, oldRightPath, StringComparison.OrdinalIgnoreCase))
        {
            InvalidateNavigation(left);
            InvalidateNavigation(right);
            return;
        }

        // Both panes share cancellation. A superseding request to either pane
        // invalidates the entire swap, including any queued validation work.
        using var validation = new CancellationTokenSource();
        var leftGeneration = BeginNavigationValidation(left, validation, oldRightPath);
        var rightGeneration = BeginNavigationValidation(right, validation, oldLeftPath);
        var leftTab = ActiveTab(left);
        var rightTab = ActiveTab(right);
        bool IsCurrent() => !validation.IsCancellationRequested
            && IsCurrentNavigation(left, leftGeneration)
            && IsCurrentNavigation(right, rightGeneration)
            && ReferenceEquals(leftTab, ActiveTab(left))
            && ReferenceEquals(rightTab, ActiveTab(right))
            && IsPaneVisible(right);
        async Task<StagedListing?> StageSwapPaneAsync(Pane pane, string path)
        {
            var result = await StageNavigationAsync(pane, path, validation.Token, IsCurrent);
            if (result is null && IsCurrent()) InvalidateNavigation(pane);
            return result;
        }

        StagedListing?[] staged;
        try
        {
            do
            {
                staged = await Task.WhenAll(
                    StageSwapPaneAsync(left, oldRightPath),
                    StageSwapPaneAsync(right, oldLeftPath));
            }
            while (IsCurrent() && staged.All(result => result is not null)
                && staged.Any(result => !IsCurrentListing(result!)));
        }
        finally
        {
            FinishNavigationValidation(left, leftGeneration);
            FinishNavigationValidation(right, rightGeneration);
        }
        if (!IsCurrent() || staged[0] is not { } leftListing || staged[1] is not { } rightListing)
            return;
        if (!IsCurrentListing(leftListing) || !IsCurrentListing(rightListing) ||
            !TryCloseEditorForPane(left) || !TryCloseEditorForPane(right) || !IsCurrent() ||
            !IsCurrentListing(leftListing) || !IsCurrentListing(rightListing)) return;

        CommitNavigation(GridOf(left), oldRightPath, staged: leftListing);
        CommitNavigation(GridOf(right), oldLeftPath, staged: rightListing);

        // Follow the path: the active pane physically moves to the other side
        // so the user stays on the same folder they were viewing.
        if (ActivePane == (activeWasLeft ? left : right))
        {
            UpdateActivePane(GridOf(activeWasLeft ? right : left));
        }
        SaveSettings();
    }

    private void Split_Click(object sender, RoutedEventArgs e) => ToggleSplit();

    private void ToggleSplit()
    {
        var enabling = !IsPaneVisible(Pane.Right);
        if (enabling)
        {
            // When the user toggles split back on, divide the single-pane area
            // evenly. The previous (possibly skewed) ratio is intentionally
            // discarded; the user can still drag the splitter afterwards, and
            // that new ratio will be saved.
            _settings.LeftPaneRatio = 0.5;
        }
        SetSplitVisible(enabling);

        SaveSettings();
    }

    private void HorizontalSplit_Click(object sender, RoutedEventArgs e) => ToggleHorizontalSplit();

    private void ToggleHorizontalSplit()
    {
        var enabling = !IsPaneVisible(Pane.BottomLeft);
        if (enabling) _settings.TopPaneRatio = 0.5;
        SetHorizontalSplitVisible(enabling);
        SaveSettings();
    }
}
