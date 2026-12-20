using Xunit;

namespace Tfx.Tests;

public class ShellOutputBufferTests
{
    [Fact]
    public async Task CompletionDrainsOrderedBatchesWithReadBoundaries()
    {
        var output = new ShellOutputBuffer();
        var expected = Enumerable.Range(0, 65)
            .Select(i => Enumerable.Repeat((byte)(i + 32), 4096).ToArray()).ToArray();
        foreach (var chunk in expected) output.Write(chunk);
        output.Complete();

        var actual = new List<byte[]>();
        while (await output.WaitToReadAsync())
        {
            var batch = output.TakeBatch();
            Assert.InRange(batch.Sum(chunk => chunk.Length), 1, 64 * 1024);
            actual.AddRange(batch);
        }
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
            Assert.Same(expected[i], actual[i]);
    }

    [Fact]
    public async Task StopReleasesBackpressuredReader()
    {
        var output = new ShellOutputBuffer();
        for (var i = 0; i < 128; i++) output.Write([1]);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(() =>
        {
            entered.TrySetResult(true);
            output.Write([2]);
        });

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(writer.IsCompleted);
        output.Stop();
        await writer.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(128, output.TakeBatch().Count);
        Assert.False(await output.WaitToReadAsync());
    }

    [Fact]
    public async Task CompletionFlushesFinalPartialVisibleEscape()
    {
        var output = new ShellOutputBuffer();
        output.Write("first\u001b]9;9;folder\a"u8.ToArray());
        output.Write([0x1b]);
        output.Complete();
        Assert.True(await output.WaitToReadAsync());
        Assert.Equal("folder", output.CurrentDirectory);
        Assert.Equal("first\u001b"u8.ToArray(), output.TakeBatch().SelectMany(chunk => chunk).ToArray());
        Assert.False(await output.WaitToReadAsync());
        Assert.Null(new ShellOutputBuffer().CurrentDirectory);
    }

    [Fact]
    public async Task ReadFailureDrainsQueuedOutputThenReportsTheError()
    {
        var output = new ShellOutputBuffer();
        output.Write("before failure"u8.ToArray());
        output.Fail(new IOException("pipe failure"));

        Assert.True(await output.WaitToReadAsync());
        Assert.Equal("before failure"u8.ToArray(), output.TakeBatch().SelectMany(chunk => chunk).ToArray());
        await Assert.ThrowsAsync<IOException>(async () => await output.WaitToReadAsync());
    }
}
