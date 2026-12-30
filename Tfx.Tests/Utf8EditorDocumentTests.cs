using System.Text;
using Xunit;

namespace Tfx.Tests;

public sealed class Utf8EditorDocumentTests
{
    [Theory]
    [InlineData("", "", true)]
    [InlineData("", "\r", false)]
    [InlineData("\n", "", false)]
    [InlineData("one\ntwo\n", "one\r\ntwo\r\n", true)]
    [InlineData("one\ntwo\n", "one\rtwo\r", true)]
    [InlineData("\n\n\n", "\r\r\n\n", true)]
    [InlineData("a\nb\nc\n", "a\r\nb\rc\n", true)]
    [InlineData("日本語\n😀\n", "日本語\r\n😀\r", true)]
    [InlineData("a\n😀", "a\r\n😃", false)]
    [InlineData("a\nb", "x\r\nb", false)]
    [InlineData("a\nb", "a\r\nc", false)]
    [InlineData("a\nb", "a\r\nb\n", false)]
    [InlineData("a\nb\n", "a\r\nb", false)]
    [InlineData("a", "a\r\n", false)]
    [InlineData("abc", "abc", true)]
    [InlineData("abc", "abx", false)]
    public void ComparesNormalizedText(string normalized, string text, bool equal)
    {
        Assert.Equal(equal, Utf8EditorDocument.EqualsNormalized(normalized, text));
    }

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
