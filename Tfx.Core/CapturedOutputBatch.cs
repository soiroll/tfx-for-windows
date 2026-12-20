using System.Text;

namespace Tfx;

/// <summary>Coalesces command output lines into ordered batches for a single UI consumer.</summary>
public sealed class CapturedOutputBatch
{
    private const int MaxBatchCharacters = 16 * 1024;
    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private bool _drainScheduled;
    private bool _stopped;

    /// <summary>Returns true when the caller must schedule a drain.</summary>
    public bool Enqueue(string line)
    {
        lock (_gate)
        {
            if (_stopped) return false;
            _lines.Enqueue(line);
            if (_drainScheduled) return false;
            _drainScheduled = true;
            return true;
        }
    }

    /// <summary>
    /// Takes one batch, including CRLF after every line. A line larger than the
    /// batch limit is sent whole so Unicode and terminal sequences stay intact.
    /// </summary>
    public string? TakeBatch(out bool hasMore)
    {
        lock (_gate)
        {
            if (_lines.Count == 0)
            {
                hasMore = false;
                _drainScheduled = false;
                return null;
            }

            var first = _lines.Dequeue();
            string result;
            if (!_lines.TryPeek(out var next) || next.Length > MaxBatchCharacters - first.Length - 4)
            {
                result = first + "\r\n";
            }
            else
            {
                var batch = new StringBuilder().Append(first).Append("\r\n");
                while (_lines.TryPeek(out var line) && line.Length <= MaxBatchCharacters - batch.Length - 2)
                    batch.Append(_lines.Dequeue()).Append("\r\n");
                result = batch.ToString();
            }

            hasMore = _lines.Count != 0;
            _drainScheduled = hasMore;
            return result;
        }
    }

    /// <summary>Discards pending output and ignores later callbacks after window closure.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            _lines.Clear();
            _drainScheduled = false;
        }
    }
}
