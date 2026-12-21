using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Tfx;

public partial class MainWindow
{
    private static readonly TimeSpan AutoRefreshDebounce = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan AutoRefreshPeriodic = TimeSpan.FromSeconds(30);
    private const long AutoRefreshMaxWaitMs = 2000;

    // First KickDebounce timestamp of the current postponement run (0 = none
    // pending). Lets the debounce fire after AutoRefreshMaxWaitMs even while
    // events keep arriving.
    private long _leftDebounceFirstKick;
    private long _rightDebounceFirstKick;

    private bool _windowActive = true;
    private readonly RefreshRequests _leftRefresh = new();
    private readonly RefreshRequests _rightRefresh = new();
    private readonly Dictionary<Pane, CancellationTokenSource> _directoryRefreshReads = new();
    private bool _autoRefreshDisposed;
    private readonly Dictionary<Pane, CancellationTokenSource> _watcherBuilds = new();
    private readonly SemaphoreSlim _leftWatcherGate = new(1);
    private readonly SemaphoreSlim _rightWatcherGate = new(1);

    private RefreshRequests RefreshFor(Pane pane) => pane == Pane.Left ? _leftRefresh : _rightRefresh;

    private FileSystemWatcher? _leftWatcher;
    private FileSystemWatcher? _rightWatcher;
    // Bumped (on the UI thread) every time UpdateWatcherForPane starts, so a
    // call that resumes after its background hop can tell it has been
    // superseded. Without this, navigating A→B→A quickly leaves two in-flight
    // calls whose path checks both pass — the loser's watcher (with live event
    // handlers) is overwritten and leaks.
    private int _leftWatcherGeneration;
    private int _rightWatcherGeneration;
    private DispatcherTimer? _leftDebounceTimer;
    private DispatcherTimer? _rightDebounceTimer;
    private DispatcherTimer? _periodicTimer;

    private void InitializeAutoRefresh()
    {
        _leftDebounceTimer = new DispatcherTimer { Interval = AutoRefreshDebounce };
        _leftDebounceTimer.Tick += (_, _) =>
        {
            _leftDebounceTimer!.Stop();
            _leftDebounceFirstKick = 0;
            _ = ReloadDiffAsync(LeftGrid);
        };

        _rightDebounceTimer = new DispatcherTimer { Interval = AutoRefreshDebounce };
        _rightDebounceTimer.Tick += (_, _) =>
        {
            _rightDebounceTimer!.Stop();
            _rightDebounceFirstKick = 0;
            _ = ReloadDiffAsync(RightGrid);
        };

        _periodicTimer = new DispatcherTimer { Interval = AutoRefreshPeriodic };
        _periodicTimer.Tick += (_, _) =>
        {
            if (!_windowActive)
            {
                return;
            }
            _ = RefreshDisplayBranchAsync(Pane.Left);
            if (RightPaneColumn.Width.Value > 0)
            {
                _ = RefreshDisplayBranchAsync(Pane.Right);
            }
            // Only run periodic refresh when the FileSystemWatcher is not available
            // for that pane (network share, archive, FSW failure). When FSW is healthy
            // it already covers external changes, and polling is redundant.
            if (_leftWatcher is null)
            {
                _ = ReloadDiffAsync(LeftGrid);
            }
            if (_rightWatcher is null && RightPaneColumn.Width.Value > 0)
            {
                _ = ReloadDiffAsync(RightGrid);
            }
        };
        _periodicTimer.Start();

        Activated += (_, _) => _windowActive = true;
        Deactivated += (_, _) => _windowActive = false;
        StateChanged += (_, _) =>
        {
            _windowActive = WindowState != System.Windows.WindowState.Minimized;
        };
    }

    private void DisposeAutoRefresh()
    {
        _autoRefreshDisposed = true;
        foreach (var read in _directoryRefreshReads.Values)
            read.Cancel();
        foreach (var build in _watcherBuilds.Values)
            build.Cancel();
        _periodicTimer?.Stop();
        _leftDebounceTimer?.Stop();
        _rightDebounceTimer?.Stop();
        if (_leftWatcher is not null)
        {
            _leftWatcher.EnableRaisingEvents = false;
            _leftWatcher.Dispose();
            _leftWatcher = null;
        }
        if (_rightWatcher is not null)
        {
            _rightWatcher.EnableRaisingEvents = false;
            _rightWatcher.Dispose();
            _rightWatcher = null;
        }
    }

