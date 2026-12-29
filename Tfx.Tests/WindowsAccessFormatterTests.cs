using Xunit;

namespace Tfx.Tests;

public sealed class WindowsAccessFormatterTests
{
    [Theory]
    [InlineData(0x000001u, true, false, "R")]
    [InlineData(0x000002u, true, false, "W")]
    [InlineData(0x000020u, true, false, "X")]
    [InlineData(0x000003u, true, false, "RW")]
    [InlineData(0x000021u, true, false, "RX")]
    [InlineData(0x000022u, true, false, "WX")]
    [InlineData(0x000023u, true, false, "RWX")]
    [InlineData(0x040003u, true, false, "RW")]
    [InlineData(0x1f01ffu, true, false, "Full")]
    [InlineData(0x0301bfu, true, false, "RWX")]
    [InlineData(0x010000u, true, false, "None")]
    [InlineData(0x040000u, true, false, "None")]
    [InlineData(0x080000u, true, false, "None")]
    [InlineData(0x000004u, true, false, "None")]
    [InlineData(0x000004u, true, true, "None")]
    [InlineData(0x000006u, true, true, "W")]
    [InlineData(0x000100u, true, false, "None")]
    [InlineData(0x100000u, true, false, "None")]
    [InlineData(0x000040u, true, true, "None")]
    [InlineData(0x010040u, true, true, "None")]
    [InlineData(0x000040u, true, false, "None")]
    [InlineData(0x000000u, true, false, "None")]
    [InlineData(0x000001u, false, false, "None")]
    public void FormatsEffectiveWindowsAccess(uint grantedAccess, bool allowed, bool isDirectory, string expected)
    {
        Assert.Equal(expected, WindowsAccessFormatter.Format(grantedAccess, allowed, isDirectory));
    }
}
