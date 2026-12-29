using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Tfx;

internal readonly record struct FileObjectId(ulong VolumeSerialNumber, Guid FileId);

internal static class WindowsFileIdentity
{
    // FILE_ID_INFO carries the complete 128-bit ID (including on ReFS).
    internal static FileObjectId ReadId(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 18 /* FileIdInfo */, out var info,
                (uint)Marshal.SizeOf<FileIdInfo>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return new FileObjectId(info.VolumeSerialNumber, info.FileId);
    }

    internal static bool IsOrdinarySingleLinkFile(SafeFileHandle handle)
    {
        var info = ReadInformation(handle);
        return (info.FileAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
            info.NumberOfLinks == 1;
    }

    internal static ByHandleFileInformation ReadInformation(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public Guid FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime { public uint Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ByHandleFileInformation
    {
        public FileAttributes FileAttributes;
        public FileTime CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int fileInformationClass,
        out FileIdInfo lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);
}
