using System.Text;
using Xunit;

namespace Tfx.Tests;

public class TerminalCwdMarkerTests
{
    [Fact]
    public void DelayedReplyToPreviousRequestDoesNotMatch()
    {
        var previous = new TerminalCwdMarker();
        var current = new TerminalCwdMarker();
        var oldReply = $"{previous.Start}/old{previous.End}";

        Assert.Null(current.Extract(Encoding.UTF8.GetBytes(oldReply)));
        Assert.Equal("/current", current.Extract(Encoding.UTF8.GetBytes(
            $"{oldReply}{current.Start}/current{current.End}")));
    }

    [Theory]
    [InlineData("\"%CD%\"")]
    [InlineData("%s")]
    [InlineData("\" + $PWD.ProviderPath + \"")]
    public void EchoedPlaceholderDoesNotMatch(string placeholder)
    {
        var marker = new TerminalCwdMarker();
        var echo = $"{marker.Start}{placeholder}{marker.End}";
        Assert.Null(marker.Extract(Encoding.UTF8.GetBytes(echo)));
        Assert.Equal("/work", marker.Extract(Encoding.UTF8.GetBytes(
            $"{echo}\r\n{marker.Start}\"/work\"{marker.End}")));
    }

    [Fact]
    public void ReplyCanWrapInsideMarkersAndSpanMultipleReads()
    {
        var marker = new TerminalCwdMarker();
        var bytes = Encoding.UTF8.GetBytes($"{marker.Start.Insert(9, "\r\n\u001b[2;1H")}" +
            $"/作業{marker.End.Insert(7, "\u001b[0m\r\n")}");

        for (var length = 0; length < bytes.Length; length++)
            Assert.Null(marker.Extract(bytes.AsSpan(0, length)));
        Assert.Equal("/作業", marker.Extract(bytes));
    }
}
