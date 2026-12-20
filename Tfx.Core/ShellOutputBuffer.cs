using System.Threading.Channels;

namespace Tfx;

/// <summary>
/// Ordered, bounded output from one ConPTY reader to one UI consumer.
/// Each entry retains its filtered read boundary for cwd marker processing.
/// </summary>
public sealed class ShellOutputBuffer
{
    private const int MaxBatchBytes = 64 * 1024;
    private readonly Channel<byte[]> _chunks = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(128) { SingleWriter = true, SingleReader = true });
    private readonly TerminalOutputFilter _filter = new();

    public string? CurrentDirectory => _filter.CurrentDirectory;

    // Only the dedicated pipe reader calls this. Backpressure never blocks UI.
    public void Write(byte[] data) => Enqueue(_filter.Filter(data));

    private void Enqueue(byte[] visible)
    {
        if (visible.Length == 0) return;
        try
        {
            // The full-mode policy is Wait, so every byte is kept in order.
            // Completing the channel on abort releases a pending write.
            _chunks.Writer.WriteAsync(visible).AsTask().GetAwaiter().GetResult();
        }
        catch (ChannelClosedException) { }
    }

    public void Complete()
    {
        Enqueue(_filter.Finish());
        _chunks.Writer.TryComplete();
    }

    public void Stop() => _chunks.Writer.TryComplete();

    public void Fail(Exception failure) => _chunks.Writer.TryComplete(failure);

    public ValueTask<bool> WaitToReadAsync() => _chunks.Reader.WaitToReadAsync();

    /// <summary>Take at most one batch, retaining read boundaries.</summary>
    public IReadOnlyList<byte[]> TakeBatch()
    {
        var chunks = new List<byte[]>();
        var bytes = 0;
        while (_chunks.Reader.TryPeek(out var next)
            && (chunks.Count == 0 || next.Length <= MaxBatchBytes - bytes)
            && _chunks.Reader.TryRead(out var chunk))
        {
            chunks.Add(chunk);
            bytes += chunk.Length;
        }
        return chunks;
    }
}
