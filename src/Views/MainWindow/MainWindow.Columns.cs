using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Tfx;

public partial class MainWindow
{
    private DataGridColumn NameColumnOf(Pane pane) => pane switch
    {
        Pane.Left => LeftNameColumn,
        Pane.Right => RightNameColumn,
        Pane.BottomLeft => BottomLeftNameColumn,
        Pane.BottomRight => BottomRightNameColumn,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    private void InitializeFileColumns()
    {
        var defs = new List<FileColumnDefinition>
        {
            new("Name", Loc.T("Name"), LeftNameColumn, RightNameColumn, BottomLeftNameColumn, BottomRightNameColumn),
            new("Git", Loc.T("Git"), LeftGitColumn, RightGitColumn, BottomLeftGitColumn, BottomRightGitColumn),
            new("DateModified", Loc.T("Date modified"), LeftDateModifiedColumn, RightDateModifiedColumn, BottomLeftDateModifiedColumn, BottomRightDateModifiedColumn),
            new("Type", Loc.T("Type"), LeftTypeColumn, RightTypeColumn, BottomLeftTypeColumn, BottomRightTypeColumn),
            new("Size", Loc.T("Size"), LeftSizeColumn, RightSizeColumn, BottomLeftSizeColumn, BottomRightSizeColumn),
            new(DimensionsColumnId, Loc.T("Dimensions"), LeftDimensionsColumn, RightDimensionsColumn, BottomLeftDimensionsColumn, BottomRightDimensionsColumn),
            new("DateCreated", Loc.T("Date created"), LeftDateCreatedColumn, RightDateCreatedColumn, BottomLeftDateCreatedColumn, BottomRightDateCreatedColumn),
            new("Owner", Loc.T("Owner"), LeftOwnerColumn, RightOwnerColumn, BottomLeftOwnerColumn, BottomRightOwnerColumn),
            // Keep the saved IDs so the renamed columns retain their visibility and order.
            new("Attribute", Loc.T("Permission"), LeftAttributeColumn, RightAttributeColumn, BottomLeftAttributeColumn, BottomRightAttributeColumn),
            new("Permission", Loc.T("Mode"), LeftPermissionColumn, RightPermissionColumn, BottomLeftPermissionColumn, BottomRightPermissionColumn)
        };
        foreach (var def in defs)
        {
            foreach (var column in def.All) column.Header = def.Title;
        }

        _fileColumns.Clear();

        var savedOrder = (_settings.FileColumnOrder ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var id in savedOrder)
        {
            var def = defs.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
            if (def is not null)
            {
                _fileColumns.Add(def);
            }
        }

        foreach (var def in defs)
        {
            if (!_fileColumns.Any(c => string.Equals(c.Id, def.Id, StringComparison.OrdinalIgnoreCase)))
            {
                _fileColumns.Add(def);
            }
        }

        var validIds = defs.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _settings.VisibleFileColumns = _settings.VisibleFileColumns
            .Where(id => validIds.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (_settings.VisibleFileColumns.Count == 0)
        {
            _settings.VisibleFileColumns = _fileColumns.Where(c => c.Id != DimensionsColumnId).Select(c => c.Id).ToList();
        }
    }

    private void ApplyColumnOrder()
    {
        for (var i = 0; i < _fileColumns.Count; i++)
        {
            foreach (var column in _fileColumns[i].All) column.DisplayIndex = i;
        }
    }

    private bool _suspendColumnReorder;

    /// <summary>
    /// Persists a header drag-reorder: rebuilds the column order from the grid
    /// the user dragged in, mirrors it onto the other pane, and saves. Without
    /// this, a dragged order is lost on the next reload and conflicts with the
    /// Columns popup order.
    /// </summary>
    private void FileGrid_ColumnReordered(object sender, DataGridColumnEventArgs e)
    {
        if (_suspendColumnReorder || sender is not DataGrid grid)
        {
            return;
        }

        var ordered = grid.Columns
            .OrderBy(c => c.DisplayIndex)
            .Select(c => _fileColumns.FirstOrDefault(fc => fc.All.Contains(c)))
            .Where(fc => fc is not null)
            .Select(fc => fc!)
            .ToList();
        if (ordered.Count != _fileColumns.Count)
        {
            return; // unexpected; leave order untouched
        }

        _fileColumns.Clear();
        _fileColumns.AddRange(ordered);

        _suspendColumnReorder = true;
        try
        {
            ApplyColumnOrder(); // mirror the new order onto the other pane
        }
        finally
        {
            _suspendColumnReorder = false;
        }
        SaveSettings();
    }

    private void ApplyColumnVisibility()
    {
        var visible = _settings.VisibleFileColumns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var column in _fileColumns)
        {
            var visibility = visible.Contains(column.Id) ? Visibility.Visible : Visibility.Collapsed;
            foreach (var gridColumn in column.All) gridColumn.Visibility = visibility;
        }
    }

    private readonly Dictionary<Pane, FileItemComparer> _paneSorts = new();
    private readonly HashSet<Pane> _searchOrderedPanes = new();

    private void SuspendListingSort(Pane pane)
    {
        _searchOrderedPanes.Add(pane);
        if (CollectionViewSource.GetDefaultView(GridOf(pane).ItemsSource) is ListCollectionView view
            && view.CustomSort is not null)
        {
            view.CustomSort = null;
        }
    }

    private void RestoreListingSort(Pane pane)
    {
        if (_searchOrderedPanes.Remove(pane)
            && _paneSorts.TryGetValue(pane, out var comparer)
            && CollectionViewSource.GetDefaultView(GridOf(pane).ItemsSource) is ListCollectionView view)
        {
            view.CustomSort = comparer;
        }
    }

    private void Grid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (sender is not DataGrid grid)
        {
            return;
        }

        e.Handled = true;

        var pane = PaneOf(grid);
        var sortByDimensions = e.Column.SortMemberPath == nameof(FileItem.PixelCount);
        if (sortByDimensions && !CanReadDimensions(pane)) return;
        var stopDimensionSort = !sortByDimensions && SortsByDimensions(pane);

        var direction = e.Column.SortDirection != ListSortDirection.Ascending
            ? ListSortDirection.Ascending
            : ListSortDirection.Descending;

        foreach (var column in grid.Columns)
        {
            if (column != e.Column)
            {
                column.SortDirection = null;
            }
        }
        e.Column.SortDirection = direction;

        var comparer = new FileItemComparer(e.Column.SortMemberPath ?? "Name", direction);
        _paneSorts[pane] = comparer;
        if (stopDimensionSort) CancelDimensionRead(pane);
        if (sortByDimensions)
        {
            RefreshListingDimensions(pane, resort: true);
        }
        else if (IsPaneInSearchMode(pane))
        {
            RequestSearchSort(comparer);
        }
        else if (!_searchOrderedPanes.Contains(pane)
            && CollectionViewSource.GetDefaultView(grid.ItemsSource) is ListCollectionView view)
        {
            view.CustomSort = comparer;
        }
        if (stopDimensionSort) RefreshListingDimensions(pane);
    }

