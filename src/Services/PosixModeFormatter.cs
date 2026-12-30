namespace Tfx;

internal static class PosixModeFormatter
{
    internal static bool TryFormatMode(string value, out FilePermissionInfo permission)
    {
        permission = FilePermissionInfo.Unavailable;
        if (!TryParseMode(value, out var number)) return false;
        var mode = value.PadLeft(3, '0');
        var display = new char[9];
        for (var group = 0; group < 3; group++)
        {
            var bits = (number >> ((2 - group) * 3)) & 7;
            display[group * 3] = (bits & 4) != 0 ? 'r' : '-';
            display[group * 3 + 1] = (bits & 2) != 0 ? 'w' : '-';
            var special = (number & (1 << (11 - group))) != 0;
            display[group * 3 + 2] = special
                ? (group == 2 ? ((bits & 1) != 0 ? 't' : 'T') : ((bits & 1) != 0 ? 's' : 'S'))
                : (bits & 1) != 0 ? 'x' : '-';
        }
        permission = new(new string(display), mode);
        return true;
    }

    internal static bool TryParseMode(string value, out int mode)
    {
        mode = 0;
        if (value.Length is < 1 or > 4) return false;
        foreach (var digit in value)
        {
            if (digit is < '0' or > '7') return false;
            mode = (mode << 3) | (digit - '0');
        }
        return true;
    }
}
