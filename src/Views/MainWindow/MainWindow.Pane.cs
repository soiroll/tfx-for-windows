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
    Right
}

public partial class MainWindow
{
    private Pane PaneOf(DataGrid grid) => grid == LeftGrid ? Pane.Left : Pane.Right;

    private DataGrid GridOf(Pane pane) => pane == Pane.Left ? LeftGrid : RightGrid;

    private ListBox IconViewOf(Pane pane) => pane == Pane.Left ? LeftIconView : RightIconView;

    private BulkObservableCollection<FileItem> ItemsOf(Pane pane) => pane == Pane.Left ? LeftItems : RightItems;

    private string PathOf(Pane pane) => pane == Pane.Left ? _leftPath : _rightPath;

    private void SetPathOf(Pane pane, string value)
    {
        if (pane == Pane.Left)
        {
            _leftPath = value;
        }
        else
        {
            _rightPath = value;
        }
    }

    private Pane ActivePane => _activeGrid == LeftGrid ? Pane.Left : Pane.Right;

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
        LeftPaneBorder.Background = grid == LeftGrid ? _activeBrush : _inactiveBrush;
        RightPaneBorder.Background = grid == RightGrid ? _activeBrush : _inactiveBrush;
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

        LeftPaneBorder.BorderThickness = new Thickness(sidebarVisible ? 0 : thickness, thickness,
            splitVisible || previewVisible ? 0 : thickness, thickness);
        RightPaneBorder.BorderThickness = new Thickness(0, thickness, previewVisible ? 0 : thickness, thickness);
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
        var leftActive = _activeGrid == LeftGrid;
        var rightmostActive = RightPaneBorder.Visibility == Visibility.Visible ? !leftActive : leftActive;

        // Each interior divider completes the frame of the adjoining active pane.
        LeftPaneBorder.BorderBrush = leftActive ? focusBrush : defaultBrush;
        RightPaneBorder.BorderBrush = leftActive ? defaultBrush : focusBrush;
        SidebarDivider.Background = leftActive ? focusBrush : defaultBrush;
        PaneDivider.Background = focusBrush;
        PreviewDivider.Background = rightmostActive ? focusBrush : defaultBrush;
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

    private void SetSplitVisible(bool visible)
    {
        if (visible)
        {
            ApplyPaneSplitRatio();
        }
        else
        {
            InvalidateNavigation(Pane.Right);
            CancelDirectoryRefresh(Pane.Right);
            RightPaneColumn.Width = new GridLength(0);
            if (_activeGrid == RightGrid)
            {
                UpdateActivePane(LeftGrid);
            }
        }
        RightPaneBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdatePaneLayout();
        SplitButton.IsChecked = visible;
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

        var oldLeftPath = _leftPath;
        var oldRightPath = _rightPath;
        var activeWasLeft = _activeGrid == LeftGrid;

        if (string.Equals(oldLeftPath, oldRightPath, StringComparison.OrdinalIgnoreCase))
        {
            InvalidateNavigation(Pane.Left);
            InvalidateNavigation(Pane.Right);
            return;
        }

        // Both panes share cancellation. A superseding request to either pane
        // invalidates the entire swap, including any queued validation work.
        using var validation = new CancellationTokenSource();
        var leftGeneration = BeginNavigationValidation(Pane.Left, validation, oldRightPath);
        var rightGeneration = BeginNavigationValidation(Pane.Right, validation, oldLeftPath);
        var leftTab = ActiveTab(Pane.Left);
        var rightTab = ActiveTab(Pane.Right);
        bool IsCurrent() => !validation.IsCancellationRequested
            && IsCurrentNavigation(Pane.Left, leftGeneration)
            && IsCurrentNavigation(Pane.Right, rightGeneration)
            && ReferenceEquals(leftTab, ActiveTab(Pane.Left))
            && ReferenceEquals(rightTab, ActiveTab(Pane.Right))
            && RightPaneColumn.Width.Value > 0;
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
                    StageSwapPaneAsync(Pane.Left, oldRightPath),
                    StageSwapPaneAsync(Pane.Right, oldLeftPath));
            }
            while (IsCurrent() && staged.All(result => result is not null)
                && staged.Any(result => !IsCurrentListing(result!)));
        }
        finally
        {
            FinishNavigationValidation(Pane.Left, leftGeneration);
            FinishNavigationValidation(Pane.Right, rightGeneration);
        }
        if (!IsCurrent() || staged[0] is not { } leftListing || staged[1] is not { } rightListing)
            return;

        CommitNavigation(LeftGrid, oldRightPath, staged: leftListing);
        CommitNavigation(RightGrid, oldLeftPath, staged: rightListing);

        // Follow the path: the active pane physically moves to the other side
        // so the user stays on the same folder they were viewing.
        if (activeWasLeft == (_activeGrid == LeftGrid))
        {
            UpdateActivePane(activeWasLeft ? RightGrid : LeftGrid);
        }
        SaveSettings();
    }

    private void Split_Click(object sender, RoutedEventArgs e) => ToggleSplit();

    private void ToggleSplit()
    {
        var enabling = RightPaneColumn.Width.Value == 0;
        if (enabling)
        {
            // When the user toggles split back on, divide the single-pane area
            // evenly. The previous (possibly skewed) ratio is intentionally
            // discarded; the user can still drag the splitter afterwards, and
            // that new ratio will be saved.
            _settings.LeftPaneRatio = 0.5;
        }
        SetSplitVisible(enabling);

        // Open the right pane at the same folder as the left pane so the
        // user starts with a known location instead of an unrelated saved
        // path. Only when toggling on, and only when the two diverge.
        if (enabling && !string.IsNullOrEmpty(_leftPath) &&
            !string.Equals(_leftPath, _rightPath, StringComparison.OrdinalIgnoreCase))
        {
            Navigate(RightGrid, _leftPath, false);
        }
        if (enabling)
        {
            _ = ReloadDiffAsync(RightGrid);
        }

        SaveSettings();
    }
}
