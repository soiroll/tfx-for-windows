using System.IO;
using System.Runtime.InteropServices;

namespace Tfx;

internal static class FileKindReader
{
    internal static string Describe(FileSystemInfo info, string kind)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            // Query only reparse entries. FindFirstFile returns the entry's tag
            // without resolving or opening the link target.
            var path = info.FullName;
            if (path.Length >= 260 && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
                path = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
            var handle = FindFirstFile(path, out var data);
            if (handle != new IntPtr(-1))
            {
                FindClose(handle);
                kind = data.ReparseTag switch
                {
                    0xA000000C or 0xA000001D => Loc.T("S-link"),
                    0xA0000003 => Loc.T("Junction"),
                    _ => Loc.T("Reparse point"),
                };
            }
            else
            {
                kind = Loc.T("Reparse point");
            }
        }
        return FsHelpers.IsHidden(info) ? Loc.F("Hidden {0}", kind) : kind;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint SizeHigh;
        public uint SizeLow;
        public uint ReparseTag;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateFileName;
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindFirstFile(string path, out FindData data);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
