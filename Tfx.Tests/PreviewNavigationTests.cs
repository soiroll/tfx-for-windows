using System.Text;
using Xunit;

namespace Tfx.Tests;

public class PreviewNavigationTests
{
    [Fact]
    public void OnlyThePendingHostDocumentMayNavigateOnce()
    {
        var navigation = new PreviewNavigation();
        var uri = Assert.IsType<string>(navigation.Prepare("<p>日本語</p>"));
        Assert.True(navigation.IsWaitingForStart);
        Assert.StartsWith("data:text/html;charset=utf-8;base64,", uri);
        Assert.StartsWith("<p>日本語</p>", Encoding.UTF8.GetString(
            Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..])));

        Assert.False(navigation.TryStart("about:blank", 1, false, true));
        Assert.False(navigation.TryStart("https://example.com", 2, false, true));
        Assert.False(navigation.TryStart("data:text/html,arbitrary", 3, false, true));
        Assert.False(navigation.TryStart(uri, 4, true, true));
        Assert.False(navigation.TryStart(uri, 5, false, false));
        Assert.True(navigation.TryStart(uri, 6, false, true));
        Assert.False(navigation.IsWaitingForStart);
        Assert.False(navigation.TryStart(uri, 7, false, true));
        Assert.False(navigation.TryComplete(7));
        Assert.True(navigation.TryComplete(6));
        Assert.False(navigation.TryComplete(6));
    }

    [Fact]
    public void ReplacingOrClearingPreviewRevokesEarlierNavigation()
    {
        var navigation = new PreviewNavigation();
        var first = Assert.IsType<string>(navigation.Prepare("same"));
        var second = Assert.IsType<string>(navigation.Prepare("same"));

        Assert.NotEqual(first, second);
        Assert.False(navigation.TryStart(first, 1, false, true));
        Assert.True(navigation.TryStart(second, 2, false, true));
        var third = Assert.IsType<string>(navigation.Prepare("same"));
        Assert.False(navigation.TryComplete(2));
        navigation.Reset();
        Assert.False(navigation.IsWaitingForStart);
        Assert.False(navigation.TryStart(third, 3, false, true));
    }

    [Fact]
    public void OversizeDocumentCannotBeAuthorized()
    {
        var navigation = new PreviewNavigation();
        var first = Assert.IsType<string>(navigation.Prepare("old"));

        Assert.Null(navigation.Prepare(new string('日', 1_000_000)));
        Assert.False(navigation.TryStart(first, 1, false, true));
    }
}
