using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Tfx;

internal sealed record FileMoveSnapshot(FileObjectId Id, FileAttributes Attributes, long Size,
    long LastWriteTime, long CreationTime, uint LinkCount);

internal sealed record ReversibleFileMove(string Source, string Destination, FileObjectId SourceParent,
    FileObjectId DestinationParent, FileMoveSnapshot Snapshot)
{
    internal ReversibleFileMove Reverse(FileMoveSnapshot snapshot) =>
        new(Destination, Source, DestinationParent, SourceParent, snapshot);
}

/// <summary>Identity checks for ordinary same-volume file moves.</summary>
internal static class ReversibleFileMoves
{
    internal static ReversibleFileMove? Prepare(string source, string destination)
    {
        try
        {
            if (!IsOrdinaryLocalPath(source) || !IsOrdinaryLocalPath(Path.GetDirectoryName(destination)!) ||
                string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) || PathExists(destination))
                return null;

            using var sourceHandle = Open(source, false);
            using var sourceParent = Open(Path.GetDirectoryName(source)!, false);
            using var destinationParent = Open(Path.GetDirectoryName(destination)!, false);
            var snapshot = ReadSnapshot(sourceHandle);
            var sourceParentId = WindowsFileIdentity.ReadId(sourceParent);
            var destinationParentId = WindowsFileIdentity.ReadId(destinationParent);
            if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase) &&
                snapshot.Id.VolumeSerialNumber == sourceParentId.VolumeSerialNumber &&
                snapshot.Id.VolumeSerialNumber == destinationParentId.VolumeSerialNumber &&
                IsOrdinary(snapshot))
                return new(source, destination, sourceParentId, destinationParentId, snapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException) { }
        return null;
    }

    internal static ReversibleFileMove? Confirm(ReversibleFileMove? candidate, string? actualDestination)
    {
        if (candidate is null || !string.Equals(candidate.Destination, actualDestination, StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            if (PathExists(candidate.Source) || !IsOrdinaryLocalPath(candidate.Destination)) return null;
            using var moved = Open(candidate.Destination, false);
            using var sourceParent = Open(Path.GetDirectoryName(candidate.Source)!, false);
            using var destinationParent = Open(Path.GetDirectoryName(candidate.Destination)!, false);
            var snapshot = ReadSnapshot(moved);
            if (snapshot == candidate.Snapshot &&
                WindowsFileIdentity.ReadId(sourceParent) == candidate.SourceParent &&
                WindowsFileIdentity.ReadId(destinationParent) == candidate.DestinationParent)
                return candidate with { Snapshot = snapshot };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException) { }
        return null;
    }

    /// <summary>
    /// Preflights every item, holding the verified source and destination parent handles until
    /// the batch finishes. Renaming by handle moves the checked object and refuses overwrites,
    /// including when another process creates a destination after the preflight.
    /// </summary>
    internal static bool Reverse(IReadOnlyList<ReversibleFileMove> moves,
        Action<int, string> onMoved, out ReversibleFileMove[] reversed, Action? onMutationStarting = null)
    {
        reversed = [];
        var pending = new List<(SafeFileHandle Item, SafeFileHandle Parent)>();
        var handles = new List<SafeFileHandle>();
        var result = new List<ReversibleFileMove>();
        try
        {
            foreach (var move in moves)
            {
                if (!IsOrdinaryLocalPath(move.Destination) ||
                    !IsOrdinaryLocalPath(Path.GetDirectoryName(move.Source)!) || PathExists(move.Source))
                    throw new IOException("A move source or destination has changed.");

                var item = Open(move.Destination, true);
                handles.Add(item);
                var parent = Open(Path.GetDirectoryName(move.Source)!, false, lockDirectory: true);
                handles.Add(parent);
                var currentParent = Open(Path.GetDirectoryName(move.Destination)!, false, lockDirectory: true);
                handles.Add(currentParent);
                if (ReadSnapshot(item) != move.Snapshot ||
                    WindowsFileIdentity.ReadId(parent) != move.SourceParent ||
                    WindowsFileIdentity.ReadId(currentParent) != move.DestinationParent)
                    throw new IOException("A move source or destination has changed.");
                pending.Add((item, parent));
            }

            onMutationStarting?.Invoke();
            for (var index = 0; index < moves.Count; index++)
            {
                var move = moves[index];
                var (item, parent) = pending[index];
                RenameByHandle(item, parent, Path.GetFileName(move.Source));
                onMoved(index, move.Source);
                result.Add(move.Reverse(ReadSnapshot(item)));
            }
            reversed = result.ToArray();
            return true;
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
        }
    }

    private static bool IsOrdinary(FileMoveSnapshot snapshot) =>
        (snapshot.Attributes & FileAttributes.ReparsePoint) == 0 && snapshot.LinkCount == 1;

    private static bool IsOrdinaryLocalPath(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is null || root.Length != 3 || root[1] != ':' ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;

        // Refuse junctions/symlinks and mount points in the entire path. The
        // reverse operation likewise validates the actual opened parent IDs.
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    private static bool PathExists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static SafeFileHandle Open(string path, bool forRename, bool lockDirectory = false)
    {
        const uint readAttributes = 0x80;
        const uint listDirectory = 0x1;
        const uint traverse = 0x20;
        const uint delete = 0x10000;
        const uint backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000;
        var share = forRename ? FileShare.Read : FileShare.ReadWrite | (lockDirectory ? FileShare.None : FileShare.Delete);
        var access = readAttributes | (forRename ? delete : 0) | (lockDirectory ? listDirectory | traverse : 0);
        var handle = CreateFile(path, access, share, IntPtr.Zero,
            FileMode.Open, backupSemantics | openReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        throw new Win32Exception(error);
    }

    private static FileMoveSnapshot ReadSnapshot(SafeFileHandle handle)
    {
        var info = WindowsFileIdentity.ReadInformation(handle);
        return new(WindowsFileIdentity.ReadId(handle), info.FileAttributes,
            Combine(info.FileSizeHigh, info.FileSizeLow), Combine(info.LastWriteTime.High, info.LastWriteTime.Low),
            Combine(info.CreationTime.High, info.CreationTime.Low), info.NumberOfLinks);
    }

    private static long Combine(uint high, uint low) => ((long)high << 32) | low;

    private static void RenameByHandle(SafeFileHandle item, SafeFileHandle parent, string name)
    {
        // FILE_RENAME_INFORMATION uses an inline, variable-length WCHAR
        // buffer. Use NtSetInformationFile's directory-relative form: the
        // target parent is the already-verified directory handle. Some
        // Windows versions reject a non-null RootDirectory in the Win32
        // SetFileInformationByHandle wrapper.
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var nameOffset = Marshal.OffsetOf<FileRenameInfo>(nameof(FileRenameInfo.FileName)).ToInt32();
        var bufferSize = Marshal.SizeOf<FileRenameInfo>() + nameBytes.Length;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            Marshal.Copy(new byte[bufferSize], 0, buffer, bufferSize); // ReplaceIfExists = FALSE
            Marshal.WriteIntPtr(buffer, Marshal.OffsetOf<FileRenameInfo>(nameof(FileRenameInfo.RootDirectory)).ToInt32(), parent.DangerousGetHandle());
            Marshal.WriteInt32(buffer, Marshal.OffsetOf<FileRenameInfo>(nameof(FileRenameInfo.FileNameLength)).ToInt32(), nameBytes.Length);
            Marshal.Copy(nameBytes, 0, IntPtr.Add(buffer, nameOffset), nameBytes.Length);
            Marshal.WriteInt16(buffer, nameOffset + nameBytes.Length, 0);
            var status = NtSetInformationFile(item, out _, buffer, (uint)bufferSize, 10 /* FileRenameInformation */);
            if (status != 0) throw new Win32Exception((int)RtlNtStatusToDosError(status));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileRenameInfo
    {
        public int Flags;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public char FileName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { public IntPtr Status, Information; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, FileShare shareMode,
        IntPtr securityAttributes, FileMode creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("ntdll.dll")]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock ioStatus,
        IntPtr information, uint bufferSize, int fileInformationClass);

    [DllImport("ntdll.dll")]
    private static extern uint RtlNtStatusToDosError(int status);
}
