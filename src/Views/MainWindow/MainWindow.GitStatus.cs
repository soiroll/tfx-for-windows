using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Tfx;

public partial class MainWindow
{
    // Per-pane cached Git state.
    private string? _leftGitRoot;
    private string? _rightGitRoot;
    private GitWorkingCopyStatus? _leftGitStatus;
    private GitWorkingCopyStatus? _rightGitStatus;
    private CancellationTokenSource? _leftGitCts;
    private CancellationTokenSource? _rightGitCts;
    private readonly Dictionary<string, GitTrustSnapshot> _gitApprovals = new(StringComparer.Ordinal);
    private readonly object _gitApprovalLock = new();
    private readonly Dictionary<string, GitTrustSnapshot> _blockedPersistentRoots = new(StringComparer.Ordinal);

    private string? GetGitRoot(Pane pane) => pane == Pane.Left ? _leftGitRoot : _rightGitRoot;
    private GitWorkingCopyStatus? GetGitStatus(Pane pane) => pane == Pane.Left ? _leftGitStatus : _rightGitStatus;

    private void SetGitState(Pane pane, string? root, GitWorkingCopyStatus? status)
    {
        if (pane == Pane.Left)
        {
            _leftGitRoot = root;
            _leftGitStatus = status;
        }
        else
        {
            _rightGitRoot = root;
            _rightGitStatus = status;
        }
    }

    /// <summary>
    /// Called from <c>Navigate</c> after the new path is set. Walks for a
    /// <c>.git</c> ancestor and starts a background <c>git status</c> only for
    /// explicitly approved snapshots. Otherwise clears Git state for this pane.
    /// </summary>
    private void RefreshGitStatusForPane(Pane pane)
    {
        _ = RefreshDisplayBranchAsync(pane);
        _ = FetchGitStatusAsync(pane);
    }

    private GitTrustSnapshot? FindGitApproval(string? path, bool includeBlocked = false,
        CancellationToken token = default)
    {
        using var trace = PerformanceTrace.Begin("Git approval lookup");
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(path) || ArchivePath.Contains(path)
            || GitWorkingTree.NormalizeRoot(path) is not { } normalized)
        {
            return null;
        }

