using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tfx;

internal sealed record FilePermissionInfo(string ColumnText, string AccessText)
{
    internal static FilePermissionInfo Unavailable { get; } = new("—", "—");
}

internal static class FilePermissionReader
{
    private const uint FileAllAccess = 0x001f01ff;
    private const uint MaximumAllowed = 0x02000000;

    internal static FilePermissionInfo Read(string path, bool isDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ArchivePath.Contains(path)) return FilePermissionInfo.Unavailable;
        if (WslGitPath.IsWslPath(path))
        {
            if (WslGitPath.Parse(path) is not { } wsl) return FilePermissionInfo.Unavailable;
            return ReadWslBatch(wsl.Distribution, [wsl.LinuxPath], token, out _)
                .GetValueOrDefault(wsl.LinuxPath, FilePermissionInfo.Unavailable);
        }
        return ReadWindows(path, isDirectory);
    }

    internal static void Populate(IEnumerable<FileItem> items, CancellationToken token)
    {
        foreach (var (item, permission) in ReadAll(items, token)) item.SetPermission(permission);
    }

    // Readers may run on a worker even when the input rows are already bound
    // to the dispatcher. Only the caller applies the resulting metadata.
    internal static Dictionary<FileItem, FilePermissionInfo> ReadAll(IEnumerable<FileItem> items,
        CancellationToken token, HashSet<string>? unavailableDistributions = null)
    {
        unavailableDistributions ??= new(StringComparer.OrdinalIgnoreCase);
        var permissions = new Dictionary<FileItem, FilePermissionInfo>();
        var localRoots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var wslItems = new List<(FileItem Item, WslGitPath Path)>();
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (item.IsParent || ArchivePath.Contains(item.FullPath)) continue;
            if (WslGitPath.IsWslPath(item.FullPath))
            {
                permissions[item] = FilePermissionInfo.Unavailable;
                if (WslGitPath.Parse(item.FullPath) is { } wsl) wslItems.Add((item, wsl));
                continue;
            }
            permissions[item] = ReadWindows(item.FullPath, item.IsDirectory, localRoots);
        }

        foreach (var distribution in wslItems.GroupBy(entry => entry.Path.Distribution))
        {
            token.ThrowIfCancellationRequested();
            if (unavailableDistributions.Contains(distribution.Key)) continue;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            // Keep the Windows command line within its length limit, even for long paths.
            var batch = new List<(FileItem Item, WslGitPath Path)>();
            var length = 0;
            try
            {
                foreach (var entry in distribution)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var argumentLength = entry.Path.LinuxPath.Length * 2 + 3;
                    if (argumentLength > 20000) continue;
                    if (length + argumentLength > 20000 || batch.Count == 128)
                    {
                        if (!LoadBatch(distribution.Key, batch, permissions, deadline.Token))
                        {
                            unavailableDistributions.Add(distribution.Key);
                            break;
                        }
                        batch.Clear();
                        length = 0;
                    }
                    batch.Add(entry);
                    length += argumentLength;
                }
                if (batch.Count > 0 && !unavailableDistributions.Contains(distribution.Key))
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    if (!LoadBatch(distribution.Key, batch, permissions, deadline.Token))
                        unavailableDistributions.Add(distribution.Key);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                unavailableDistributions.Add(distribution.Key);
            }
        }
        token.ThrowIfCancellationRequested();
        return permissions;
    }

    private static bool LoadBatch(string distribution, List<(FileItem Item, WslGitPath Path)> batch,
        Dictionary<FileItem, FilePermissionInfo> permissions, CancellationToken token)
    {
        var modes = ReadWslBatch(distribution, batch.Select(entry => entry.Path.LinuxPath).ToArray(), token, out var complete);
        foreach (var (item, path) in batch)
            permissions[item] = modes.GetValueOrDefault(path.LinuxPath, FilePermissionInfo.Unavailable);
        return complete;
    }

    private static FilePermissionInfo ReadWindows(string path, bool isDirectory, Dictionary<string, bool>? localRoots = null)
    {
        try
        {
            // A remote server may evaluate ACLs against a different token.
            var root = Path.GetPathRoot(path);
            if (root is null || root.StartsWith(@"\\")) return FilePermissionInfo.Unavailable;
            if (localRoots is null || !localRoots.TryGetValue(root, out var local))
            {
                local = new DriveInfo(root).DriveType != DriveType.Network;
                if (localRoots is not null) localRoots[root] = local;
            }
            if (!local) return FilePermissionInfo.Unavailable;
            const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
            FileSystemSecurity security = isDirectory
                ? new DirectoryInfo(path).GetAccessControl(sections)
                : new FileInfo(path).GetAccessControl(sections);
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
            if (!DuplicateToken(identity.AccessToken, 2, out var token)) return FilePermissionInfo.Unavailable;
            using (token)
            {
                var mapping = new GenericMapping { Read = 0x120089, Write = 0x120116, Execute = 0x1200a0, All = FileAllAccess };
                var privileges = new byte[1024];
                var length = (uint)privileges.Length;
                if (!AccessCheck(security.GetSecurityDescriptorBinaryForm(), token, MaximumAllowed,
                        ref mapping, privileges, ref length, out var granted, out var allowed))
                    return FilePermissionInfo.Unavailable;
                if (!allowed) return new("None", "None");
                if ((granted & FileAllAccess) == FileAllAccess)
                    return new("Full", WindowsAccessFormatter.Format(granted, allowed, isDirectory));
                var label = ((granted & 1) != 0 ? "R" : "")
                    + ((granted & 2) != 0 ? "W" : "")
                    + ((granted & 32) != 0 ? "X" : "");
                if (label.Length == 0) label = "None";
                return new(label, WindowsAccessFormatter.Format(granted, allowed, isDirectory));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                   or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return FilePermissionInfo.Unavailable;
        }
    }

    private static Dictionary<string, FilePermissionInfo> ReadWslBatch(string distribution, string[] paths, CancellationToken token, out bool complete)
    {
        complete = false;
        var result = new Dictionary<string, FilePermissionInfo>(StringComparer.Ordinal);
        if (!OperatingSystem.IsWindows() || paths.Length == 0) return result;
        using var process = new Process();
        var info = process.StartInfo;
        info.FileName = Path.Combine(Environment.SystemDirectory, "wsl.exe");
        info.WorkingDirectory = Environment.SystemDirectory;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.RedirectStandardInput = true;
        info.StandardOutputEncoding = new UTF8Encoding(false, true);
        info.Environment.Clear();
        info.Environment["SystemRoot"] = Path.GetDirectoryName(Environment.SystemDirectory)!;
        info.Environment["WINDIR"] = info.Environment["SystemRoot"];
        foreach (var argument in new[] { "--distribution", distribution, "--cd", "/", "--exec", "/usr/bin/stat", "--printf=%a\\0%n\\0", "--" })
            info.ArgumentList.Add(argument);
        foreach (var path in paths) info.ArgumentList.Add(path);

        try
        {
            token.ThrowIfCancellationRequested();
            if (!process.Start()) return result;
            process.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var output = ReadOutputAsync(process.StandardOutput, timeout.Token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token)).WaitAsync(timeout.Token).GetAwaiter().GetResult();
            var fields = output.GetAwaiter().GetResult()?.Split('\0');
            if (fields is null || fields.Length % 2 != 1 || fields[^1] != "") return result;
            var requested = paths.ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i + 1 < fields.Length; i += 2)
            {
                if (!requested.Contains(fields[i + 1]) || !TryFormatMode(fields[i], out var mode))
                {
                    result.Clear();
                    return result;
                }
                result[fields[i + 1]] = mode;
            }
            complete = process.ExitCode == 0 ? result.Count == requested.Count : result.Count > 0;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException
                                   or ArgumentException or System.ComponentModel.Win32Exception) { }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return result;
    }

    private static async Task<string?> ReadOutputAsync(StreamReader reader, CancellationToken token)
    {
        var buffer = new char[4096];
        var output = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            if (count > 128 * 1024 - output.Length) return null;
            output.Append(buffer, 0, count);
        }
        return output.ToString();
    }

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
        permission = new(mode, new string(display) + " " + mode);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct GenericMapping { public uint Read, Write, Execute, All; }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateToken(SafeAccessTokenHandle existingToken, int impersonationLevel, out SafeAccessTokenHandle duplicateToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AccessCheck(byte[] securityDescriptor, SafeAccessTokenHandle token, uint desiredAccess,
        ref GenericMapping mapping, byte[] privilegeSet, ref uint privilegeSetLength, out uint grantedAccess,
        [MarshalAs(UnmanagedType.Bool)] out bool accessStatus);
}
