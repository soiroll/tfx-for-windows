using Xunit;

namespace Tfx.Tests;

public sealed class WindowsAccessFormatterTests
{
    [Theory]
    [InlineData(0x000001u, true, "r--", "R")]
    [InlineData(0x000002u, true, "-w-", "W")]
    [InlineData(0x000020u, true, "--x", "X")]
    [InlineData(0x000003u, true, "rw-", "RW")]
    [InlineData(0x000021u, true, "r-x", "RX")]
    [InlineData(0x000022u, true, "-wx", "WX")]
    [InlineData(0x000023u, true, "rwx", "RWX")]
    [InlineData(0x040003u, true, "rw-", "RW")]
    [InlineData(0x1f01ffu, true, "rwx", "Full")]
    [InlineData(0x0301bfu, true, "rwx", "Mod")]
    [InlineData(0x1301bfu, true, "rwx", "Mod")]
    [InlineData(0x010023u, true, "rwx", "RWX")] // R/W/X and Delete alone are not Modify.
    [InlineData(0x010000u, true, "---", "Other")]
    [InlineData(0x040000u, true, "---", "Other")]
    [InlineData(0x080000u, true, "---", "Other")]
    [InlineData(0x000004u, true, "---", "Other")]
    [InlineData(0x000006u, true, "-w-", "W")]
    [InlineData(0x000100u, true, "---", "Other")]
    [InlineData(0x100000u, true, "---", "Other")]
    [InlineData(0x000040u, true, "---", "Other")]
    [InlineData(0x010040u, true, "---", "Other")]
    [InlineData(0x000000u, true, "---", "None")]
    [InlineData(0x000001u, false, "---", "None")]
    public void FormatsEffectiveWindowsAccess(uint grantedAccess, bool allowed, string permission, string mode)
    {
        var formatted = WindowsAccessFormatter.Format(grantedAccess, allowed, false);
        Assert.Equal(permission, formatted.PermissionText);
        Assert.Equal(mode, formatted.ModeText);
        Assert.Equal($"{permission} {mode}", formatted.FormatAccess(false));
    }

    [Theory]
    [InlineData(0x040001u, false, "r-- R (Change ACL)")]
    [InlineData(0x010004u, false, "--- Other (Append, Delete)")]
    [InlineData(0x010004u, true, "--- Other (Create folders, Delete)")]
    [InlineData(0x010040u, true, "--- Other (Delete, Delete children)")]
    [InlineData(0x0301bfu, false, "rwx Mod (Delete)")]
    [InlineData(0x1f01ffu, false, "rwx Full (Delete, Change ACL, Take ownership)")]
    [InlineData(0x1f01ffu, true, "rwx Full (Create folders, Delete, Delete children, Change ACL, Take ownership)")]
    [InlineData(0x000000u, false, "--- None")]
    public void DetailsAreOnlyAppendedOnRequest(uint grantedAccess, bool isDirectory, string expected)
    {
        var formatted = WindowsAccessFormatter.Format(grantedAccess, true, isDirectory);
        Assert.DoesNotContain("(", formatted.FormatAccess(false));
        Assert.Equal(expected, formatted.FormatAccess(true));
    }

    [Fact]
    public void UnavailableAccessDoesNotClaimNoRights()
    {
        var unavailable = FilePermissionInfo.Unavailable;
        Assert.Equal("—", unavailable.PermissionText);
        Assert.Equal("—", unavailable.ModeText);
        Assert.Equal("—", unavailable.FormatAccess(false));
        Assert.Equal("—", unavailable.FormatAccess(true));
    }
}
