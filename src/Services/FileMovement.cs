namespace Tfx;

/// <summary>Per-item observations for one queued move, rename or reversal.</summary>
internal sealed class FileMovement
{
    private const uint NonReversibleTransferFlags = 0x1 | 0x2 | 0x400; // rename collision, overwrite/merge, copy-delete
    private readonly FileMoveLogItem[] _items;
    private readonly ReversibleFileMove?[] _candidates;
    private readonly bool _canPrepare;

    internal FileMovement(string operation, IEnumerable<(string Source, string? Destination)> items, bool canPrepare)
    {
        Operation = operation;
        _items = items.Select(item => new FileMoveLogItem(item.Source, item.Destination, null, "unknown")).ToArray();
        _candidates = new ReversibleFileMove?[_items.Length];
        _canPrepare = canPrepare;
    }

    internal string Operation { get; }
    internal IReadOnlyList<FileMoveLogItem> Items => _items;
    internal ReversibleFileMove[]? UndoBatch { get; set; }
    internal bool ReversalStarted { get; set; }

    internal void Prepare()
    {
        if (!_canPrepare) return;
        // Multiple selections with the same basename can collide even if the
        // target folder is initially empty. Reject the entire reversal batch.
        if (_items.Select(item => item.RequestedDestination).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _items.Length)
            return;
        for (var index = 0; index < _items.Length; index++)
        {
            var item = _items[index];
            if (item.RequestedDestination is not null)
                _candidates[index] = ReversibleFileMoves.Prepare(item.Source, item.RequestedDestination);
        }
    }

    internal void RecordShellMove(int index, int result, string? destination, uint flags)
    {
        if (result != 0 || (flags & NonReversibleTransferFlags) != 0)
            _candidates[index] = null;
        var status = result == 0 && destination is not null ? "moved" : result < 0 ? "failed" : "unknown";
        _items[index] = _items[index] with { Destination = destination, Result = status, HResult = result };
    }

    internal void RecordMove(int index, string destination) =>
        _items[index] = _items[index] with { Destination = destination, Result = "moved" };

    internal void Finish(bool completed)
    {
        if (!completed || !_canPrepare) return;
        var batch = new List<ReversibleFileMove>();
        for (var index = 0; index < _items.Length; index++)
        {
            var item = _items[index];
            var confirmed = item.Result == "moved" ? ReversibleFileMoves.Confirm(_candidates[index], item.Destination) : null;
            if (confirmed is null) return;
            batch.Add(confirmed);
        }
        if (batch.Count > 0) UndoBatch = batch.ToArray();
    }

    internal FileMoveLogEntry LogEntry(bool completed) =>
        new(DateTimeOffset.Now, Operation, completed && _items.All(item => item.Result == "moved")
            ? "completed" : "unknown-or-incomplete", _items);
}