    private async void UpdateWatcherForPane(Pane pane)
    {
        if (_autoRefreshDisposed) return;
        var generation = pane == Pane.Left ? ++_leftWatcherGeneration : ++_rightWatcherGeneration;
        if (_watcherBuilds.Remove(pane, out var previous)) previous.Cancel();
        var existing = pane == Pane.Left ? _leftWatcher : _rightWatcher;
        existing?.Dispose();
        SetWatcher(pane, null);

        var path = PathOf(pane);
        if (string.IsNullOrEmpty(path) || ArchivePath.Contains(path))
        {
            return;
        }

        // UNC / network shares: FileSystemWatcher is unreliable (events drop
        // silently, creation can hang on slow shares). Rely on the periodic
        // poll instead — it auto-runs for panes whose watcher is null.
        if (IsLikelyNetworkPath(path))
        {
            return;
        }

        // Run Directory.Exists and FileSystemWatcher creation on a background
        // thread so a slow drive does not stall the UI during navigation.
        FileSystemWatcher? watcher;
        using var build = new CancellationTokenSource();
        _watcherBuilds[pane] = build;
        var gate = pane == Pane.Left ? _leftWatcherGate : _rightWatcherGate;
        try
        {
            await gate.WaitAsync(build.Token);
            try
            {
                watcher = await Task.Run(() =>
                {
                    try
                    {
                        if (!Directory.Exists(path))
                        {
                            return null;
                        }
                        return new FileSystemWatcher(path)
                        {
                            NotifyFilter = NotifyFilters.FileName
                                | NotifyFilters.DirectoryName
                                | NotifyFilters.LastWrite
                                | NotifyFilters.Size
                                | NotifyFilters.Attributes,
                            IncludeSubdirectories = false,
                        };
                    }
                    catch
                    {
                        return null;
                    }
                }, build.Token);
            }
            finally
            {
                gate.Release();
            }
        }
        catch
        {
            return;
        }
        finally
        {
            if (_watcherBuilds.TryGetValue(pane, out var current) && ReferenceEquals(current, build))
                _watcherBuilds.Remove(pane);
        }

        if (watcher is null)
        {
            return;
        }

        // The pane may have navigated again while we were on the background
        // thread; in that case throw away the watcher we just built. The
        // generation check catches the A→B→A case where the path compares
        // equal but a newer call owns the pane now.
        var currentGeneration = pane == Pane.Left ? _leftWatcherGeneration : _rightWatcherGeneration;
        if (_autoRefreshDisposed || generation != currentGeneration
            || !string.Equals(PathOf(pane), path, StringComparison.OrdinalIgnoreCase))
        {
            watcher.Dispose();
            return;
        }

        // A burst of watcher events needs at most one pending dispatcher callback.
        var callbackQueued = 0;
        bool IsCurrentWatcher() => !_autoRefreshDisposed &&
            generation == (pane == Pane.Left ? _leftWatcherGeneration : _rightWatcherGeneration);
        void QueueChange()
        {
            if (Interlocked.Exchange(ref callbackQueued, 1) != 0) return;
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref callbackQueued, 0);
                if (IsCurrentWatcher()) KickDebounce(pane);
            }, DispatcherPriority.Background);
        }
        FileSystemEventHandler change = (_, _) => QueueChange();
        RenamedEventHandler rename = (_, _) => QueueChange();
        ErrorEventHandler error = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!IsCurrentWatcher()) return;
            UpdateWatcherForPane(pane);
            RequestDeferredRefresh(pane);
            ResumeDeferredRefresh(pane);
        });

        watcher.Changed += change;
        watcher.Created += change;
        watcher.Deleted += change;
        watcher.Renamed += rename;
        watcher.Error += error;

        try
        {
            watcher.EnableRaisingEvents = true;
        }
        catch
        {
            watcher.Dispose();
            return;
        }

        SetWatcher(pane, watcher);
        // Reconcile changes that occurred before the watcher was subscribed.
        RequestDeferredRefresh(pane);
        ResumeDeferredRefresh(pane);
    }

    private static bool IsLikelyNetworkPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return true;
        }
        // Mapped drives (X: → \\server\share) behave like UNC paths for
        // FileSystemWatcher reliability. DriveType is a local lookup — it
        // doesn't touch the network.
        try
        {
            var root = Path.GetPathRoot(path);
            return !string.IsNullOrEmpty(root) && new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch
        {
            return false;
        }
    }

    private void SetWatcher(Pane pane, FileSystemWatcher? watcher)
    {
        if (pane == Pane.Left)
        {
            _leftWatcher = watcher;
        }
        else
        {
            _rightWatcher = watcher;
        }
    }

    private void KickDebounce(Pane pane)
    {
        var timer = pane == Pane.Left ? _leftDebounceTimer : _rightDebounceTimer;
        if (_autoRefreshDisposed || timer is null)
        {
            return;
        }

        // Trailing debounce with a max wait: events arriving faster than the
        // debounce interval (a long copy, a build writing output) would
        // otherwise keep pushing the reload out forever, so the pane never
        // updates until the burst ends. After 2s of continuous postponement,
        // fire anyway.
        var now = Environment.TickCount64;
        var first = pane == Pane.Left ? _leftDebounceFirstKick : _rightDebounceFirstKick;
        if (first == 0)
        {
            SetDebounceFirstKick(pane, now);
        }
        else if (now - first > AutoRefreshMaxWaitMs)
        {
            timer.Stop();
            SetDebounceFirstKick(pane, 0);
            _ = ReloadDiffAsync(GridOf(pane));
            return;
        }

        timer.Stop();
        timer.Start();
    }

    private void SetDebounceFirstKick(Pane pane, long value)
    {
        if (pane == Pane.Left)
        {
            _leftDebounceFirstKick = value;
        }
        else
        {
            _rightDebounceFirstKick = value;
        }
    }

    private void RequestDeferredRefresh(Pane pane)
    {
        if (!_autoRefreshDisposed && !IsPaneInSearchMode(pane))
            RefreshFor(pane).Request();
    }

    private void ResumeDeferredRefresh(Pane pane)
    {
        if (_autoRefreshDisposed || IsPaneInSearchMode(pane) || IsListingLoading(pane)
            || PendingNavigationPath(pane) is not null || (pane == Pane.Right && RightPaneColumn.Width.Value == 0)) return;
        var requests = RefreshFor(pane);
        if (!requests.Pending || requests.Running) return;
        // A busy pane retries at the debounce interval rather than spinning.
        var timer = pane == Pane.Left ? _leftDebounceTimer : _rightDebounceTimer;
        if (timer is not null && !timer.IsEnabled) timer.Start();
    }

    private async Task ReloadDiffAsync(DataGrid grid)
    {
        if (_autoRefreshDisposed) return;
        var pane = PaneOf(grid);
        if (IsPaneInSearchMode(pane)) return;
        var requests = RefreshFor(pane);
        requests.Request();
        if (pane == Pane.Right && RightPaneColumn.Width.Value == 0) return;
        if (!requests.TryBegin(IsListingLoading(pane) || PendingNavigationPath(pane) is not null || IsBusyForRefresh(grid)))
        {
            ResumeDeferredRefresh(pane);
            return;
        }

        using var read = new CancellationTokenSource();
        _directoryRefreshReads[pane] = read;
        try
        {
            await ReloadDiffCoreAsync(grid, pane, read.Token);
        }
        finally
        {
            _directoryRefreshReads.Remove(pane);
            requests.Complete();
            ResumeDeferredRefresh(pane);
        }
    }

    private void CancelDirectoryRefresh(Pane pane)
    {
        if (_directoryRefreshReads.TryGetValue(pane, out var read))
        {
            RequestDeferredRefresh(pane);
            read.Cancel();
        }
    }

    private async Task ReloadDiffCoreAsync(DataGrid grid, Pane pane, CancellationToken token)
    {
        var path = GetCurrentPath(grid);
        if (string.IsNullOrEmpty(path) || ArchivePath.Contains(path))
        {
            return;
        }

        var generation = ListingGeneration(pane);
        var target = ItemsOf(pane);
        // Shell icons are never rendered (both views bind the IconGlyph font
        // glyph), so skip SHGetFileInfo per row entirely.
        var options = new DirectoryLoadOptions(
            ShowHidden,
            LoadSmallIcons: false,
            LoadLargeIcons: false,
            IncludeOwner: IsFileColumnVisible("Owner"));

        (List<FileItem> Items, int HiddenCount)? result;
        try
        {
            // Run Directory.Exists on the background thread along with the
            // enumeration — both can stall on a slow / offline network share.
            result = await RunListingReadAsync<(List<FileItem> Items, int HiddenCount)?>(pane, () =>
            {
                token.ThrowIfCancellationRequested();
                if (!Directory.Exists(path))
                {
                    return null;
                }
                token.ThrowIfCancellationRequested();
                return DirectoryLoader.Load(path, options, token);
            }, token);
        }
        catch
        {
            return;
        }

        if (result is null)
        {
            return;
        }

        if (token.IsCancellationRequested || _autoRefreshDisposed || generation != ListingGeneration(pane) ||
            IsPaneInSearchMode(pane) || IsListingLoading(pane) || PendingNavigationPath(pane) is not null ||
            !string.Equals(GetCurrentPath(grid), path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (IsBusyForRefresh(grid))
        {
            RequestDeferredRefresh(pane);
            return;
        }

        var (newItems, hiddenCount) = result.Value;
        if (options.ShowHidden != ShowHidden || options.IncludeOwner != IsFileColumnVisible("Owner"))
        {
            return;
        }
        _hiddenCounts[pane] = (path, hiddenCount);
        using (PerformanceTrace.Begin("Directory refresh UI apply"))
        {
            DiffApply(target, newItems);
        }
        // The FOLDERS tree has no watcher of its own: mirror the subfolder set
        // this refresh just observed onto the realized tree node.
        SyncTreeNodeToListing(path, newItems);
        // External change → re-fetch git status and re-stamp badges.
        RefreshGitStatusForPane(pane);
        UpdateStatus();
    }

    private bool IsBusyForRefresh(DataGrid grid)
    {
        if (!grid.IsReadOnly)
        {
            return true;
        }
        if (_pendingFileDragItem is not null)
        {
            return true;
        }
        if (_isRubberBandSelecting)
        {
            return true;
        }
        if (grid.ContextMenu is { IsOpen: true })
        {
            return true;
        }
        return false;
    }

    private static void DiffApply(ObservableCollection<FileItem> existing, List<FileItem> newItems)
    {
        // Metadata-only refreshes need no name sets or collection changes.
        if (existing.Count == newItems.Count)
        {
            var i = 0;
            while (i < existing.Count && NameEquals(existing[i].Name, newItems[i].Name))
            {
                i++;
            }
            if (i == existing.Count)
            {
                for (i = 0; i < existing.Count; i++)
                {
                    MergeOrReplace(existing, i, newItems[i]);
                }
                return;
            }
        }

        var newNames = new HashSet<string>(newItems.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);

        for (var i = existing.Count - 1; i >= 0; i--)
        {
            if (!newNames.Contains(existing[i].Name))
            {
                existing.RemoveAt(i);
            }
        }

        // Names still present after the removal pass. Lets an insertion skip
        // the linear FindIndexFrom scan — without it, a burst of new files
        // landing at the top of the list (downloads, log rotation) cost a full
        // scan per row, O(n²) across the refresh.
        var existingNames = new HashSet<string>(existing.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var item in existing)
        {
            existingNames.Add(item.Name);
        }

        for (var i = 0; i < newItems.Count; i++)
        {
            var n = newItems[i];
            if (i < existing.Count && NameEquals(existing[i].Name, n.Name))
            {
                MergeOrReplace(existing, i, n);
                continue;
            }

            if (!existingNames.Contains(n.Name))
            {
                existing.Insert(i, n);
                existingNames.Add(n.Name);
                continue;
            }

            var found = FindIndexFrom(existing, n.Name, i);
            if (found >= 0)
            {
                if (found != i)
                {
                    existing.Move(found, i);
                }
                MergeOrReplace(existing, i, n);
            }
            else
            {
                existing.Insert(i, n);
            }
        }
    }

    private static void MergeOrReplace(ObservableCollection<FileItem> items, int index, FileItem fresh)
    {
        var existing = items[index];
        if (!string.Equals(existing.Name, fresh.Name, StringComparison.Ordinal))
        {
            // A case-only rename changes the immutable Name and FullPath.
            items[index] = fresh;
        }
        else if (existing.HasMutableDifferenceFrom(fresh))
        {
            existing.UpdateMutableFrom(fresh);
        }
    }

    private static int FindIndexFrom(ObservableCollection<FileItem> coll, string name, int start)
    {
        for (var j = start; j < coll.Count; j++)
        {
            if (NameEquals(coll[j].Name, name))
            {
                return j;
            }
        }
        return -1;
    }

    private static bool NameEquals(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
