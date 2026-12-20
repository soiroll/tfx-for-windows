using System.Text;
using Xunit;

namespace Tfx.Tests;

public class TerminalOutputFilterTests
{
    [Fact]
    public void PlainAndColoredOutputReuseTheInput()
    {
        var filter = new TerminalOutputFilter();
        var bytes = "plain\u001b[31mred\u001b[0m"u8.ToArray();
        Assert.Same(bytes, filter.Filter(bytes));
    }

    [Theory]
    [InlineData("\u001b]7;folder\a")]
    [InlineData("\u001b]9;9;\"folder\"\u001b\\")]
    public void CapturesDirectoryAtEveryChunkBoundary(string notification)
    {
        var input = Encoding.UTF8.GetBytes("a" + notification + "b");
        for (var split = 0; split <= input.Length; split++)
        {
            var filter = new TerminalOutputFilter();
            var first = filter.Filter(input[..split]);
            var second = filter.Filter(input[split..]);
            Assert.Equal("ab"u8.ToArray(), first.Concat(second).ToArray());
            Assert.Equal("folder", filter.CurrentDirectory);
        }
    }

    [Fact]
    public void PreservesOtherOscAndSplitColorSequences()
    {
        var filter = new TerminalOutputFilter();
        Assert.Empty(filter.Filter([0x1b]));
        Assert.Equal("\u001b[31m"u8.ToArray(), filter.Filter("[31m"u8.ToArray()));
        var title = "\u001b]0;title\a"u8.ToArray();
        Assert.Equal(title, filter.Filter(title));
        Assert.Null(filter.CurrentDirectory);
    }

    [Theory]
    [InlineData("\u001b]", "")]
    [InlineData("\u001b]9;9;private", "")]
    [InlineData("\u001b]7;file:///private", "")]
    [InlineData("\u001b]9;9", "")]
    [InlineData("\u001b]0;title", "\u001b]0;title")]
    [InlineData("\u001b", "\u001b")]
    public void FinishPreservesPartialVisibleEscapes(string input, string expected)
    {
        var filter = new TerminalOutputFilter();
        Assert.Empty(filter.Filter(Encoding.UTF8.GetBytes(input)));
        Assert.Equal(Encoding.UTF8.GetBytes(expected), filter.Finish());
        Assert.Empty(filter.Finish());
    }
}
