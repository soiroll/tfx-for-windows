using System.IO;
using System.Windows.Controls;

namespace Tfx;

public partial class MainWindow
{
    private sealed record FileJob(long Id, string Operation, string[] Sources, string? Destination,
        Func<bool> Execute, Action? OnCompleted, FileMovement? Movement, int HistoryLimit);

    private readonly FileJobQueue<FileJob> _fileJobs = new(maxRunning: 1, maxWaiting: 4);
    private readonly Queue<string> _fileJobHistory = new();
    private readonly Stack<ReversibleFileMove[]> _undoFileMoves = new();
    private readonly Stack<ReversibleFileMove[]> _redoFileMoves = new();
    private string? _fileHistoryPath;
    private long _nextFileJobId;
    private bool HasActiveFileJobs => _fileJobs.RunningCount + _fileJobs.WaitingCount > 0;

    private bool SubmitFileJob(string operation, IReadOnlyList<string> sources, string? destination,
        Func<bool> execute, Action? onCompleted = null, bool destructive = false, FileMovement? movement = null)
    {
        Dispatcher.VerifyAccess();
        var job = new FileJob(++_nextFileJobId, operation, sources.ToArray(), destination, execute, onCompleted,
            movement, _config.FileHistoryEnabled ? _config.FileHistoryMaxEntries : 0);
        // Path aliases (junctions, short names, mapped drives) cannot reliably
        // be identified by lexical comparison. Run one mutation at a time and
        // reject delayed destructive intent while another job has the slot.
        if (destructive && HasActiveFileJobs)
        {
            PublishFileJob(job, Loc.T("Rejected: wait for the current file operations before moving, deleting or renaming"));
            return false;
        }
        FileJobAdmission admission;
        try
        {
            IEnumerable<string> paths = destination is null ? job.Sources : job.Sources.Append(destination);
            if (movement is not null)
                paths = paths.Concat(movement.Items.Select(item => item.RequestedDestination).OfType<string>());
            admission = _fileJobs.Enqueue(job, paths.Select(Path.GetFullPath));
        }
        catch (Exception ex)
        {
            PublishFileJob(job, Loc.F("Rejected: {0}", ex.Message));
            return false;
        }
        if (admission != FileJobAdmission.Accepted)
        {
            PublishFileJob(job, Loc.T(admission == FileJobAdmission.Conflict
                ? "Rejected: another file operation touches the same path"
                : "Rejected: file operation queue is full"));
            return false;
        }
        PublishFileJob(job, Loc.T("Waiting"));
        StartWaitingFileJobs();
        return _fileJobs.Running.Contains(job) || _fileJobs.Waiting.Contains(job);
    }

    private void StartWaitingFileJobs()
    {
        while (_fileJobs.TryStart() is { } job)
        {
            try
            {
                var thread = new System.Threading.Thread(() => RunFileJob(job))
                {
                    IsBackground = true,
                    Name = $"tfx-file-op-{job.Id}"
                };
                thread.SetApartmentState(System.Threading.ApartmentState.STA);
                thread.Start();
            }
            catch (Exception ex)
            {
                _fileJobs.Complete(job);
                PublishFileJob(job, Loc.F("Could not start: {0}", ex.Message));
                continue;
            }
            PublishFileJob(job, Loc.T("Running"));
        }
    }

    private void RunFileJob(FileJob job)
    {
        string status;
        var completed = false;
        string? preparationError = null;
        try { job.Movement?.Prepare(); }
        catch (Exception ex)
        {
            preparationError = Loc.F("Could not record undo information: {0}", ex.Message);
        }
        try
        {
            completed = job.Execute();
            status = Loc.T(completed ? "Completed" : "Outcome unknown or incomplete");
        }
        catch (Exception ex)
        {
            status = Loc.F("Outcome unknown or incomplete: {0}", ex.Message);
        }
        if (preparationError is not null) status += " / " + preparationError;
        if (job.Movement is { } movement)
        {
            try { movement.Finish(completed); }
            catch (Exception ex)
            {
                movement.UndoBatch = null;
                status += " / " + Loc.F("Could not record undo information: {0}", ex.Message);
            }
            if (completed && (job.Operation is "Move" or "Rename") && movement.UndoBatch is null)
                status += " / " + Loc.T("Undo unavailable for this operation");
            if (job.HistoryLimit > 0)
            {
                try
                {
                    _fileHistoryPath ??= GetFileHistoryPath();
                    FileMoveHistoryLog.Append(_fileHistoryPath, movement.LogEntry(completed), job.HistoryLimit);
                }
                catch (Exception ex)
                {
                    // The filesystem operation may already have completed. A
                    // logging failure must be reported independently.
                    status += " / " + Loc.F("Move history write failed: {0}", ex.Message);
                }
            }
        }
        Dispatcher.BeginInvoke(() => FinishFileJob(job, status, completed));
    }

