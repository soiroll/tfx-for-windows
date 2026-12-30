namespace Tfx;

/// <summary>Summarizes the current process token's effective Windows access.</summary>
internal static class WindowsAccessFormatter
{
    private const uint ReadData = 0x000001;
    private const uint WriteData = 0x000002;
    private const uint AppendData = 0x000004;
    private const uint ExecuteFile = 0x000020;
    private const uint DeleteChild = 0x000040;
    private const uint Delete = 0x010000;
    private const uint ReadControl = 0x020000;
    private const uint ChangePermissions = 0x040000;
    private const uint TakeOwnership = 0x080000;
    private const uint Modify = 0x0301bf;
    internal const uint FullAccess = 0x1f01ff;

    internal static FilePermissionInfo Format(uint grantedAccess, bool accessAllowed, bool isDirectory)
    {
        if (!accessAllowed) grantedAccess = 0;
        var read = (grantedAccess & ReadData) != 0;
        var write = (grantedAccess & WriteData) != 0;
        var execute = (grantedAccess & ExecuteFile) != 0;
        var permission = string.Concat(read ? 'r' : '-', write ? 'w' : '-', execute ? 'x' : '-');

        var mode = (grantedAccess & FullAccess) == FullAccess ? "Full"
            : (grantedAccess & Modify) == Modify ? "Mod"
            : (read || write || execute) ? (read ? "R" : "") + (write ? "W" : "") + (execute ? "X" : "")
            : grantedAccess == 0 ? "None" : "Other";

        return new(permission, mode, grantedAccess, isDirectory);
    }

    // The same access check supplies both the summary and these optional
    // labels. Build them only when rendering a detailed preview.
    internal static string FormatDetails(uint grantedAccess, bool isDirectory)
    {
        var labels = new List<string>();
        if ((grantedAccess & AppendData) != 0)
        {
            if (isDirectory) labels.Add("Create folders");
            else if ((grantedAccess & WriteData) == 0) labels.Add("Append");
        }
        if ((grantedAccess & Delete) != 0) labels.Add("Delete");
        if (isDirectory && (grantedAccess & DeleteChild) != 0) labels.Add("Delete children");
        if ((grantedAccess & ReadControl) != 0 && (grantedAccess & ReadData) == 0) labels.Add("Read ACL");
        if ((grantedAccess & ChangePermissions) != 0) labels.Add("Change ACL");
        if ((grantedAccess & TakeOwnership) != 0) labels.Add("Take ownership");

        const uint attributeRights = 0x000198;
        const uint synchronize = 0x100000;
        var knownRights = ReadData | WriteData | AppendData | ExecuteFile | DeleteChild | Delete | ReadControl |
                          ChangePermissions | TakeOwnership | attributeRights | synchronize;
        if ((grantedAccess & attributeRights) != 0 && (grantedAccess & (ReadData | WriteData | ExecuteFile)) == 0)
            labels.Add("Attributes");
        if ((grantedAccess & ~knownRights) != 0 ||
            (labels.Count == 0 && grantedAccess != 0 && (grantedAccess & (ReadData | WriteData | ExecuteFile)) == 0))
            labels.Add("Special");
        return string.Join(", ", labels);
    }
}