        // Inspect only lexical ancestors and the per-user approval store.
        // The background reader independently verifies the physical repository.
        lock (_gitApprovalLock)
        {
            token.ThrowIfCancellationRequested();
            return GitApprovalStore.Default.FindNearest(normalized, root =>
            {
                token.ThrowIfCancellationRequested();
                if (_gitApprovals.TryGetValue(root, out var session))
                    return (true, session);
                if (_blockedPersistentRoots.TryGetValue(root, out var blocked))
                    return (true, includeBlocked ? blocked : null);
                return (false, null);
            });
        }
    }

    // A remembered approval is read again at launch so revocation from
    // another tfx instance takes effect.
    private GitTrustSnapshot? GetGitApproval(string root, bool includeBlocked = false)
    {
        lock (_gitApprovalLock)
        {
            if (_gitApprovals.TryGetValue(root, out var session))
            {
                return session;
            }
            if (_blockedPersistentRoots.TryGetValue(root, out var blocked))
            {
                return includeBlocked ? blocked : null;
            }
            return GitApprovalStore.Default.FindRemembered(root);
        }
    }

    private async Task ApproveGitStatusAsync(Pane pane, bool remember)
    {
        var path = PathOf(pane);
        var configuredExecutable = _config.GitExecutable;
        var (candidate, failure) = await Task.Run(() =>
        {
            var captured = GitStatusReader.CaptureApproval(path, configuredExecutable, out var error);
            return (captured, error);
        });
        if (PathOf(pane) != path || _config.GitExecutable != configuredExecutable)
        {
            return;
        }
        if (candidate is null)
        {
            ShowGitApprovalError(failure ?? "Git status unavailable: unsupported or unsafe repository.");
            return;
        }
        var snapshot = candidate.Snapshot;
        var message = remember
            ? "Remember Git status approval for this repository across restarts?\n\nRepository: {0}\nGit executable: {1}\nFingerprint: {2}\n\nApprove only a repository and Git installation you trust."
            : "Allow Git status for this repository until tfx closes?\n\nRepository: {0}\nGit executable: {1}\nFingerprint: {2}\n\nApprove only a repository and Git installation you trust.";
        if (!Confirm(Loc.F(message,
            snapshot.Root, candidate.Executable, snapshot.Fingerprint), Loc.T("Allow Git status"), defaultToCancel: true))
        {
            return;
        }
        if (await Task.Run(() => GitStatusReader.CaptureApproval(path, configuredExecutable)) != candidate ||
            PathOf(pane) != path || _config.GitExecutable != configuredExecutable)
        {
            ShowGitApprovalError("Git repository changed; approval required again.");
            return;
        }
        bool stored;
        lock (_gitApprovalLock)
        {
            stored = remember ? GitApprovalStore.Default.TryRemember(snapshot) : GitApprovalStore.Default.TryForget(snapshot.Root);
            if (stored)
            {
                _blockedPersistentRoots.Remove(snapshot.Root);
                _gitApprovals.Remove(snapshot.Root);
                if (!remember)
                {
                    _gitApprovals[snapshot.Root] = snapshot;
                }
            }
        }
        if (!stored)
        {
            ShowGitApprovalError("Git approval storage failed.");
            return;
        }
        if (_fileColumns.FirstOrDefault(column => column.Id == "Git") is { } gitColumn)
        {
            SetColumnVisibleInternal(gitColumn, true);
        }
        RefreshGitStatusForPane(Pane.Left);
        RefreshGitStatusForPane(Pane.Right);
    }

    private void ShowGitApprovalError(string message)
    {
        var localizedMessage = Loc.T(message);
        SetStatus(localizedMessage);
        new MessageDialog(Loc.T("Git status"), localizedMessage).ShowDialog();
    }

    private void RevokeGitApproval(GitTrustSnapshot approval, bool changed = false)
    {
        lock (_gitApprovalLock)
        {
            if (GetGitApproval(approval.Root, includeBlocked: true) != approval)
            {
                return;
            }
            _gitApprovals.Remove(approval.Root);
            if (!GitApprovalStore.Default.TryForget(approval.Root))
            {
                _blockedPersistentRoots[approval.Root] = approval;
                SetStatus(Loc.T("Git approval was disabled for this session, but could not be removed from disk."));
            }
            else if (changed)
            {
                _blockedPersistentRoots.Remove(approval.Root);
                SetStatus(Loc.T("Git repository changed; approval required again."));
            }
            else
            {
                _blockedPersistentRoots.Remove(approval.Root);
            }
        }
        RefreshGitStatusForPane(Pane.Left);
        RefreshGitStatusForPane(Pane.Right);
    }

    private async Task FetchGitStatusAsync(Pane pane)
    {
        var path = PathOf(pane);
        var configuredExecutable = _config.GitExecutable;
        CancelGitFetch(pane);
        var cts = new CancellationTokenSource();
        // Capture the token before handing it to the lambda: the lambda runs on
        // the thread pool after this method returns, and by then a rapid
        // re-navigation may have disposed `cts` — reading cts.Token at that
        // point throws ObjectDisposedException into an unobserved task.
        var token = cts.Token;
        if (pane == Pane.Left) _leftGitCts = cts;
        else _rightGitCts = cts;

        // Keep the existing watcher while navigating inside its repository.
        // An unrelated repository must not keep scheduling badge refreshes.
        var watcher = pane == Pane.Left ? _leftGitWatcher : _rightGitWatcher;
        if (watcher is not null && (string.IsNullOrEmpty(path) || ArchivePath.Contains(path)
            || MakeRelativeForGit(watcher.Path, path) is null))
        {
            DisposeGitWatcher(pane);
        }
        // Clearing status immediately prevents badges from a previous path.
        var hadStatus = GetGitStatus(pane) is not null;
        SetGitState(pane, null, null);
        if (hadStatus)
        {
            ClearGitBadges(pane);
            UpdateGitBranchText();
        }

        bool IsCurrent() => !token.IsCancellationRequested && PathOf(pane) == path &&
            _config.GitExecutable == configuredExecutable;

        try
        {
            var approval = await Task.Run(() => FindGitApproval(path, token: token), token);
            if (!IsCurrent())
                return;
            if (approval is null)
            {
                SetGitState(pane, null, null);
                DisposeGitWatcher(pane);
                return;
            }

            var root = approval.Root;
            SetGitState(pane, root, null);
            EnsureGitRootWatcher(pane, root);

            // Run off the UI thread: ReadAsync spawns `git status` and the
            // process spawn itself (before its first await) would otherwise run
            // synchronously on the caller. This handler is invoked on the UI
            // thread for every navigation, tab switch and external change.
            var result = await Task.Run(async () =>
            {
                var fetched = await GitStatusReader.ReadAsync(path, approval, configuredExecutable, process =>
                {
                    // Serialize process creation with the UI's revocation.
                    lock (_gitApprovalLock)
                    {
                        token.ThrowIfCancellationRequested();
                        if (GetGitApproval(root) != approval)
                            return false;
                        token.ThrowIfCancellationRequested();
                        return process.Start();
                    }
                }, token);
                token.ThrowIfCancellationRequested();
                // Directory aggregation can visit hundreds of thousands of paths.
                // Publish only after it is materialized on the worker thread.
                if (fetched.Status is { } status)
                {
                    using var trace = PerformanceTrace.Begin("Git directory badges");
                    _ = status.DirectoryBadges;
                }
                return fetched;
            }, token);
            if (!IsCurrent())
                return;
            if (!result.TrustValid)
            {
                RevokeGitApproval(approval, changed: true);
                return;
            }

            var currentApproval = await Task.Run(() => FindGitApproval(path, token: token), token);
            if (!IsCurrent() || !GitPathsEqual(GetGitRoot(pane), root))
                return;
            if (currentApproval != approval)
            {
                SetGitState(pane, null, null);
                DisposeGitWatcher(pane);
                return;
            }

            SetGitState(pane, root, result.Status);
            ApplyGitBadges(pane);
            UpdateGitBranchText();
            if (result.Status is null && WslGitPath.IsWslPath(root) && pane == ActivePane)
                SetStatus(Loc.T("Git status unavailable for this WSL folder."));
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }

    private void CancelGitFetch(Pane pane)
    {
        var existing = pane == Pane.Left ? _leftGitCts : _rightGitCts;
        existing?.Cancel();
        existing?.Dispose();
        if (pane == Pane.Left) _leftGitCts = null;
        else _rightGitCts = null;
    }

    /// <summary>
    /// Stamp each FileItem in the pane with its Git status badge, based on
    /// the cached working-copy status.
    /// </summary>
    private void ApplyGitBadges(Pane pane)
    {
        var items = ItemsOf(pane);
        var status = GetGitStatus(pane);
        var root = GetGitRoot(pane);

        if (status is null || root is null)
        {
            foreach (var item in items)
            {
                if (item.GitStatusText.Length != 0)
                {
                    item.GitStatusText = "";
                }
            }
            return;
        }

        foreach (var item in items)
        {
            if (item.IsParent)
            {
                item.GitStatusText = "";
                continue;
            }
            var rel = MakeRelativeForGit(root, item.FullPath);
            if (rel is null)
            {
                item.GitStatusText = "";
                continue;
            }

            if (item.IsDirectory)
            {
                // Aggregate: directory is "M" if any tracked descendant has a
                // worktree change, "?" if it contains untracked entries. The
                // per-status dictionary makes this an O(1) lookup per row.
                item.GitStatusText = rel.Length != 0
                    && status.DirectoryBadges.TryGetValue(rel.TrimEnd('/'), out var badge)
                        ? badge
                        : "";
            }
            else
            {
                item.GitStatusText = status.Files.TryGetValue(rel, out var s)
                    ? GitStatusParser.Badge(s)
                    : "";
            }
        }
    }

    private void ClearGitBadges(Pane pane)
    {
        foreach (var item in ItemsOf(pane))
        {
            if (item.GitStatusText.Length != 0)
            {
                item.GitStatusText = "";
            }
        }
    }

    private static string? MakeRelativeForGit(string root, string fullPath)
    {
        if (WslGitPath.Parse(root) is { } wslRoot)
            return WslGitPath.Parse(fullPath) is { } wslPath ? wslRoot.GetRelativePath(wslPath) : null;
        var rest = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(rest) || rest == ".."
            || rest.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }
        return rest == "." ? "" : rest.Replace('\\', '/');
    }

    private readonly Dictionary<Pane, (string Path, string? Branch)> _displayBranches = new();
    private readonly Dictionary<Pane, int> _branchReadGeneration = new();
    private readonly Dictionary<Pane, CancellationTokenSource> _branchReads = new();

    private static bool GitPathsEqual(string? left, string? right)
    {
        if (WslGitPath.IsWslPath(left) || WslGitPath.IsWslPath(right))
            return WslGitPath.Parse(left) is { } wslLeft && WslGitPath.Parse(right) is { } wslRight &&
                wslLeft.CanonicalPath == wslRight.CanonicalPath;
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private string? GetDisplayBranch(Pane pane) =>
        _displayBranches.TryGetValue(pane, out var entry) &&
        GitPathsEqual(entry.Path, PathOf(pane))
            ? entry.Branch ?? GetGitStatus(pane)?.Branch
            : GetGitStatus(pane)?.Branch;

    private async Task RefreshDisplayBranchAsync(Pane pane)
    {
        var path = PathOf(pane);
        var generation = _branchReadGeneration.GetValueOrDefault(pane) + 1;
        _branchReadGeneration[pane] = generation;
        if (_branchReads.Remove(pane, out var previous))
            previous.Cancel();
        using var read = new CancellationTokenSource();
        _branchReads[pane] = read;
        try
        {
            var branch = await Task.Run(() => WslGitPath.IsWslPath(path)
                ? WslGitStatusReader.ReadBranchAsync(path, read.Token)
                : Task.FromResult(GitTrustSnapshot.ReadBranch(path)), read.Token);
            if (read.IsCancellationRequested || _branchReadGeneration[pane] != generation || PathOf(pane) != path)
                return;
            _displayBranches[pane] = (path, branch);
            UpdatePaneFooter(pane);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_branchReads.GetValueOrDefault(pane) == read)
                _branchReads.Remove(pane);
        }
    }

    private void UpdateGitBranchText()
    {
        UpdatePaneFooter(Pane.Left);
        UpdatePaneFooter(Pane.Right);
    }

    // ---- Git-root watcher: refresh badges on repo-wide changes ----
    //
    // The pane's auto-refresh FileSystemWatcher (MainWindow.AutoRefresh) is
    // non-recursive and only covers the displayed folder, so edits in
    // subfolders (an IDE saving while a parent is displayed) and `git add` /
    // `git commit` from a terminal (which only touch `.git`) never re-fetched
    // `git status` — badges went stale until the next navigation. Each pane
    // gets a recursive watcher on its Git root that debounces into a
    // badge-only refresh (no folder reload).

    private static readonly TimeSpan GitWatchDebounce = TimeSpan.FromMilliseconds(500);
    private const long GitWatchMaxWaitMs = 2000;

    private FileSystemWatcher? _leftGitWatcher;
    private FileSystemWatcher? _rightGitWatcher;
    // Bumped every time EnsureGitRootWatcher/DisposeGitWatcher runs so a call
    // that resumes after its background hop can tell it has been superseded
    // (same pattern as UpdateWatcherForPane).
    private int _leftGitWatcherGeneration;
    private int _rightGitWatcherGeneration;
    private DispatcherTimer? _leftGitDebounceTimer;
    private DispatcherTimer? _rightGitDebounceTimer;
    private long _leftGitDebounceFirstKick;
    private long _rightGitDebounceFirstKick;
    private void InitializeGitWatch()
    {
        _leftGitDebounceTimer = new DispatcherTimer { Interval = GitWatchDebounce };
        _leftGitDebounceTimer.Tick += (_, _) =>
        {
            _leftGitDebounceTimer!.Stop();
            _leftGitDebounceFirstKick = 0;
            FireGitRefresh(Pane.Left);
        };

        _rightGitDebounceTimer = new DispatcherTimer { Interval = GitWatchDebounce };
        _rightGitDebounceTimer.Tick += (_, _) =>
        {
            _rightGitDebounceTimer!.Stop();
            _rightGitDebounceFirstKick = 0;
            FireGitRefresh(Pane.Right);
        };

        Activated += (_, _) =>
        {
            RefreshGitStatusForPane(Pane.Left);
            RefreshGitStatusForPane(Pane.Right);
        };
    }

    private void FireGitRefresh(Pane pane)
    {
        RefreshGitStatusForPane(pane);
    }

    private async void EnsureGitRootWatcher(Pane pane, string root)
    {
        var existing = pane == Pane.Left ? _leftGitWatcher : _rightGitWatcher;
        if (existing is not null && string.Equals(existing.Path, root, StringComparison.OrdinalIgnoreCase))
        {
            return; // still watching the same repo
        }

        var generation = pane == Pane.Left ? ++_leftGitWatcherGeneration : ++_rightGitWatcherGeneration;
        existing?.Dispose();
        SetGitWatcher(pane, null);

        // UNC / network shares: FSW is unreliable there (see UpdateWatcherForPane).
        // Badges then refresh on navigation/tab switch only, as before.
        if (IsLikelyNetworkPath(root))
        {
            return;
        }

        // Create on a background thread — recursive watcher setup on a large
        // tree or slow drive must not stall the UI during navigation.
        FileSystemWatcher? watcher;
        try
        {
            watcher = await Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(root))
                    {
                        return null;
                    }
                    return new FileSystemWatcher(root)
                    {
                        NotifyFilter = NotifyFilters.FileName
                            | NotifyFilters.DirectoryName
                            | NotifyFilters.LastWrite
                            | NotifyFilters.Size,
                        IncludeSubdirectories = true,
                        // Largest allowed buffer: a build touching thousands of
                        // files overflows the default 8KB immediately.
                        InternalBufferSize = 64 * 1024,
                    };
                }
                catch
                {
                    return null;
                }
            });
        }
        catch
        {
            return;
        }

        if (watcher is null)
        {
            return;
        }

        var currentGeneration = pane == Pane.Left ? _leftGitWatcherGeneration : _rightGitWatcherGeneration;
        if (generation != currentGeneration
            || !GitPathsEqual(GetGitRoot(pane), root))
        {
            watcher.Dispose();
            return;
        }

        FileSystemEventHandler change = (_, e) => OnGitWatchEvent(pane, root, generation, e.FullPath, e.ChangeType);
        watcher.Changed += change;
        watcher.Created += change;
        watcher.Deleted += change;
        watcher.Renamed += (_, e) =>
        {
            OnGitWatchEvent(pane, root, generation, e.OldFullPath, WatcherChangeTypes.Renamed);
            OnGitWatchEvent(pane, root, generation, e.FullPath, WatcherChangeTypes.Renamed);
        };
        // Buffer overflow means "an unknown number of things changed" — treat
        // it as a change rather than tearing the watcher down.
        watcher.Error += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (GetGitApproval(root) is { } approval)
            {
                RevokeGitApproval(approval, changed: true);
            }
        });

        try
        {
            watcher.EnableRaisingEvents = true;
        }
        catch
        {
            watcher.Dispose();
            return;
        }

        SetGitWatcher(pane, watcher);
    }

    /// <summary>Runs on the FSW callback thread — keep it allocation-light.</summary>
    private void OnGitWatchEvent(Pane pane, string root, int generation, string fullPath, WatcherChangeTypes changeType)
    {
        if (IsGitTrustRelevantChange(root, fullPath, changeType))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (GetGitApproval(root) is { } approval)
                {
                    RevokeGitApproval(approval, changed: true);
                }
            });
            return;
        }
        if (!IsGitBadgeRelevantChange(root, fullPath))
        {
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (generation == (pane == Pane.Left ? _leftGitWatcherGeneration : _rightGitWatcherGeneration))
                KickGitDebounce(pane);
        });
    }

    private static bool IsGitTrustRelevantChange(string root, string fullPath, WatcherChangeTypes changeType)
    {
        var metadata = Path.Combine(root, ".git");
        return fullPath.Equals(Path.Combine(metadata, "config"), StringComparison.OrdinalIgnoreCase)
            || fullPath.Equals(Path.Combine(metadata, "config.worktree"), StringComparison.OrdinalIgnoreCase)
            || fullPath.Equals(Path.Combine(metadata, "commondir"), StringComparison.OrdinalIgnoreCase)
            || fullPath.Equals(Path.Combine(metadata, "objects", "info", "alternates"), StringComparison.OrdinalIgnoreCase)
            || fullPath.Equals(Path.Combine(metadata, "objects", "info", "http-alternates"), StringComparison.OrdinalIgnoreCase)
            || (changeType != WatcherChangeTypes.Changed &&
                (fullPath.Equals(metadata, StringComparison.OrdinalIgnoreCase)
                    || fullPath.Equals(Path.Combine(metadata, "objects"), StringComparison.OrdinalIgnoreCase)
                    || fullPath.Equals(Path.Combine(metadata, "objects", "info"), StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Filters watcher events down to those that can change a badge or the
    /// branch label. Worktree paths always qualify; inside <c>.git</c> only
    /// <c>index</c> (stage/unstage), <c>HEAD</c> / <c>*_HEAD</c> and
    /// <c>refs/</c> (commit, branch switch, merge) matter. Object/pack writes,
    /// reflog appends and <c>*.lock</c> churn are noise. Note `git status`
    /// itself may rewrite <c>index</c> (stat-cache refresh) — that costs one
    /// extra fetch which converges immediately.
    /// </summary>
    private static bool IsGitBadgeRelevantChange(string root, string fullPath)
    {
        if (string.IsNullOrEmpty(fullPath))
        {
            return false;
        }

        var dotGit = Path.Combine(root, ".git");
        if (!fullPath.StartsWith(dotGit, StringComparison.OrdinalIgnoreCase))
        {
            return true; // ordinary worktree change
        }
        var rest = fullPath[dotGit.Length..];
        if (rest.Length > 0 && rest[0] != Path.DirectorySeparatorChar && rest[0] != Path.AltDirectorySeparatorChar)
        {
            return true; // ".github", ".gitignore", … — merely shares the prefix
        }

        var rel = rest.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
        if (rel.Length == 0)
        {
            return false; // the .git directory entry itself
        }
        if (rel.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (rel.StartsWith("objects/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("logs/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return rel.Equals("index", StringComparison.OrdinalIgnoreCase)
            || rel.Equals("HEAD", StringComparison.OrdinalIgnoreCase)
            || rel.EndsWith("_HEAD", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("refs/", StringComparison.OrdinalIgnoreCase);
    }

    private void KickGitDebounce(Pane pane)
    {
        if (!_windowActive)
        {
            // Activation refreshes both panes, including changes while inactive.
            return;
        }

        var timer = pane == Pane.Left ? _leftGitDebounceTimer : _rightGitDebounceTimer;
        if (timer is null)
        {
            return;
        }

        // Trailing debounce with a max wait, same rationale as KickDebounce:
        // a burst (build output, large checkout) must not postpone the refresh
        // forever.
        var now = Environment.TickCount64;
        var first = pane == Pane.Left ? _leftGitDebounceFirstKick : _rightGitDebounceFirstKick;
        if (first == 0)
        {
            if (pane == Pane.Left) _leftGitDebounceFirstKick = now;
            else _rightGitDebounceFirstKick = now;
        }
        else if (now - first > GitWatchMaxWaitMs)
        {
            timer.Stop();
            if (pane == Pane.Left) _leftGitDebounceFirstKick = 0;
            else _rightGitDebounceFirstKick = 0;
            FireGitRefresh(pane);
            return;
        }

        timer.Stop();
        timer.Start();
    }

    private void SetGitWatcher(Pane pane, FileSystemWatcher? watcher)
    {
        if (pane == Pane.Left)
        {
            _leftGitWatcher = watcher;
        }
        else
        {
            _rightGitWatcher = watcher;
        }
    }

    private void DisposeGitWatcher(Pane pane)
    {
        var existing = pane == Pane.Left ? _leftGitWatcher : _rightGitWatcher;
        if (existing is not null)
        {
            existing.EnableRaisingEvents = false;
            existing.Dispose();
        }
        SetGitWatcher(pane, null);
        // Supersede any EnsureGitRootWatcher still on its background hop.
        if (pane == Pane.Left) _leftGitWatcherGeneration++;
        else _rightGitWatcherGeneration++;

        var timer = pane == Pane.Left ? _leftGitDebounceTimer : _rightGitDebounceTimer;
        timer?.Stop();
        if (pane == Pane.Left)
        {
            _leftGitDebounceFirstKick = 0;
        }
        else
        {
            _rightGitDebounceFirstKick = 0;
        }
    }

    private void DisposeGitWatch()
    {
        CancelGitFetch(Pane.Left);
        CancelGitFetch(Pane.Right);
        foreach (var read in _branchReads.Values)
            read.Cancel();
        _branchReads.Clear();
        lock (_gitApprovalLock)
        {
            _gitApprovals.Clear();
        }
        DisposeGitWatcher(Pane.Left);
        DisposeGitWatcher(Pane.Right);
    }
}
