using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace Tfx.Tests;

public class GitApprovalStoreTests
{
    [Fact]
    public void RememberedApprovalCanBeReloadedReplacedAndRevoked()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new PrivateStorage();
        var approval = new GitTrustSnapshot(@"C:\repo", new string('A', 64));
        var changed = approval with { Fingerprint = new string('B', 64) };
        var first = new GitApprovalStore(fixture.Root.FullName);

        Assert.Null(first.FindRemembered(approval.Root));
        Assert.True(first.TryRemember(approval));
        var reopened = new GitApprovalStore(fixture.Root.FullName);
        Assert.Equal(approval, reopened.FindRemembered(approval.Root));
        Assert.Null(reopened.FindRemembered(@"C:\other"));
        Assert.True(reopened.TryRemember(changed));
        Assert.Equal(changed, first.FindRemembered(approval.Root));
        Assert.True(first.TryForget(approval.Root));
        Assert.Null(reopened.FindRemembered(approval.Root));
        Assert.True(reopened.TryForget(approval.Root));
    }

    [Fact]
    public void WslAliasesShareApprovalButLinuxPathCaseRemainsDistinct()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new PrivateStorage();
        var root = WslGitPath.Parse(@"\\wsl.localhost\Ubuntu\home\Repo")!.CanonicalPath;
        var alias = WslGitPath.Parse(@"\\wsl$\UBUNTU\home\Repo")!.CanonicalPath;
        var differentCase = WslGitPath.Parse(@"\\wsl$\Ubuntu\home\repo")!.CanonicalPath;
        var approval = new GitTrustSnapshot(root, new string('A', 64));
        var store = new GitApprovalStore(fixture.Root.FullName);

        Assert.True(store.TryRemember(approval));
        Assert.Equal(approval, new GitApprovalStore(fixture.Root.FullName).FindRemembered(alias));
        Assert.Null(store.FindRemembered(differentCase));
        Assert.True(store.TryForget(alias));
        Assert.Null(store.FindRemembered(root));
    }

    [Fact]
    public void MalformedApprovalCannotAuthorizeOrBeOverwritten()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fixture = new PrivateStorage();
        var approval = new GitTrustSnapshot(@"C:\repo", new string('A', 64));
        var store = new GitApprovalStore(fixture.Root.FullName);
        Assert.True(store.TryRemember(approval));
        var directory = Path.Combine(fixture.Root.FullName, "Tfx", "GitTrust");
        var record = Assert.Single(Directory.GetFiles(directory, "*.trust"));
        File.WriteAllText(record, "invalid");

        Assert.Null(store.FindRemembered(approval.Root));
        Assert.False(store.TryRemember(approval));
        Assert.Equal("invalid", File.ReadAllText(record));
    }

    [SupportedOSPlatform("windows")]
    private sealed class PrivateStorage : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("tfx-git-trust-");

        public PrivateStorage()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User!;
            var security = new DirectorySecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            Root.SetAccessControl(security);
        }

        public void Dispose() => Root.Delete(recursive: true);
    }
}
