using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    private int _treeGeneration;
    private int _treeRevealVersion;
    private bool _treeSyncQueued;
    private bool _treeCollapseHandlerRegistered;
    private string? _treeCollapsedPath;

    private async void LoadDrives()
    {
        LoadDisks();
        if (!_treeCollapseHandlerRegistered)
        {
            FolderTree.AddHandler(TreeViewItem.CollapsedEvent, new RoutedEventHandler(FolderTree_Collapsed));
            _treeCollapseHandlerRegistered = true;
        }

        var generation = ++_treeGeneration;
        ++_treeRevealVersion;
        _treeNodeLoads.Clear();
        _lastFolderTreeSyncPath = null;
        _treeCollapsedPath = null;
        var previousGuard = _syncingFolderTree;
        _syncingFolderTree = true;
        try
        {
            FolderTree.Items.Clear();
        }
        finally
        {
            _syncingFolderTree = previousGuard;
        }

        List<(string Path, bool HasChildren)> entries;
        try
        {
            var showHidden = ShowHidden;
            entries = await Task.Run(() =>
                DriveInfo.GetDrives()
                    .Where(d => d.IsReady)
                    .AsParallel()
                    .Select(d =>
                    {
                        var path = d.RootDirectory.FullName;
                        bool hasChildren;
                        try
                        {
                            hasChildren = new DirectoryInfo(path).EnumerateDirectories()
                                .Any(directory => showHidden || !FsHelpers.IsHidden(directory));
                        }
                        catch
                        {
                            hasChildren = false;
                        }
                        return (Path: path, HasChildren: hasChildren);
                    })
                    .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
                    .ToList());
        }
        catch
        {
            return;
        }

        if (generation != _treeGeneration)
        {
            return;
        }
        foreach (var (path, hasChildren) in entries)
        {
            var item = new TreeViewItem
            {
                Header = FormatTreeHeader(path),
                Tag = path
            };
            if (hasChildren)
            {
                item.Items.Add(null);
            }
            FolderTree.Items.Add(item);
        }

        // The tree was rebuilt from scratch — force the next sync to re-run
        // even if the pane path is unchanged.
        if (!string.Equals(_treeCollapsedPath, GetCurrentPath(_activeGrid), StringComparison.OrdinalIgnoreCase))
        {
            _lastFolderTreeSyncPath = null;
            QueueFolderTreeSyncToActivePane();
        }
    }

    private static TreeViewItem CreateFolderNode(string path)
    {
        var item = new TreeViewItem
        {
            Header = FormatTreeHeader(path),
            Tag = path
        };

        // Always add the expand placeholder instead of probing the folder for
        // visible subdirectories up front: that probe was one extra enumeration
        // PER NODE (N+1) on every tree level realized, and it ran on the UI
        // thread during expansion / path reveal. Nodes that turn out to be
        // empty lose their expander on the first expand attempt (Explorer
        // behaves the same way).
        item.Items.Add(null);

        return item;
    }

    private static string FormatTreeHeader(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.Equals(root, path, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    private void CollapseAllFolders_Click(object sender, RoutedEventArgs e) => CollapseAllFolders();

    /// <summary>Collapses every node in the folder tree back to the roots.</summary>
    private void CollapseAllFolders()
    {
        CancelFolderTreeReveal();
        var previousGuard = _syncingFolderTree;
        _syncingFolderTree = true;
        try
        {
            foreach (var obj in FolderTree.Items)
            {
                if (obj is TreeViewItem item)
                {
                    CollapseTreeItem(item);
                }
            }
        }
        finally
        {
            _syncingFolderTree = previousGuard;
        }
    }

    private void FolderTree_Collapsed(object sender, RoutedEventArgs e)
    {
        if (_syncingFolderTree || e.OriginalSource is not TreeViewItem { Tag: string collapsedPath })
        {
            return;
        }

        var path = GetCurrentPath(_activeGrid);
        if (ArchivePath.TryParse(path, out var archive, out _))
        {
            path = Path.GetDirectoryName(archive) ?? archive;
        }
        if (IsSameOrDescendantTreePath(path, collapsedPath))
        {
            CancelFolderTreeReveal();
        }
    }

    private void CancelFolderTreeReveal()
    {
        ++_treeRevealVersion;
        _treeCollapsedPath = _lastFolderTreeSyncPath = GetCurrentPath(_activeGrid);
    }

    private static void CollapseTreeItem(TreeViewItem item)
    {
        foreach (var child in item.Items)
        {
            if (child is TreeViewItem childItem)
            {
                CollapseTreeItem(childItem);
            }
        }
        item.IsExpanded = false;
    }

    private async void FolderTree_Expanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem item)
        {
            await LoadTreeNodeChildrenAsync(item);
        }
    }

    // Manual expansion and the path reveal await the same enumeration for
    // each node. A listing or explicit refresh can replace an older result.
    private readonly Dictionary<TreeViewItem, Task<List<string>?>> _treeNodeLoads = [];

    private async Task LoadTreeNodeChildrenAsync(TreeViewItem item, bool refresh = false)
    {
        if (item.Tag is not string path || (!refresh && !HasExpandPlaceholder(item)))
        {
            return;
        }

        if (refresh || !_treeNodeLoads.TryGetValue(item, out var load))
        {
            var showHidden = ShowHidden;
            load = Task.Run(() => ReadTreeDirectories(path, showHidden));
            _treeNodeLoads[item] = load;
        }

        while (true)
        {
            var directories = await load;
            if (!_treeNodeLoads.TryGetValue(item, out var currentLoad))
            {
                return;
            }
            if (currentLoad != load)
            {
                // A refresh initiated while we were waiting superseded this
                // enumeration. Reveal must wait for the refreshed children.
                load = currentLoad;
                continue;
            }
            _treeNodeLoads.Remove(item);

            if (ReferenceEquals(FindRealizedTreeNode(path), item))
            {
                if (directories is not null)
                {
                    ApplyTreeNodeChildren(item, directories);
                }
                else if (HasExpandPlaceholder(item))
                {
                    ApplyTreeNodeChildren(item, []);
                }
            }
            return;
        }
    }

    private static List<string>? ReadTreeDirectories(string path, bool showHidden)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateDirectories()
                .Where(directory => showHidden || !FsHelpers.IsHidden(directory))
                .OrderBy(directory => directory.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(directory => directory.FullName)
                .ToList();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasExpandPlaceholder(TreeViewItem item) =>
        item.Items.Count == 1 && item.Items[0] is null;

    private async void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // A single click (selection change) reflects the folder in the active file
        // list. The _syncingFolderTree guard prevents the programmatic selection
        // made by SyncFolderTreeToPath from navigating back recursively.
        if (_syncingFolderTree)
        {
            return;
        }

        if (FolderTree.SelectedItem is TreeViewItem item && item.Tag is string path)
        {
            // The user clicked the node they want — the follow-up tree sync
            // must not scroll it to the top of the tree (see
            // SyncFolderTreeToActivePane).
            var revealVersion = ++_treeRevealVersion;
            // Navigation validates the target asynchronously. Suppress a
            // queued reveal of the old pane path while that check is pending.
            _lastFolderTreeSyncPath = GetCurrentPath(_activeGrid);
            _treeCollapsedPath = null;
            _treeClickNavigationPath = path;
            var grid = _activeGrid;
            var pane = PaneOf(grid);
            ScheduleTreePreview(path);
            var navigation = NavigateAsync(grid, path, true, fromFolderTree: true);
            var navigationGeneration = _navigationGenerations.GetValueOrDefault(pane);
            if (!await navigation && _activeGrid == grid &&
                IsCurrentNavigation(pane, navigationGeneration) &&
                revealVersion == _treeRevealVersion && ReferenceEquals(FolderTree.SelectedItem, item))
            {
                // Restore the current pane's selection if the clicked folder
                // vanished. A newer navigation or collapse takes precedence.
                _lastFolderTreeSyncPath = null;
                _treeClickNavigationPath = GetCurrentPath(grid);
                ResumeListingPreview();
                QueueFolderTreeSyncToActivePane();
            }
        }
    }

    /// <summary>
    /// Double-click on a folder node toggles its expand / collapse state (open or
    /// close the subtree). Navigating the active file list is left to the single
    /// click (selection change) — see <see cref="FolderTree_SelectedItemChanged"/>.
    /// </summary>
    /// <remarks>
    /// Handled on the tunneling <c>PreviewMouseLeftButtonDown</c> (not
    /// <c>MouseDoubleClick</c>): the inner <see cref="TreeViewItem"/> handles the
    /// bubbling mouse-down for selection / its own expand toggle first, which would
    /// otherwise cancel out our toggle. The preview pass runs before that, and
    /// <c>e.ClickCount == 2</c> identifies the double-click.
    /// </remarks>
    private void FolderTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 2)
        {
            return;
        }

        var node = e.OriginalSource as DependencyObject;
        while (node != null && node is not TreeView)
        {
            // The expander chevron toggles itself; don't double-handle it.
            if (node is System.Windows.Controls.Primitives.ToggleButton)
            {
                return;
            }

            if (node is TreeViewItem item && item.Tag is string path)
            {
                if (e.ClickCount == 1)
                {
                    // Selecting the current row again does not raise
                    // SelectedItemChanged (it may have been selected by a reveal).
                    if (item.IsSelected)
                    {
                        ScheduleTreePreview(path);
                    }
                    return;
                }

                // Only toggle nodes that actually have subfolders.
                if (item.Items.Count > 0)
                {
                    item.IsExpanded = !item.IsExpanded; // open <-> close
                    e.Handled = true;
                }
                return;
            }

            node = VisualTreeHelper.GetParent(node);
        }
    }

    private string? _lastFolderTreeSyncPath;
    private string? _treeClickNavigationPath;

    private async void SyncFolderTreeToActivePane()
    {
        var path = GetCurrentPath(_activeGrid);
        var fromTreeClick = string.Equals(path, _treeClickNavigationPath, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(path, _lastFolderTreeSyncPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastFolderTreeSyncPath = path;
        _treeClickNavigationPath = null;
        _treeCollapsedPath = null;
        var version = ++_treeRevealVersion;
        await SyncFolderTreeToPathAsync(path, version, scrollToTop: !fromTreeClick);
    }

    private void QueueFolderTreeSyncToActivePane()
    {
        if (_treeSyncQueued)
        {
            return;
        }
        _treeSyncQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _treeSyncQueued = false;
            SyncFolderTreeToActivePane();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private bool IsCurrentTreeReveal(int version, string panePath) =>
        version == _treeRevealVersion &&
        string.Equals(panePath, GetCurrentPath(_activeGrid), StringComparison.OrdinalIgnoreCase);

    private async Task SyncFolderTreeToPathAsync(string panePath, int version, bool scrollToTop)
    {
        var path = panePath;
        if (ArchivePath.TryParse(path, out var archive, out _))
        {
            path = Path.GetDirectoryName(archive) ?? archive;
        }
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            return;
        }

        var current = FolderTree.Items
            .OfType<TreeViewItem>()
            .FirstOrDefault(item => item.Tag is string itemPath &&
                                    string.Equals(itemPath, root, StringComparison.OrdinalIgnoreCase));
        if (current is null)
        {
            return;
        }

        var accumulated = root;
        var rest = path.Length > root.Length ? path[root.Length..] : "";
        var parts = rest.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var part in parts)
        {
            if (!IsCurrentTreeReveal(version, panePath))
            {
                return;
            }

            var wasSyncing = _syncingFolderTree;
            _syncingFolderTree = true;
            try
            {
                current.IsExpanded = true;
            }
            finally
            {
                _syncingFolderTree = wasSyncing;
            }
            await LoadTreeNodeChildrenAsync(current);
            if (!IsCurrentTreeReveal(version, panePath) ||
                !ReferenceEquals(FindRealizedTreeNode(accumulated), current))
            {
                return;
            }

            accumulated = Path.Combine(accumulated, part);
            var children = current.Items.OfType<TreeViewItem>();
            var next = children.FirstOrDefault(item => item.Tag is string itemPath &&
                            string.Equals(itemPath, accumulated, StringComparison.Ordinal))
                ?? children.FirstOrDefault(item => item.Tag is string itemPath &&
                            string.Equals(itemPath, accumulated, StringComparison.OrdinalIgnoreCase));
            if (next is null)
            {
                break;
            }

            current = next;
        }

        if (!IsCurrentTreeReveal(version, panePath))
        {
            return;
        }

        var previousGuard = _syncingFolderTree;
        _syncingFolderTree = true;
        try
        {
            if (current.Items.Count > 0)
            {
                current.IsExpanded = true;
            }
            current.IsSelected = true;
            if (scrollToTop)
            {
                ScrollTreeNodeToTop(current, version, panePath);
            }
            else
            {
                current.BringIntoView();
            }
        }
        finally
        {
            _syncingFolderTree = previousGuard;
        }
    }

    /// <summary>
    /// Scrolls the folder tree so <paramref name="item"/> becomes the topmost
    /// visible row, keeping the current folder and its subfolders in view.
    /// Deferred to after the pending layout pass so nodes expanded by the
    /// reveal walk above have their final positions.
    /// </summary>
    private void ScrollTreeNodeToTop(TreeViewItem item, int version, string panePath)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsCurrentTreeReveal(version, panePath) || !item.IsSelected ||
                item.Tag is not string path || !ReferenceEquals(FindRealizedTreeNode(path), item))
            {
                return;
            }

            if (!item.IsVisible ||
                FindVisualChild<ScrollViewer>(FolderTree) is not { } scrollViewer)
            {
                item.BringIntoView();
                return;
            }

            // The TreeView scrolls physically (pixels), so the item's Y offset
            // inside the viewport added to the current offset lands its top row
            // at the top. ScrollToVerticalOffset clamps at the content end.
            var y = item.TransformToVisual(scrollViewer).Transform(new Point(0, 0)).Y;
            scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset + y);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

}
