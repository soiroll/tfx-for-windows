using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Tfx;

/// <summary>
/// A point-in-time identity of a local working tree and its approved repository configuration.
/// The caller must capture again before starting Git. This does not lock the tree across process launch.
/// </summary>
public sealed record GitTrustSnapshot(string Root, string Fingerprint)
{
    private const int MaxConfigBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Regex SectionHeader = new(
        """^\[(core|user|remote|branch)(?: "([A-Za-z0-9_./-]+)")?\]$""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ConfigEntry = new(
        @"^([A-Za-z][A-Za-z0-9-]*)[ \t]*=[ \t]*(.*)$",
        RegexOptions.CultureInvariant);

    public static GitTrustSnapshot? Capture(string? path) => Capture(path, out _);

    public static GitTrustSnapshot? Capture(string? path, out string? failure)
    {
        failure = "Git status unavailable: unsupported repository path.";
        try
        {
            if (path is null || GitWorkingTree.NormalizeRoot(path) is not { } fullPath ||
                !IsLocalPath(fullPath) || !IsPlainDirectoryChain(fullPath))
            {
                return null;
            }

            failure = "Git status unavailable: no repository found.";
            if (FindMarkerRoot(fullPath) is not { } root)
                return null;

            failure = "Git status unavailable: unsupported .git metadata.";
            var metadata = Path.Combine(root, ".git");
            var config = Path.Combine(metadata, "config");
            if (!IsPlainDirectory(metadata) || !IsPlainFile(config) || !HasOrdinaryMetadata(metadata))
                return null;

            failure = "Git status unavailable: repository identity could not be verified.";
            var rootIdentity = GetIdentity(root, directory: true);
            var metadataIdentity = GetIdentity(metadata, directory: true);
            var configIdentity = GetIdentity(config, directory: false);
            var initialWriteTime = File.GetLastWriteTimeUtc(config);
            using var stream = new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (OperatingSystem.IsWindows() && GetWindowsIdentity(stream.SafeFileHandle, directory: false) != configIdentity)
                return null;

            failure = "Git status unavailable: unsupported .git/config.";
            var length = stream.Length;
            if (length is <= 0 or > MaxConfigBytes)
                return null;

            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || !IsAllowedConfig(StrictUtf8.GetString(bytes)))
                return null;

            // Verify the content and named objects again while the read handle is still open.
            failure = "Git repository changed; approval required again.";
            stream.Position = 0;
            var repeatedBytes = new byte[bytes.Length];
            stream.ReadExactly(repeatedBytes);
            if (!bytes.AsSpan().SequenceEqual(repeatedBytes) || stream.ReadByte() != -1 ||
                File.GetLastWriteTimeUtc(config) != initialWriteTime ||
                !IsPlainDirectoryChain(fullPath) || FindMarkerRoot(fullPath) != root ||
                !IsPlainDirectory(metadata) || !IsPlainFile(config) || !HasOrdinaryMetadata(metadata) ||
                GetIdentity(root, directory: true) != rootIdentity ||
                GetIdentity(metadata, directory: true) != metadataIdentity ||
                GetIdentity(config, directory: false) != configIdentity)
            {
                return null;
            }

            var contentHash = Convert.ToHexString(SHA256.HashData(bytes));
            var identity = string.Join("\n", rootIdentity, metadataIdentity, configIdentity, contentHash);
            failure = null;
            return new GitTrustSnapshot(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // Display-only metadata. No Git executable, config interpretation or
    // following of worktree pointers is needed to read a symbolic HEAD.
    public static string? ReadBranch(string? path)
    {
        try
        {
            if (path is null || ArchivePath.Contains(path) ||
                GitWorkingTree.NormalizeRoot(path) is not { } fullPath ||
                !IsLocalPath(fullPath) || !IsPlainDirectoryChain(fullPath) ||
                FindMarkerRoot(fullPath) is not { } root)
                return null;

            var metadata = Path.Combine(root, ".git");
            var head = Path.Combine(metadata, "HEAD");
            if (!IsPlainDirectory(metadata) || !IsPlainFile(head))
                return null;

            var rootIdentity = GetIdentity(root, directory: true);
            var metadataIdentity = GetIdentity(metadata, directory: true);
            var headIdentity = GetIdentity(head, directory: false);
            using var stream = new FileStream(head, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (OperatingSystem.IsWindows() && GetWindowsIdentity(stream.SafeFileHandle, directory: false) != headIdentity)
                return null;
            if (stream.Length is <= 0 or > 4096)
                return null;

            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 ||
                !IsPlainDirectoryChain(fullPath) || FindMarkerRoot(fullPath) != root ||
                GetIdentity(root, directory: true) != rootIdentity ||
                GetIdentity(metadata, directory: true) != metadataIdentity ||
                GetIdentity(head, directory: false) != headIdentity)
                return null;

            var text = StrictUtf8.GetString(bytes).TrimEnd('\r', '\n');
            const string prefix = "ref: refs/heads/";
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
                return (text.Length is 40 or 64) && text.All(char.IsAsciiHexDigit)
                    ? "HEAD (" + text[..7] + ")" : null;
            var branch = text[prefix.Length..];
            return branch.Length > 0 && !branch.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                ? branch : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string? FindMarkerRoot(string path)
    {
        // Any marker, including a dangling link or a worktree pointer, blocks
        // discovery of an ancestor repository. Its type is checked separately.
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (!IsMissing(Path.Combine(directory.FullName, ".git")))
                return directory.FullName;
        }
        return null;
    }

    private static bool IsLocalPath(string path)
    {
        if (!OperatingSystem.IsWindows())
            return true;

        // Exclude UNC, device paths and mapped network drives.
        return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
               new DriveInfo(path[..3]).DriveType == DriveType.Fixed &&
               path[3..].Split('\\').All(part => !part.EndsWith('.') && !part.EndsWith(' ') && !part.Contains(':'));
    }

    private static bool IsPlainDirectoryChain(string path)
    {
        // Check from the volume root down, before traversing any unverified ancestor.
        var ancestors = new Stack<string>();
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            ancestors.Push(directory.FullName);

        return ancestors.All(IsPlainDirectory);
    }

    private static bool IsPlainDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool IsPlainFile(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;

    private static bool IsMissing(string path)
    {
        try
        {
            File.GetAttributes(path);
            return false;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
    }

    private static bool HasOrdinaryMetadata(string metadata)
    {
        if (!IsMissing(Path.Combine(metadata, "commondir")) ||
            !IsMissing(Path.Combine(metadata, "config.worktree")) ||
            !IsPlainFile(Path.Combine(metadata, "HEAD")))
        {
            return false;
        }

        // Alternates may direct object access outside the repository.
        var objects = Path.Combine(metadata, "objects");
        if (!IsPlainDirectory(objects))
            return false;
        var info = Path.Combine(objects, "info");
        return IsMissing(info) || (IsPlainDirectory(info) &&
            IsMissing(Path.Combine(info, "alternates")) && IsMissing(Path.Combine(info, "http-alternates")));
    }

    private static bool IsAllowedConfig(string text)
    {
        // Use a deliberately small subset of Git's config grammar. Forbid escapes,
        // continuations, inline comments, implicit booleans and legacy dotted sections.
        if (text.Any(c => (char.IsControl(c) && c is not ('\t' or '\r' or '\n')) || c == '\uFEFF'))
            return false;

        var section = "";
        var subsection = "";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.EndsWith('\r') ? rawLine[..^1] : rawLine;
            if (line.Contains('\r') || line.EndsWith('\\'))
                return false;

            line = line.Trim(' ', '\t');
            if (line.Length == 0 || line[0] is '#' or ';')
                continue;

            var header = SectionHeader.Match(line);
            if (header.Success)
            {
                section = header.Groups[1].Value.ToLowerInvariant();
                subsection = header.Groups[2].Value;
                if ((section is "remote" or "branch") != (subsection.Length != 0))
                    return false;
                continue;
            }

            var entry = ConfigEntry.Match(line);
            if (!entry.Success)
                return false;

            var key = entry.Groups[1].Value.ToLowerInvariant();
            var value = entry.Groups[2].Value.TrimEnd(' ', '\t');
            if (value.Length == 0 || value.IndexOfAny(['\\', '"', '#', ';', '\t']) >= 0 ||
                !seen.Add(section + "\n" + subsection + "\n" + key) || !IsAllowedEntry(section, key, value))
            {
                return false;
            }
        }

        return seen.Contains("core\n\nrepositoryformatversion") && seen.Contains("core\n\nbare");
    }

    private static bool IsAllowedEntry(string section, string key, string value)
    {
        var lowerValue = value.ToLowerInvariant();
        return (section, key) switch
        {
            ("core", "repositoryformatversion") => value == "0",
            ("core", "bare") => lowerValue == "false",
            ("core", "filemode" or "ignorecase" or "symlinks" or "logallrefupdates") =>
                lowerValue is "true" or "false",
            ("core", "autocrlf") => lowerValue is "true" or "false" or "input",
            ("remote", "url") => !value.Contains("::", StringComparison.Ordinal),
            ("remote", "fetch") => value.StartsWith('+') || value.StartsWith("refs/", StringComparison.Ordinal),
            ("branch", "remote") => true,
            ("branch", "merge") => value.StartsWith("refs/heads/", StringComparison.Ordinal),
            ("user", "name" or "email") => true,
            _ => false
        };
    }

    private static string GetIdentity(string path, bool directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            // Non-Windows fallback for portable tests, without Windows file-ID guarantees.
            return File.GetCreationTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        const uint fileReadAttributes = 0x80;
        const uint shareAll = 7;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000;
        using var handle = CreateFileW(path, fileReadAttributes, shareAll, IntPtr.Zero, openExisting,
            backupSemantics | openReparsePoint, IntPtr.Zero);
        return GetWindowsIdentity(handle, directory);
    }

    private static string GetWindowsIdentity(SafeFileHandle handle, bool directory)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
            ((info.Attributes & FileAttributes.Directory) != 0) != directory ||
            (!directory && info.NumberOfLinks != 1) ||
            !GetFileInformationByHandleEx(handle, 18, out var id, (uint)Marshal.SizeOf<FileIdInfo>()))
        {
            throw new IOException("Cannot establish Git metadata file identity.");
        }

        return $"{id.VolumeSerialNumber:X16}{id.FileIdLow:X16}{id.FileIdHigh:X16}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out FileIdInfo information, uint bufferSize);
}
