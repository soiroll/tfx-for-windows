using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    // Each pane owns its tabs and active tab index, including its history.
    private readonly Dictionary<Pane, List<PaneTab>> _paneTabs = new()
    {
        [Pane.Left] = [],
        [Pane.Right] = [],
        [Pane.BottomLeft] = [],
        [Pane.BottomRight] = []
    };
    private readonly Dictionary<Pane, int> _activeTabIndices = new();

    private List<PaneTab> TabsOf(Pane pane) => _paneTabs[pane];

    private int ActiveTabIndexOf(Pane pane) => _activeTabIndices.GetValueOrDefault(pane);

    private void SetActiveTabIndex(Pane pane, int index) => _activeTabIndices[pane] = index;

    private void ClearPaneTabs(Pane pane)
    {
        TabsOf(pane).Clear();
        SetActiveTabIndex(pane, 0);
        RebuildTabStrip(pane);
    }

    /// <summary>
    /// The active tab of a pane, lazily seeding one tab from the pane's current
    /// path if the list is somehow empty (defensive — startup seeds explicitly).
    /// </summary>
    private PaneTab ActiveTab(Pane pane)
    {
        var tabs = TabsOf(pane);
        if (tabs.Count == 0)
        {
            tabs.Add(new PaneTab(PathOf(pane)));
            SetActiveTabIndex(pane, 0);
        }
        var idx = Math.Clamp(ActiveTabIndexOf(pane), 0, tabs.Count - 1);
        SetActiveTabIndex(pane, idx);
        return tabs[idx];
    }

    /// <summary>
    /// Seed startup tabs. Tab layout is not restored from the previous session,
    /// but explicit [startup] folder lists in config.toml are honored.
    /// </summary>
    private void InitializeTabs(bool explicitLeftStart = false)
    {
        if (!explicitLeftStart && _config.Startup.LeftFolders.Count > 0)
        {
            SeedPaneTabs(Pane.Left, _config.Startup.LeftFolders, _config.Startup.LeftActiveTab ?? 0, _leftPath);
        }
        else
        {
            SeedPaneTabs(Pane.Left, _leftPath);
        }

        if (_config.Startup.RightFolders.Count > 0)
        {
            SeedPaneTabs(Pane.Right, _config.Startup.RightFolders, _config.Startup.RightActiveTab ?? 0, _rightPath);
        }
        else
        {
            SeedPaneTabs(Pane.Right, _rightPath);
        }
    }

    private void SeedPaneTabs(Pane pane, string fallbackPath)
    {
        var tabs = TabsOf(pane);
        var existing = ActiveTab(pane);
        tabs.Clear();
        tabs.Add(string.Equals(existing.Path, fallbackPath, StringComparison.OrdinalIgnoreCase)
            ? existing : new PaneTab(fallbackPath));
        SetActiveTabIndex(pane, 0);
        RebuildTabStrip(pane);
    }

    private void SeedPaneTabs(Pane pane, IReadOnlyCollection<string> configuredPaths, int activeIndex, string fallbackPath)
    {
        var tabs = TabsOf(pane);
        var existing = ActiveTab(pane);
        tabs.Clear();

        foreach (var path in configuredPaths)
        {
            if (IsPathRestorable(path))
            {
                tabs.Add(new PaneTab(path));
            }
        }

        if (tabs.Count == 0)
        {
            tabs.Add(new PaneTab(fallbackPath));
        }

        SetActiveTabIndex(pane, Math.Clamp(activeIndex, 0, tabs.Count - 1));
        var active = tabs[ActiveTabIndexOf(pane)];
        var previousPath = PathOf(pane);
        if (string.Equals(previousPath, active.Path, StringComparison.OrdinalIgnoreCase))
        {
            tabs[ActiveTabIndexOf(pane)] = existing;
            active = existing;
        }
        InvalidateNavigation(pane);
        SetPathOf(pane, active.Path);

        if (!string.Equals(previousPath, active.Path, StringComparison.OrdinalIgnoreCase))
        {
            ClearListing(pane);
            Reload(GridOf(pane), active.SelectedName ?? "..");
        }

        RebuildTabStrip(pane);
    }

    private void NewTabClick(object sender, System.Windows.RoutedEventArgs e) => NewTabInActivePane();

    /// <summary>
    /// Opens a new tab in the active pane at the same folder as the current
    /// tab and switches to it.
    /// </summary>
    private void NewTabInActivePane()
    {
        var pane = ActivePane;
        OpenNewTab(pane, PathOf(pane));
    }

    private async void OpenNewTab(Pane pane, string path)
    {
        using var validation = new CancellationTokenSource();
        var generation = BeginNavigationValidation(pane, validation, path);
        var previous = ActiveTab(pane);
        bool IsCurrent() => !validation.IsCancellationRequested && IsCurrentNavigation(pane, generation)
            && ReferenceEquals(previous, ActiveTab(pane));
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
        if (staged is null || !IsCurrent() || !IsCurrentListing(staged)) return;

        RememberActiveTabSelection(pane);
        var tabs = TabsOf(pane);
        var insertAt = ActiveTabIndexOf(pane) + 1;
        tabs.Insert(insertAt, new PaneTab(path));
        CommitTabActivation(pane, insertAt, staged);
    }

    /// <summary>
    /// Closes the tab at <paramref name="index"/> in <paramref name="pane"/>.
    /// Closing the secondary pane's last tab in a two-pane layout hides it.
    /// The primary pane and all panes in a four-pane layout keep one tab.
    /// </summary>
    private void CloseTab(Pane pane, int index)
    {
        var tabs = TabsOf(pane);
        if (index < 0 || index >= tabs.Count)
        {
            return;
        }

        if (tabs.Count == 1)
        {
            if (VisiblePanes.Count() == 2)
            {
                if (pane == Pane.Right && IsPaneVisible(pane))
                {
                    SetSplitVisible(false);
                    SaveSettings();
                }
                else if (pane == Pane.BottomLeft && IsPaneVisible(pane))
                {
                    SetHorizontalSplitVisible(false);
                    SaveSettings();
                }
            }
            return;
        }

        var activeIndex = ActiveTabIndexOf(pane);
        if (index != activeIndex)
        {
            InvalidateNavigation(pane);
            tabs.RemoveAt(index);
            var newActive = activeIndex > index ? activeIndex - 1 : activeIndex;
            SetActiveTabIndex(pane, newActive);
            RebuildTabStrip(pane);
            return;
        }
        // An explicit close must still succeed when the replacement folder is
        // unavailable. Clear the outgoing rows and load the replacement tab.
        tabs.RemoveAt(index);
        CommitTabActivation(pane, Math.Min(index, tabs.Count - 1));
    }

    private void CloseActiveTab()
    {
        var pane = ActivePane;
        CloseTab(pane, ActiveTabIndexOf(pane));
    }

    private void CycleTab(int direction)
    {
        var pane = ActivePane;
        var tabs = TabsOf(pane);
        if (tabs.Count <= 1)
        {
            return;
        }
        var next = (ActiveTabIndexOf(pane) + direction + tabs.Count) % tabs.Count;
        RememberActiveTabSelection(pane);
        ActivateTab(pane, next);
    }

    /// <summary>
    /// Switches the pane to the tab at <paramref name="index"/>: persists the
    /// outgoing tab's selection, points the pane path at the incoming tab, and
    /// reloads the listing restoring the remembered selection.
    /// </summary>
    private async void ActivateTab(Pane pane, int index)
    {
        var tabs = TabsOf(pane);
        if (index < 0 || index >= tabs.Count)
        {
            return;
        }

        var previous = ActiveTab(pane);
        var target = tabs[index];
        using var validation = new CancellationTokenSource();
        var generation = BeginNavigationValidation(pane, validation, target.Path);
        bool IsCurrent() => !validation.IsCancellationRequested && IsCurrentNavigation(pane, generation)
            && ReferenceEquals(previous, ActiveTab(pane)) && tabs.Contains(target);
        StagedListing? staged;
        try
        {
            do
            {
                staged = await StageNavigationAsync(pane, target.Path, validation.Token, IsCurrent);
            }
            while (IsCurrent() && staged is not null && !IsCurrentListing(staged));
        }
        finally
        {
            FinishNavigationValidation(pane, generation);
        }
        if (staged is null || !IsCurrent() || !IsCurrentListing(staged)) return;

        RememberActiveTabSelection(pane);
        CommitTabActivation(pane, tabs.IndexOf(target), staged);
    }

    private void CommitTabActivation(Pane pane, int index, StagedListing? staged = null)
    {
        var tabs = TabsOf(pane);
        InvalidateNavigation(pane);
        InvalidateListing(pane);
        if (pane == ActivePane)
        {
            ResetTypeAhead();
            CloseQuickPreview();
        }
        SetActiveTabIndex(pane, index);
        var tab = tabs[index];
        SetPathOf(pane, tab.Path);
        SetPendingRename(pane, false);
        ClearListing(pane);

        var grid = GridOf(pane);
        if (staged is null)
        {
            Reload(grid, tab.SelectedName ?? "..");
        }
        else
        {
            SetPendingSelectionName(pane, tab.SelectedName ?? "..");
            ApplyLoadedListing(grid, pane, tab.Path, staged.Items, staged.HiddenCount);
        }
        UpdatePathText();
        if (pane == ActivePane)
        {
            QueueFolderTreeSyncToActivePane();
            SyncPinnedSelectionToActivePane();
            SyncDiskSelectionToActivePane();
        }
        UpdateWatcherForPane(pane);
        RefreshGitStatusForPane(pane);
        RebuildTabStrip(pane);
        SaveSettings();
    }

    /// <summary>
    /// Saves the current selection's name into the active tab so switching back
    /// later restores it. Called before leaving a tab.
    /// </summary>
    private void RememberActiveTabSelection(Pane pane)
    {
        var grid = GridOf(pane);
        if (grid.SelectedItem is FileItem item)
        {
            ActiveTab(pane).SelectedName = item.Name;
        }
        else if (!IsListingLoading(pane))
        {
            ActiveTab(pane).SelectedName = null;
        }
    }

    // ─── Tab strip UI ─────────────────────────────────────────────────────

    private ItemsControl TabStripOf(Pane pane) => pane switch
    {
        Pane.Left => LeftTabStrip,
        Pane.Right => RightTabStrip,
        Pane.BottomLeft => BottomLeftTabStrip,
        Pane.BottomRight => BottomRightTabStrip,
        _ => throw new ArgumentOutOfRangeException(nameof(pane))
    };

    /// <summary>
    /// Rebuilds the tab chips for a pane. The strip is hidden entirely when the
    /// pane only has one tab, matching the "show only when 2+ tabs" decision.
    /// </summary>
    private void RebuildTabStrip(Pane pane)
    {
        var strip = TabStripOf(pane);
        var tabs = TabsOf(pane);
        strip.Items.Clear();

        if (tabs.Count < 2)
        {
            strip.Visibility = Visibility.Collapsed;
            return;
        }

        strip.Visibility = Visibility.Visible;
        var activeIndex = ActiveTabIndexOf(pane);
        for (var i = 0; i < tabs.Count; i++)
        {
            strip.Items.Add(BuildTabChip(pane, tabs[i], i, i == activeIndex));
        }
    }

    private Border BuildTabChip(Pane pane, PaneTab tab, int index, bool active)
    {
        var fg = (Brush)FindResource("TfxForeground");
        var muted = (Brush)FindResource("TfxMuted");
        var border = (Brush)FindResource("TfxBorder");
        var activeBg = (Brush)FindResource("TfxPanelActive");
        var inactiveBg = (Brush)FindResource("TfxPanel");

        var label = new TextBlock
        {
            Text = TabTitle(tab.Path),
            Foreground = active ? fg : muted,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 140,
            Margin = new Thickness(8, 0, 4, 0)
        };

        var close = new Button
        {
            Content = "", // Segoe Fluent "ChromeClose"
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 9,
            Width = 16,
            Height = 16,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = muted,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Close tab (Ctrl+W)")
        };
        close.Click += (_, e) =>
        {
            e.Handled = true;
            CloseTab(pane, index);
        };

        var content = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        content.Children.Add(close);
        DockPanel.SetDock(label, Dock.Left);
        content.Children.Add(label);

        var chip = new Border
        {
            Background = active ? activeBg : inactiveBg,
            BorderBrush = border,
            BorderThickness = new Thickness(1, 1, 1, active ? 0 : 1),
            CornerRadius = new CornerRadius(5, 5, 0, 0),
            Margin = new Thickness(0, 0, 3, 0),
            Padding = new Thickness(2, 3, 2, 3),
            Cursor = Cursors.Hand,
            Child = content,
            ToolTip = tab.Path
        };
        chip.MouseLeftButtonUp += (_, _) =>
        {
            if (index != ActiveTabIndexOf(pane))
            {
                RememberActiveTabSelection(pane);
                ActivateTab(pane, index);
            }
            else
            {
                InvalidateNavigation(pane);
            }
            UpdateActivePane(GridOf(pane));
        };
        // Middle-click closes the tab, like a browser.
        chip.MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                e.Handled = true;
                CloseTab(pane, index);
            }
        };
        return chip;
    }

    private static string TabTitle(string path)
    {
        if (ArchivePath.TryParse(path, out var archive, out var inner))
        {
            var leaf = string.IsNullOrEmpty(inner)
                ? Path.GetFileName(archive)
                : inner.TrimEnd('/').Split('/')[^1];
            return string.IsNullOrEmpty(leaf) ? Path.GetFileName(archive) : leaf;
        }
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}
