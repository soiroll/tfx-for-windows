using Xunit;

namespace Tfx.Tests;

public sealed class PosixModeFormatterTests
{
    [Theory]
    [InlineData("644", "rw-r--r--", "644")]
    [InlineData("0", "---------", "000")]
    [InlineData("44", "---r--r--", "044")]
    [InlineData("4755", "rwsr-xr-x", "4755")]
    [InlineData("4644", "rwSr--r--", "4644")]
    [InlineData("2750", "rwxr-s---", "2750")]
    [InlineData("2640", "rw-r-S---", "2640")]
    [InlineData("1777", "rwxrwxrwt", "1777")]
    [InlineData("1666", "rw-rw-rwT", "1666")]
    [InlineData("7000", "--S--S--T", "7000")]
    public void FormatsPermissionsAndModeSeparately(string octal, string symbolic, string mode)
    {
        Assert.True(PosixModeFormatter.TryFormatMode(octal, out var formatted));
        Assert.Equal(symbolic, formatted.PermissionText);
        Assert.Equal(mode, formatted.ModeText);
        Assert.Equal($"{symbolic} {mode}", formatted.FormatAccess(false));
        Assert.Equal($"{symbolic} {mode}", formatted.FormatAccess(true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("10000")]
    [InlineData("888")]
    [InlineData("-1")]
    public void RejectsInvalidOctal(string octal)
    {
        Assert.False(PosixModeFormatter.TryFormatMode(octal, out var formatted));
        Assert.Same(FilePermissionInfo.Unavailable, formatted);
    }
}
