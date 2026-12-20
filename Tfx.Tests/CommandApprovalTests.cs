using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace Tfx.Tests;

public class CommandApprovalTests
{
    private static CommandApprovalDefinition Definition => new("Search", "echo {path}\necho {cwd}", null,
        "file", "single", ["txt"], false, false, "Ctrl+G");

    private static CommandApprovalSnapshot Capture(CommandApprovalDefinition? definition = null,
        string shell = "powershell.exe", string scripts = @"C:\tfx\scripts", int occurrence = 0,
        string configPath = @"C:\tfx\config.toml") =>
        CommandApprovalSnapshot.Capture(configPath, occurrence, definition ?? Definition, scripts, shell);

    [Fact]
    public void ApprovalKeyRetainsTheExistingSerializedIdentity()
    {
        const string expected = "2CE5C338E22E2CCD9606F018A535B912950C314D5DBB3DE6A2720BF448981071";
        Assert.Equal(expected, CommandApprovalSnapshot.ComputeKey(@"C:\tfx\config.toml", "Search", 0));
        Assert.Equal(expected, Capture().Key);
    }

    [Fact]
    public void FingerprintIncludesInvocationAndEveryCommandSetting()
    {
        var original = Capture();
        Assert.Equal(original, Capture());
        CommandApprovalDefinition[] changes =
        [
            Definition with { Name = "Other" },
            Definition with { Run = "echo changed\necho {cwd}" },
            Definition with { Shell = "powershell.exe" },
            Definition with { Target = "any" },
            Definition with { Selection = "multiple" },
            Definition with { Extensions = ["md"] },
            Definition with { RequireGit = true },
            Definition with { Terminal = true },
            Definition with { Shortcut = "Ctrl+Shift+G" }
        ];
        foreach (var changed in changes)
            Assert.NotEqual(original.Fingerprint, Capture(changed).Fingerprint);
        Assert.NotEqual(original.Fingerprint, Capture(shell: "cmd.exe").Fingerprint);
        Assert.NotEqual(original.Fingerprint, Capture(scripts: @"C:\other\scripts").Fingerprint);
        Assert.NotEqual(original.Key, Capture(occurrence: 1).Key);
        Assert.NotEqual(original.Key, Capture(configPath: @"C:\other\config.toml").Key);
    }

    [Fact]
    public void EffectiveMultilineShellAndSingleLineExecutableUseRunnerRules()
    {
        var explicitShell = Definition with { Shell = "\"C:\\Program Files\\PowerShell\\pwsh.exe\" -NoLogo" };
        var snapshot = Capture(explicitShell, shell: "cmd.exe");
        Assert.Equal(@"C:\Program Files\PowerShell\pwsh.exe", snapshot.Executable);
        Assert.True(snapshot.IsMultiline);
        Assert.Equal(snapshot, Capture(explicitShell, shell: "bash.exe"));

        var direct = Definition with { Run = "\"{scripts}\\example.exe\" {path}" };
        var invocation = Capture(direct);
        Assert.False(invocation.IsMultiline);
        Assert.Equal(@"C:\tfx\scripts\example.exe", invocation.Executable);
        Assert.Equal(invocation, Capture(direct, shell: "cmd.exe"));
        Assert.Equal("powershell.exe", Capture(Definition with { Shell = "" }).Executable);
    }