    private static string GetFileHistoryPath()
    {
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "tfx", "logs");
        var directory = PortableDataPaths.SelectDirectory(AppContext.BaseDirectory, "logs", fallback);
        return Path.Combine(directory, "file-moves.jsonl");
    }

    private void FinishFileJob(FileJob job, string status, bool completed)
    {
        ++_fileMutationRevision;
        try
        {
            UpdateFileMoveHistory(job, completed);
            if (completed) job.OnCompleted?.Invoke();
            var destinationFolder = job.Operation == "Rename" && job.Destination is not null
                ? Path.GetDirectoryName(job.Destination) : job.Destination;
            string[] reversedFolders = (job.Operation is "Undo" or "Redo") && job.Movement is { } movement
                ? movement.Items.Where(item => item.Destination is not null)
                    .Select(item => Path.GetDirectoryName(item.Destination!))
                    .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : [];
            var searchDestination = reversedFolders.FirstOrDefault(folder => FsHelpers.SamePath(folder, _subfolderSearchRoot));
            destinationFolder ??= searchDestination ?? reversedFolders.FirstOrDefault();
            // Preserve the existing paste/drop behavior when the destination
            // is the search root, and patch search rows for deletes/renames.
            RefreshPanesAfterShellOperation(job.Sources,
                job.Operation == "Rename" ? null : destinationFolder);
            RefreshFolderTreeNodes(job.Sources, destinationFolder ?? string.Empty);
            foreach (var folder in reversedFolders.Where(folder => !FsHelpers.SamePath(folder, destinationFolder ?? string.Empty)))
                RefreshFolderTreeNodes([], folder);
        }
        catch (Exception ex)
        {
            status += " / " + Loc.F("Refresh failed: {0}", ex.Message);
        }
        finally
        {
            _fileJobs.Complete(job);
            PublishFileJob(job, status);
            StartWaitingFileJobs();
        }
    }

    private void PublishFileJob(FileJob job, string status)
    {
        var message = $"#{job.Id} {Loc.T(job.Operation)} — {status}";
        _fileJobHistory.Enqueue(DescribeFileJob(job, status));
        while (_fileJobHistory.Count > 40) _fileJobHistory.Dequeue();
        FileJobStatusText.Text = Loc.F("File jobs ({0} running, {1} waiting): {2}",
            _fileJobs.RunningCount, _fileJobs.WaitingCount, message);
        FileJobStatusText.ToolTip = string.Join(Environment.NewLine,
            _fileJobs.Running.Select(j => DescribeFileJob(j, Loc.T("Running")))
                .Concat(_fileJobs.Waiting.Select(j => DescribeFileJob(j, Loc.T("Waiting"))))
                .Concat(_fileJobHistory.Reverse()));

        var menu = new ContextMenu();
        var undo = new MenuItem
        {
            Header = Loc.T("Undo file operation"), IsEnabled = !HasActiveFileJobs && _undoFileMoves.Count > 0,
            ToolTip = DescribeReverseBatch(_undoFileMoves)
        };
        undo.Click += (_, _) => UndoFileOperation();
        menu.Items.Add(undo);
        var redo = new MenuItem
        {
            Header = Loc.T("Redo file operation"), IsEnabled = !HasActiveFileJobs && _redoFileMoves.Count > 0,
            ToolTip = DescribeReverseBatch(_redoFileMoves)
        };
        redo.Click += (_, _) => RedoFileOperation();
        menu.Items.Add(redo);
        if (_fileJobs.WaitingCount > 0) menu.Items.Add(new Separator());
        foreach (var waiting in _fileJobs.Waiting)
        {
            var item = new MenuItem { Header = Loc.F("Cancel waiting file job #{0}", waiting.Id) };
            item.Click += (_, _) =>
            {
                if (_fileJobs.CancelWaiting(waiting))
                {
                    PublishFileJob(waiting, Loc.T("Cancelled before starting"));
                    StartWaitingFileJobs();
                }
            };
            menu.Items.Add(item);
        }
        FileJobStatusText.ContextMenu = menu;
    }

    private static string? DescribeReverseBatch(Stack<ReversibleFileMove[]> history) => history.TryPeek(out var batch)
        ? string.Join(Environment.NewLine, batch.Take(5).Select(item => $"{item.Destination} → {item.Source}"))
        : null;

    private static string DescribeFileJob(FileJob job, string status)
    {
        var sources = string.Join(", ", job.Sources.Take(5));
        if (job.Sources.Length > 5) sources += $" (+{job.Sources.Length - 5})";
        var destination = job.Destination is null ? "" : $" → {job.Destination}";
        return $"#{job.Id} {Loc.T(job.Operation)} — {status}\n{sources}{destination}";
    }

    private void UndoFileOperation() => ReverseFileOperation(redo: false);

    private void RedoFileOperation() => ReverseFileOperation(redo: true);

    private void ReverseFileOperation(bool redo)
    {
        if (HasActiveFileJobs)
        {
            FileJobStatusText.Text = Loc.T("Wait for the current file operations before undo or redo");
            return;
        }
        var history = redo ? _redoFileMoves : _undoFileMoves;
        if (!history.TryPeek(out var batch))
        {
            FileJobStatusText.Text = Loc.T(redo ? "No file operation to redo" : "No file operation to undo");
            return;
        }

        // A reversed batch stores the actual new snapshots. Reversing that
        // batch again implements redo with the same preflight and conflict checks.
        var operation = redo ? "Redo" : "Undo";
        var movement = new FileMovement(operation, batch.Select(item => (item.Destination, (string?)item.Source)), canPrepare: false);
        SubmitFileJob(operation, batch.Select(item => item.Destination).ToArray(), null, () =>
        {
            var completed = ReversibleFileMoves.Reverse(batch, movement.RecordMove, out var reversed,
                () => movement.ReversalStarted = true);
            movement.UndoBatch = reversed;
            return completed;
        }, destructive: true, movement: movement);
    }

    private void UpdateFileMoveHistory(FileJob job, bool completed)
    {
        var batch = job.Movement?.UndoBatch;
        if (job.Operation is "Undo" or "Redo")
        {
            if (completed && batch is not null)
            {
                var from = job.Operation == "Undo" ? _undoFileMoves : _redoFileMoves;
                var to = job.Operation == "Undo" ? _redoFileMoves : _undoFileMoves;
                from.Pop();
                to.Push(batch);
            }
            else if (job.Movement?.ReversalStarted == true)
            {
                // A reverse batch might have completed some of its moves. Its
                // previous stack state is no longer safe to use.
                _undoFileMoves.Clear();
                _redoFileMoves.Clear();
            }
            return;
        }

        if (batch is not null)
        {
            _undoFileMoves.Push(batch);
            _redoFileMoves.Clear();
            return;
        }

        // An operation with no safe inverse may have changed items referenced
        // by the existing history, including child paths of moved directories.
        var touched = (job.Destination is { } destination ? job.Sources.Append(destination) : job.Sources)
            .Concat(job.Movement?.Items.Select(item => item.Destination).OfType<string>() ?? Enumerable.Empty<string>()).ToArray();
        InvalidateFileMoveHistory(_undoFileMoves, touched);
        if (job.Movement is not null) _redoFileMoves.Clear();
        else InvalidateFileMoveHistory(_redoFileMoves, touched);
    }

    private static void InvalidateFileMoveHistory(Stack<ReversibleFileMove[]> history, string[] touched)
    {
        var retained = history.Where(batch => !batch.Any(item => touched.Any(path =>
            Overlaps(path, item.Source) || Overlaps(path, item.Destination)))).Reverse().ToArray();
        history.Clear();
        foreach (var batch in retained) history.Push(batch);
    }

    private static bool Overlaps(string first, string second) =>
        IsSameOrDescendantTreePath(first, second) || IsSameOrDescendantTreePath(second, first);

}
