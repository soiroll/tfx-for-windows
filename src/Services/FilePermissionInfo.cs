namespace Tfx;

internal sealed record FilePermissionInfo(string PermissionText, string ModeText,
    uint? WindowsGrantedAccess = null, bool IsDirectory = false)
{
    internal static FilePermissionInfo Unavailable { get; } = new("—", "—");

    internal string FormatAccess(bool showDetails)
    {
        if (this == Unavailable) return "—";
        var text = $"{PermissionText} {ModeText}";
        if (showDetails && WindowsGrantedAccess is uint access)
        {
            var details = WindowsAccessFormatter.FormatDetails(access, IsDirectory);
            if (details.Length > 0) text += $" ({details})";
        }
        return text;
    }
}