    [Fact]
    public void EnvironmentExpansionChangesFingerprintAndFrozenInvocation()
    {
        var variable = "TFX_APPROVAL_TEST_" + Guid.NewGuid().ToString("N");
        var definition = Definition with { Run = $"%{variable}% {{path}}" };
        try
        {
            Environment.SetEnvironmentVariable(variable, "first.exe");
            var first = Capture(definition);
            Environment.SetEnvironmentVariable(variable, "second.exe");
            var second = Capture(definition);
            Assert.Equal("first.exe {path}", first.ExpandedRun);
            Assert.Equal("second.exe {path}", second.ExpandedRun);
            Assert.NotEqual(first.Fingerprint, second.Fingerprint);
            Assert.Equal(first.Key, second.Key);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public void SessionGrantExpiresAndChangedDefinitionInvalidatesIt()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var storage = new PrivateStorage();
        var gate = new CommandApprovals(storage.Root.FullName);
        var snapshot = Capture();
        Assert.True(gate.TryCheck(snapshot, out var approved));
        Assert.False(approved);
        Assert.True(gate.Grant(snapshot, remember: false));
        Assert.True(gate.TryCheck(snapshot, out approved));
        Assert.True(approved);
        Assert.True(new CommandApprovals(storage.Root.FullName).TryCheck(snapshot, out approved));
        Assert.False(approved);

        var generation = gate.Generation(snapshot.Key);
        var changed = Capture(shell: "cmd.exe");
        Assert.True(gate.TryCheck(changed, out approved));
        Assert.False(approved);
        Assert.NotEqual(generation, gate.Generation(snapshot.Key));
        Assert.True(gate.TryCheck(snapshot, out approved));
        Assert.False(approved);
    }

    [Fact]
    public void RememberedGrantSurvivesRestartAndCannotReturnAfterChangeOrRevocation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var storage = new PrivateStorage();
        var gate = new CommandApprovals(storage.Root.FullName);
        var snapshot = Capture();
        Assert.True(gate.Grant(snapshot, remember: true));
        var reopened = new CommandApprovals(storage.Root.FullName);
        Assert.True(reopened.TryCheck(snapshot, out var approved));
        Assert.True(approved);
        Assert.True(reopened.TryCheck(Capture(shell: "cmd.exe"), out approved));
        Assert.False(approved);
        Assert.True(gate.TryCheck(snapshot, out approved));
        Assert.False(approved);
        Assert.True(reopened.Grant(snapshot, remember: true));
        var generation = reopened.Generation(snapshot.Key);
        Assert.True(reopened.Revoke(snapshot.Key));
        Assert.True(gate.TryCheck(snapshot, out approved));
        Assert.False(approved);
        Assert.True(reopened.Grant(snapshot, remember: false));
        Assert.NotEqual(generation, reopened.Generation(snapshot.Key));
    }

    [Fact]
    public void MalformedStorageCannotAuthorizeAndFailedRevocationBlocksExecution()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var storage = new PrivateStorage();
        var gate = new CommandApprovals(storage.Root.FullName);
        var snapshot = Capture();
        Assert.True(gate.Grant(snapshot, remember: true));
        var path = Assert.Single(Directory.GetFiles(Path.Combine(storage.Root.FullName, "Tfx", "CommandTrust"), "*.trust"));
        File.WriteAllText(path, "invalid");
        Assert.False(gate.TryCheck(snapshot, out var approved));
        Assert.False(approved);
        Assert.False(gate.Grant(snapshot, remember: false));
        Assert.False(gate.Grant(snapshot, remember: true));
        Assert.False(gate.Revoke(snapshot.Key));
        Assert.False(gate.RevokeAll());
        Assert.Equal("invalid", File.ReadAllText(path));

        // Even when the previous record reappears, the failed revocation continues to block.
        File.WriteAllText(path, snapshot.Fingerprint);
        Assert.False(gate.TryCheck(snapshot, out approved));
        Assert.False(approved);
        Assert.True(gate.RevokeAll());
        Assert.True(gate.TryCheck(snapshot, out approved));
        Assert.False(approved);
    }

    [Fact]
    public void RevokeAllRemovesRemovedCommandsAndKeepsGitStoreIndependent()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var storage = new PrivateStorage();
        var gate = new CommandApprovals(storage.Root.FullName);
        var first = Capture();
        var second = Capture(Definition with { Name = "Removed" });
        Assert.True(gate.Grant(first, remember: false));
        Assert.True(gate.Grant(second, remember: true));
        var git = new GitApprovalStore(storage.Root.FullName);
        var gitRecord = new GitTrustSnapshot(@"C:\repo", new string('A', 64));
        Assert.True(git.TryRemember(gitRecord));
        var generation = gate.Generation(first.Key);
        Assert.True(gate.RevokeAll());
        Assert.NotEqual(generation, gate.Generation(first.Key));
        Assert.True(gate.TryCheck(first, out var approved));
        Assert.False(approved);
        Assert.True(new CommandApprovals(storage.Root.FullName).TryCheck(second, out approved));
        Assert.False(approved);
        Assert.Equal(gitRecord, git.FindRemembered(gitRecord.Root));
    }

    [SupportedOSPlatform("windows")]
    private sealed class PrivateStorage : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("tfx-command-trust-");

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
