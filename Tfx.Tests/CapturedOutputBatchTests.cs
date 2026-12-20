using Xunit;

namespace Tfx.Tests;

public class CapturedOutputBatchTests
{
    [Fact]
    public void CoalescesHeadersLinesAndExitSeparatorsInEnqueueOrder()
    {
        var output = new CapturedOutputBatch();
        Assert.True(output.Enqueue("$ first"));
        Assert.False(output.Enqueue("stdout"));
        Assert.False(output.Enqueue("$ second"));
        Assert.False(output.Enqueue("stderr"));
        Assert.False(output.Enqueue(""));
        Assert.False(output.Enqueue("second output"));
        Assert.False(output.Enqueue(""));

        Assert.Equal("$ first\r\nstdout\r\n$ second\r\nstderr\r\n\r\nsecond output\r\n\r\n",
            output.TakeBatch(out var hasMore));
        Assert.False(hasMore);
        Assert.True(output.Enqueue("later"));
        Assert.Equal("later\r\n", output.TakeBatch(out hasMore));
        Assert.False(hasMore);
    }

    [Fact]
    public void BoundsBatchesWithoutSplittingOrDroppingOversizedLines()
    {
        var output = new CapturedOutputBatch();
        var fullBatchLine = new string('x', 16 * 1024 - 2);
        var oversizedLine = new string('y', 16 * 1024) + "😀";
        Assert.True(output.Enqueue(fullBatchLine));
        Assert.False(output.Enqueue(oversizedLine));

        Assert.Equal(fullBatchLine + "\r\n", output.TakeBatch(out var hasMore));
        Assert.True(hasMore);
        Assert.False(output.Enqueue("tail"));
        Assert.Equal(oversizedLine + "\r\n", output.TakeBatch(out hasMore));
        Assert.True(hasMore);
        Assert.Equal("tail\r\n", output.TakeBatch(out hasMore));
        Assert.False(hasMore);
    }

    [Fact]
    public void ConcurrentProducersScheduleOneDrainAndPreserveTheirLineOrder()
    {
        var output = new CapturedOutputBatch();
        int scheduled = 0;
        Parallel.For(0, 4, producer =>
        {
            for (int line = 0; line < 100; line++)
            {
                if (output.Enqueue($"{producer}:{line}")) Interlocked.Increment(ref scheduled);
            }
        });

        Assert.Equal(1, scheduled);
        var batch = output.TakeBatch(out var hasMore);
        Assert.False(hasMore);
        Assert.NotNull(batch);
        var lines = batch.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(400, lines.Length);
        for (int producer = 0; producer < 4; producer++)
        {
            Assert.Equal(Enumerable.Range(0, 100).Select(line => $"{producer}:{line}"),
                lines.Where(line => line.StartsWith($"{producer}:", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void StopDiscardsQueuedLinesAndRejectsLaterCallbacks()
    {
        var output = new CapturedOutputBatch();
        Assert.True(output.Enqueue("pending"));
        output.Stop();
        Assert.False(output.Enqueue("after close"));
        Assert.Null(output.TakeBatch(out var hasMore));
        Assert.False(hasMore);
    }
}
