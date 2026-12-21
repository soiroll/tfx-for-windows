namespace Tfx;

/// <summary>Dispatcher-owned admission and execution slots for file mutations.</summary>
public sealed class FileJobQueue<T> where T : class
{
    private readonly int _maxRunning;
    private readonly int _maxWaiting;
    private readonly List<Entry> _running = [];
    private readonly List<Entry> _waiting = [];

    private sealed record Entry(T Job, string[] Paths);

    public FileJobQueue(int maxRunning, int maxWaiting)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRunning, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(maxWaiting);
        _maxRunning = maxRunning;
        _maxWaiting = maxWaiting;
    }

    public int RunningCount => _running.Count;
    public int WaitingCount => _waiting.Count;
    public IEnumerable<T> Waiting => _waiting.Select(entry => entry.Job);
    public IEnumerable<T> Running => _running.Select(entry => entry.Job);

    public FileJobAdmission Enqueue(T job, IEnumerable<string> paths)
    {
        var scope = paths.Select(NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_running.Concat(_waiting).Any(entry =>
            entry.Paths.Any(existing => scope.Any(path => Overlaps(existing, path)))))
        {
            return FileJobAdmission.Conflict;
        }
        if (_running.Count + _waiting.Count >= _maxRunning + _maxWaiting)
        {
            return FileJobAdmission.Full;
        }
        _waiting.Add(new Entry(job, scope));
        return FileJobAdmission.Accepted;
    }

    public T? TryStart()
    {
        if (_running.Count >= _maxRunning || _waiting.Count == 0)
            return null;
        var entry = _waiting[0];
        _waiting.RemoveAt(0);
        _running.Add(entry);
        return entry.Job;
    }

    public bool CancelWaiting(T job) => _waiting.RemoveAll(entry => ReferenceEquals(entry.Job, job)) > 0;
    public bool Complete(T job) => _running.RemoveAll(entry => ReferenceEquals(entry.Job, job)) > 0;

    private static string NormalizePath(string path)
    {
        path = path.Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            path = path[4..];
        return path.TrimEnd('\\');
    }

    private static bool Overlaps(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ||
        first.StartsWith(second + "\\", StringComparison.OrdinalIgnoreCase) ||
        second.StartsWith(first + "\\", StringComparison.OrdinalIgnoreCase);
}

public enum FileJobAdmission { Accepted, Conflict, Full }