    /// <summary>
    /// Opens the column visibility / order popup below <paramref name="anchor"/>
    /// (the right-clicked column header).
    /// </summary>
    private void OpenColumnsPopup(UIElement anchor)
    {
        if ((DateTime.Now - _columnsClosedAt).TotalMilliseconds < 200)
        {
            return;
        }

        EnsureColumnsPopup();
        PopulateColumnsPanel();
        _columnsPopup!.PlacementTarget = anchor;
        _columnsPopup.IsOpen = true;
    }

    private void EnsureColumnsPopup()
    {
        if (_columnsPopup is not null)
        {
            return;
        }

        _columnsPanel = new StackPanel { Margin = new Thickness(6) };

        var border = new Border
        {
            Background = (Brush)FindResource("TfxFloatingPanel"),
            BorderBrush = (Brush)FindResource("TfxBorder"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            SnapsToDevicePixels = true,
            Child = _columnsPanel
        };

        _columnsPopup = new Popup
        {
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = border
        };
        _columnsPopup.Closed += (_, _) => _columnsClosedAt = DateTime.Now;
    }

    private void PopulateColumnsPanel()
    {
        if (_columnsPanel is null)
        {
            return;
        }

        _columnsPanel.Children.Clear();

        var fg = (Brush)FindResource("TfxForeground");
        var muted = (Brush)FindResource("TfxMuted");
        var uiFont = new FontFamily("Yu Gothic UI, Meiryo, Segoe UI");
        var iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        for (var i = 0; i < _fileColumns.Count; i++)
        {
            var col = _fileColumns[i];
            var index = i;

            var row = new Grid { Margin = new Thickness(2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new CheckBox
            {
                Content = col.Title,
                IsChecked = col.Left.Visibility == Visibility.Visible,
                Foreground = fg,
                FontFamily = uiFont,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 8, 0)
            };
            check.Click += (_, _) =>
            {
                var willBeVisible = check.IsChecked == true;
                if (!willBeVisible && _fileColumns.Count(c => c.Left.Visibility == Visibility.Visible) <= 1)
                {
                    check.IsChecked = true;
                    SetStatus(Loc.T("At least one file column must be visible"));
                    return;
                }
                SetColumnVisibleInternal(col, willBeVisible);
            };
            Grid.SetColumn(check, 0);
            row.Children.Add(check);

            var up = new Button
            {
                Content = "\uE70E",
                FontFamily = iconFont,
                Foreground = muted,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Width = 24,
                Height = 24,
                Margin = new Thickness(1, 0, 1, 0),
                IsEnabled = index > 0
            };
            up.Click += (_, _) => MoveColumn(col, -1);
            Grid.SetColumn(up, 1);
            row.Children.Add(up);

            var down = new Button
            {
                Content = "\uE70D",
                FontFamily = iconFont,
                Foreground = muted,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                Width = 24,
                Height = 24,
                Margin = new Thickness(1, 0, 1, 0),
                IsEnabled = index < _fileColumns.Count - 1
            };
            down.Click += (_, _) => MoveColumn(col, +1);
            Grid.SetColumn(down, 2);
            row.Children.Add(down);

            _columnsPanel.Children.Add(row);
        }
    }

    private void SetColumnVisibleInternal(FileColumnDefinition column, bool visible)
    {
        var hadPermissionColumn = IsPermissionColumnVisible();
        foreach (var gridColumn in column.All)
            gridColumn.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _settings.VisibleFileColumns = _fileColumns.Where(c => c.Left.Visibility == Visibility.Visible).Select(c => c.Id).ToList();
        if (column.Id == DimensionsColumnId) UpdateDimensionColumnVisibility(visible);
        var hasPermissionColumn = IsPermissionColumnVisible();
        var permissionVisibilityChanged = hadPermissionColumn != hasPermissionColumn;
        if (permissionVisibilityChanged) UpdateSearchPermissionVisibility(hasPermissionColumn);
        if (column.Id == "Owner" || permissionVisibilityChanged)
        {
            foreach (var pane in VisiblePanes)
            {
                if (permissionVisibilityChanged && !hasPermissionColumn)
                {
                    ReloadToken(pane)?.Cancel();
                    CancelDirectoryRefresh(pane);
                }
                RequestDeferredRefresh(pane);
                ResumeDeferredRefresh(pane);
            }
        }
        SaveSettings();
    }

    private void MoveColumn(FileColumnDefinition column, int delta)
    {
        var idx = _fileColumns.IndexOf(column);
        var target = idx + delta;
        if (idx < 0 || target < 0 || target >= _fileColumns.Count)
        {
            return;
        }

        _fileColumns.RemoveAt(idx);
        _fileColumns.Insert(target, column);

        ApplyColumnOrder();
        PopulateColumnsPanel();
        SaveSettings();
    }
}

public sealed record FileColumnDefinition(string Id, string Title, DataGridColumn Left, DataGridColumn Right,
    DataGridColumn BottomLeft, DataGridColumn BottomRight)
{
    public IEnumerable<DataGridColumn> All => [Left, Right, BottomLeft, BottomRight];
}
