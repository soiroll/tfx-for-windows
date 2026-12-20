using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tfx;

/// <summary>
/// Per-user persistent approvals. The storage ACL limits other accounts; a
/// process running as this user can still change approvals or race path checks.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class GitApprovalStore
{
    private readonly ApprovalFingerprintStore _store;

    public static GitApprovalStore Default { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal GitApprovalStore(string local)
    {
        _store = new ApprovalFingerprintStore(local, "GitTrust");
    }

    public GitTrustSnapshot? FindRemembered(string root) =>
        _store.TryRead(root, out var fingerprint) && fingerprint is not null
            ? new GitTrustSnapshot(root, fingerprint) : null;

    internal GitTrustSnapshot? FindNearest(string normalized,
        Func<string, (bool Handled, GitTrustSnapshot? Approval)> resolveInMemory)
    {
        return _store.WithReader<GitTrustSnapshot>(read =>
        {
            for (var root = normalized; root is not null; root = WslGitPath.Parse(root) is { } wsl
                ? wsl.Parent?.CanonicalPath : Path.GetDirectoryName(root))
            {
                var (handled, approval) = resolveInMemory(root);
                if (approval is not null)
                    return approval;
                if (!handled && read(root) is { } fingerprint)
                    return new GitTrustSnapshot(root, fingerprint);
            }
            return null;
        });
    }

    public bool TryRemember(GitTrustSnapshot approval) => _store.TryRemember(approval.Root, approval.Fingerprint);

    public bool TryForget(string root) => _store.TryForget(root);
}

/// <summary>Private, per-user storage for fingerprint approvals.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ApprovalFingerprintStore
{
    private const int FingerprintLength = 64;
    private readonly object _gate = new();
    private readonly string _local;

    private readonly string _storageName;

    internal ApprovalFingerprintStore(string local, string storageName)
    {
        _local = local;
        _storageName = storageName;
    }

    public bool TryRead(string root, out string? fingerprint)
    {
        lock (_gate)
        {
            fingerprint = null;
            try
            {
                var user = CurrentUser();
                var directory = GetDirectory(user, create: false);
                if (directory is null)
                    return true;
                var path = ApprovalPath(directory, root);
                if (!IsMissing(path))
                    fingerprint = ReadFingerprint(path, user);
                return true;
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                return false;
            }
        }
    }

    // Share the validated storage directory only within this synchronous search.
    // Every candidate record still receives its own file and access checks.
    internal T? WithReader<T>(Func<Func<string, string?>, T?> search) where T : class
    {
        lock (_gate)
        {
            SecurityIdentifier? user = null;
            string? directory = null;
            bool initialized = false;
            return search(root =>
            {
                try
                {
                    if (!initialized)
                    {
                        initialized = true;
                        user = CurrentUser();
                        directory = GetDirectory(user, create: false);
                    }
                    if (directory is null || user is null)
                        return null;
                    var path = ApprovalPath(directory, root);
                    return IsMissing(path) ? null : ReadFingerprint(path, user);
                }
                catch (Exception ex) when (IsStorageError(ex))
                {
                    return null;
                }
            });
        }
    }

    public bool TryRemember(string root, string fingerprint)
    {
        if (!IsFingerprint(fingerprint))
            return false;

        lock (_gate)
        {
            string? ownedTemporaryPath = null;
            try
            {
                var user = CurrentUser();
                var directory = GetDirectory(user, create: true)!;
                var path = ApprovalPath(directory, root);
                var temporaryPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                var fileSecurity = new FileSecurity();
                fileSecurity.SetOwner(user);
                fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                fileSecurity.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                    AccessControlType.Allow));
                using (var stream = new FileInfo(temporaryPath).Create(FileMode.CreateNew,
                           FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, fileSecurity))
                {
                    ownedTemporaryPath = temporaryPath;
                    stream.Write(Encoding.ASCII.GetBytes(fingerprint));
                    stream.Flush(flushToDisk: true);
                }
                if (ReadFingerprint(temporaryPath, user) != fingerprint ||
                    GetDirectory(user, create: false) != directory)
                {
                    return false;
                }

                // Replace only a recognized, private, ordinary approval record.
                // Rename the temporary file on the same volume without truncating the old file.
                var exists = !IsMissing(path);
                if (exists)
                    ReadFingerprint(path, user);
                File.Move(temporaryPath, path, overwrite: exists);
                ownedTemporaryPath = null;
                return true;
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                return false;
            }
            finally
            {
                if (ownedTemporaryPath is not null)
                {
                    try
                    {
                        // Leave a failed temporary record behind if its directory no longer passes validation.
                        var user = CurrentUser();
                        if (GetDirectory(user, create: false) == Path.GetDirectoryName(ownedTemporaryPath))
                        {
                            ReadFingerprint(ownedTemporaryPath, user);
                            File.Delete(ownedTemporaryPath);
                        }
                    }
                    catch (Exception ex) when (IsStorageError(ex))
                    {
                    }
                }
            }
        }
    }

    public bool TryForget(string root)
    {
        lock (_gate)
        {
            try
            {
                var user = CurrentUser();
                var directory = GetDirectory(user, create: false);
                if (directory is null)
                    return true;
                var path = ApprovalPath(directory, root);
                if (IsMissing(path))
                    return true;
                ReadFingerprint(path, user);
                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                return false;
            }
        }
    }

    public bool TryForgetAll()
    {
        lock (_gate)
        {
            try
            {
                var user = CurrentUser();
                var directory = GetDirectory(user, create: false);
                if (directory is null)
                    return true;
                foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*.trust"))
                {
                    if (!IsFingerprint(Path.GetFileNameWithoutExtension(path)) ||
                        GetDirectory(user, create: false) != directory)
                    {
                        return false;
                    }
                    ReadFingerprint(path, user);
                    File.Delete(path);
                }
                return true;
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                return false;
            }
        }
    }

    private static SecurityIdentifier CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException("Cannot identify current Windows user.");
    }

    private static string ApprovalPath(string directory, string root)
    {
        // The approval key is exact. Do not traverse it or use it as a storage path.
        return Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root))) + ".trust");
    }

    private string? GetDirectory(SecurityIdentifier user, bool create)
    {
        var local = _local;
        if (local.Length < 3 || !char.IsAsciiLetter(local[0]) || local[1] != ':' || local[2] != '\\' ||
            new DriveInfo(local[..3]).DriveType != DriveType.Fixed || Path.GetFullPath(local) != local)
        {
            throw new IOException("Approval storage must be on a local fixed drive.");
        }

        var ancestors = new Stack<string>();
        for (var directory = new DirectoryInfo(local); directory is not null; directory = directory.Parent)
            ancestors.Push(directory.FullName);
        foreach (var ancestor in ancestors)
            RequireOrdinaryDirectory(ancestor);
        RequireProtectedParent(local, user);

        var applicationDirectory = Path.Combine(local, "Tfx");
        if (IsMissing(applicationDirectory))
        {
            if (!create)
                return null;
            Directory.CreateDirectory(applicationDirectory);
        }
        RequireOrdinaryDirectory(applicationDirectory);
        RequireProtectedParent(applicationDirectory, user);

        var storageDirectory = Path.Combine(applicationDirectory, _storageName);
        if (IsMissing(storageDirectory))
        {
            if (!create)
                return null;
            var security = new DirectorySecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(storageDirectory).Create(security);
        }
        RequireOrdinaryDirectory(storageDirectory);
        RequirePrivateAccess(new DirectoryInfo(storageDirectory).GetAccessControl(), user);
        return storageDirectory;
    }

    private static string ReadFingerprint(string path, SecurityIdentifier user)
    {
        var file = new FileInfo(path);
        if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new IOException("Approval is not an ordinary file.");
        RequirePrivateAccess(file.GetAccessControl(), user);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info) ||
            info.NumberOfLinks != 1 || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            stream.Length != FingerprintLength)
        {
            throw new IOException("Invalid approval file.");
        }
        var bytes = new byte[FingerprintLength];
        stream.ReadExactly(bytes);
        var fingerprint = Encoding.ASCII.GetString(bytes);
        if (stream.ReadByte() != -1 || !IsFingerprint(fingerprint))
            throw new IOException("Invalid approval fingerprint.");
        return fingerprint;
    }

    private static bool IsFingerprint(string value) => value.Length == FingerprintLength &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static void RequirePrivateAccess(FileSystemSecurity security, SecurityIdentifier user)
    {
        if (!user.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException("Approval storage has an unexpected owner.");
        if (new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl is null)
            throw new UnauthorizedAccessException("Approval storage must have an access control list.");
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && !user.Equals(rule.IdentityReference))
                throw new UnauthorizedAccessException("Approval storage is accessible to another account.");
        }
    }

    private static void RequireProtectedParent(string path, SecurityIdentifier user)
    {
        var security = new DirectoryInfo(path).GetAccessControl();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        bool IsTrusted(IdentityReference? sid) => user.Equals(sid) || system.Equals(sid) || administrators.Equals(sid);

        if (!IsTrusted(security.GetOwner(typeof(SecurityIdentifier))) ||
            new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl is null)
            throw new UnauthorizedAccessException("Approval storage parent has unexpected access control.");

        const FileSystemRights mutation = FileSystemRights.WriteData | FileSystemRights.AppendData |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.WriteAttributes |
            FileSystemRights.WriteExtendedAttributes;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & mutation) != 0 &&
                (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
                !IsTrusted(rule.IdentityReference))
                throw new UnauthorizedAccessException("Approval storage parent is writable by another account.");
        }
    }

    private static void RequireOrdinaryDirectory(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("Approval storage must use ordinary directories.");
    }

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

    private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or System.Security.SecurityException;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);
}
