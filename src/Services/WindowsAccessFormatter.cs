namespace Tfx;

/// <summary>Summarizes the current process token's effective Windows access.</summary>
internal static class WindowsAccessFormatter
{
    internal static string Format(uint grantedAccess, bool accessAllowed, bool isDirectory)
    {
        if (!accessAllowed) return "None";
        if ((grantedAccess & 0x1f01ff) == 0x1f01ff) return "Full";
        var label = ((grantedAccess & 1) != 0 ? "R" : "")
            + ((grantedAccess & 2) != 0 ? "W" : "")
            + ((grantedAccess & 32) != 0 ? "X" : "");
        return label.Length == 0 ? "None" : label;
    }
}
