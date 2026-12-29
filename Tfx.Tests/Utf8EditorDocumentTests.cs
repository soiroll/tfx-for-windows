using System.Text;
using Xunit;

namespace Tfx.Tests;

public sealed class Utf8EditorDocumentTests
{
    [Theory]
    [InlineData(false, "\n")]
    [InlineData(true, "\n")]
    [InlineData(false, "\r\n")]
    [InlineData(true, "\r\n")]
    public void PreservesBomAndLineEndings(bool hasBom, string newline)
    {
        var text = "日本語" + newline + "second" + newline;
        var bytes = (hasBom ? Encoding.UTF8.GetPreamble() : Array.Empty<byte>())
            .Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        var document = Assert.IsType<Utf8EditorDocument>(Utf8EditorDocument.TryDecode(bytes));
        Assert.Equal("日本語\nsecond\n", document.Text);
        Assert.Equal(bytes, document.Encode(document.Text));
        Assert.Equal(bytes, document.Encode("日本語\r\nsecond\r\n"));
    }

    [Fact]
    public void EnforcesInputLimit()
    {
        var bytes = Enumerable.Repeat((byte)'x', Utf8EditorDocument.MaxInputBytes + 1).ToArray();
        Assert.NotNull(Utf8EditorDocument.TryDecode(bytes.AsSpan(0, bytes.Length - 1)));
        Assert.Null(Utf8EditorDocument.TryDecode(bytes));
    }

    [Fact]
    public void RejectsLossyOrBinaryInput()
    {
        Assert.Null(Utf8EditorDocument.TryDecode(new byte[] { 0xff, 0xfe }));
        Assert.Null(Utf8EditorDocument.TryDecode(new byte[] { 0x00 }));
        Assert.Null(Utf8EditorDocument.TryDecode(Encoding.UTF8.GetBytes("a\r\nb\nc")));
        Assert.Null(Utf8EditorDocument.TryDecode(Encoding.UTF8.GetBytes("a\rb")));
    }
}
