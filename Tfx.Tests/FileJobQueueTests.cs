using Tfx;
using Xunit;

namespace Tfx.Tests;

public class FileJobQueueTests
{
    [Fact]
    public void RunningAndWaitingAreBoundedAndReleaseInOrder()
    {
        var queue = new FileJobQueue<object>(1, 1);
        var first = new object();
        var second = new object();
        var third = new object();
        Assert.Equal(FileJobAdmission.Accepted, queue.Enqueue(first, [@"C:\one"]));
        Assert.Same(first, queue.TryStart());
        Assert.Equal(FileJobAdmission.Accepted, queue.Enqueue(second, [@"C:\two"]));
        Assert.Equal(FileJobAdmission.Full, queue.Enqueue(third, [@"C:\three"]));
        Assert.Null(queue.TryStart());
        Assert.True(queue.Complete(first));
        Assert.Same(second, queue.TryStart());
        Assert.True(queue.Complete(second));
        Assert.Equal(0, queue.RunningCount);
        Assert.Equal(0, queue.WaitingCount);
    }

    [Theory]
    [InlineData(@"C:\Root\child", @"c:\root")]
    [InlineData(@"C:\root", @"C:\ROOT\child")]
    [InlineData(@"\\?\UNC\host\share\folder", @"\\host\share\folder\child")]
    [InlineData(@"C:\", @"c:\child")]
    [InlineData(@"C:/root/", @"C:\root")]
    public void OverlappingScopesConflict(string first, string second)
    {
        var queue = new FileJobQueue<object>(1, 2);
        Assert.Equal(FileJobAdmission.Accepted, queue.Enqueue(new object(), [first]));
        Assert.NotNull(queue.TryStart());
        Assert.Equal(FileJobAdmission.Conflict, queue.Enqueue(new object(), [second]));
    }

    [Fact]
    public void WaitingScopeReservesPathsUntilCancelled()
    {
        var queue = new FileJobQueue<object>(1, 2);
        var waiting = new object();
        var candidate = new object();
        queue.Enqueue(new object(), [@"C:\root-a"]);
        queue.TryStart();
        Assert.Equal(FileJobAdmission.Accepted, queue.Enqueue(waiting, [@"C:\root-b", @"D:\target"]));
        Assert.Equal(FileJobAdmission.Conflict, queue.Enqueue(candidate, [@"d:\target\child"]));
        Assert.True(queue.CancelWaiting(waiting));
        Assert.Equal(FileJobAdmission.Accepted, queue.Enqueue(candidate, [@"d:\target\child"]));
    }
}
