using Xunit;

namespace Tfx.Tests;

public class RefreshRequestsTests
{
    [Fact]
    public void RequestsDuringRefreshAreCoalescedIntoOneFollowingRefresh()
    {
        var requests = new RefreshRequests();
        requests.Request();
        Assert.True(requests.TryBegin(false));
        requests.Request();
        requests.Request();
        Assert.False(requests.TryBegin(false));
        requests.Complete();
        Assert.True(requests.TryBegin(false));
        requests.Complete();
        Assert.False(requests.TryBegin(false));
    }

    [Fact]
    public void BlockedRefreshRetainsRequestUntilUnblocked()
    {
        var requests = new RefreshRequests();
        requests.Request();
        Assert.False(requests.TryBegin(true));
        Assert.True(requests.Pending);
        Assert.True(requests.TryBegin(false));
        Assert.False(requests.Pending);
    }
}
