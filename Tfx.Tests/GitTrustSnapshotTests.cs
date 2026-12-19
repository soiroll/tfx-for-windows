using Xunit;

namespace Tfx.Tests;

public class GitTrustSnapshotTests
{
    private const string SafeConfig = """
        [core]
            repositoryformatversion = 0
            filemode = false
            bare = false
            logallrefupdates = true
            symlinks = false
            ignorecase = true
            autocrlf = input
        [remote "origin"]
            url = https://example.invalid/repo.git
            fetch = +refs/heads/*:refs/remotes/origin/*
        [branch "main"]
            remote = origin
            merge = refs/heads/main
        [user]
            name = Test User
            email = test@example.invalid
        """ + "\n";

    [Theory]
    [InlineData("ref: refs/heads/main\n", "main")]
    [InlineData("ref: refs/heads/feature/test\r\n", "feature/test")]
    [InlineData("0123456789012345678901234567890123456789\n", "HEAD (0123456)")]
    [InlineData("ref: refs/heads/main\nextra", null)]
    [InlineData("ref: refs/heads/\n", null)]
    public void ReadBranch_ReadsOnlyHeadMetadata(string head, string? expected)
    {
        using var repo = new TestRepository();
        File.WriteAllText(Path.Combine(repo.Metadata.FullName, "HEAD"), head);
        // Even a config rejected for Git execution has display-only HEAD metadata.
        File.AppendAllText(repo.Config, "[include]\npath = other\n");
        Assert.Equal(expected, GitTrustSnapshot.ReadBranch(repo.Root.CreateSubdirectory("nested").FullName));
    }

    [Fact]
    public void ReadBranch_DoesNotFollowWorktreePointerOrReadOversizedHead()
    {
        using var repo = new TestRepository();
        var nested = repo.Root.CreateSubdirectory("nested");
        File.WriteAllText(Path.Combine(nested.FullName, ".git"), "gitdir: ../.git");
        Assert.Null(GitTrustSnapshot.ReadBranch(nested.FullName));
        File.WriteAllText(Path.Combine(repo.Metadata.FullName, "HEAD"), "ref: refs/heads/" + new string('x', 4096));
        Assert.Null(GitTrustSnapshot.ReadBranch(repo.Root.FullName));
    }

    [Fact]
    public void Capture_IdentifiesRootAndConfigContent()
    {
        using var repo = new TestRepository();
        var nested = repo.Root.CreateSubdirectory("nested");
        var first = Assert.IsType<GitTrustSnapshot>(GitTrustSnapshot.Capture(repo.Root.FullName));

        Assert.Equal(repo.Root.FullName, first.Root);
        Assert.Equal(first, GitTrustSnapshot.Capture(nested.FullName));

        File.AppendAllText(repo.Config, "# changed\n");
        var changed = Assert.IsType<GitTrustSnapshot>(GitTrustSnapshot.Capture(nested.FullName));
        Assert.NotEqual(first, changed);
    }

    [Theory]
    [InlineData("[include]\npath = other\n")]
    [InlineData("[includeIf \"gitdir:foo\"]\npath = other\n")]
    [InlineData("[filter \"evil\"]\nclean = program\n")]
    [InlineData("[core]\nfsmonitor = program\n")]
    [InlineData("[core]\nworktree = elsewhere\n")]
    [InlineData("[extensions]\nworktreeConfig = true\n")]
    [InlineData("[remote \"origin\"]\npromisor = true\n")]
    [InlineData("[core]\nfilemode = true\n")]
    [InlineData("[core] garbage\n")]
    [InlineData("[core]\nautocrlf\n")]
    [InlineData("# continued \\\n[core]\n")]
    [InlineData("[remote.origin]\nurl = elsewhere\n")]
    [InlineData("[core]\nfilemode = false # ambiguous\n")]
    [InlineData("[core]\nfilemode = \"false\"\n")]
    public void Capture_RejectsUnsupportedConfig(string extra)
    {
        using var repo = new TestRepository();
        File.AppendAllText(repo.Config, extra);
        Assert.Null(GitTrustSnapshot.Capture(repo.Root.FullName, out var failure));
        Assert.Equal("Git status unavailable: unsupported .git/config.", failure);
    }

    [Theory]
    [InlineData("commondir")]
    [InlineData("config.worktree")]
    [InlineData("objects/info/alternates")]
    public void Capture_RejectsAlternateMetadata(string marker)
    {
        using var repo = new TestRepository();
        var path = Path.Combine(repo.Metadata.FullName, marker);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "other");
        Assert.Null(GitTrustSnapshot.Capture(repo.Root.FullName));
    }

    [Fact]
    public void Capture_RejectsOversizedConfig()
    {
        using var repo = new TestRepository();
        File.AppendAllText(repo.Config, new string('x', 64 * 1024));
        Assert.Null(GitTrustSnapshot.Capture(repo.Root.FullName));
    }

    [Fact]
    public void Capture_RejectsNearestGitFile()
    {
        using var repo = new TestRepository();
        var nested = repo.Root.CreateSubdirectory("nested");
        File.WriteAllText(Path.Combine(nested.FullName, ".git"), "gitdir: ../.git");
        Assert.Null(GitTrustSnapshot.Capture(nested.FullName));
    }

    [Fact]
    public async Task ReadAsync_DoesNotLaunchAfterApprovedConfigurationChanges()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var repo = new TestRepository();
        var executable = repo.CreateExecutableFixture();
        var approval = Assert.IsType<GitStatusReader.ApprovalCandidate>(
            GitStatusReader.CaptureApproval(repo.Root.FullName, executable)).Snapshot;
        File.AppendAllText(repo.Config, "[filter \"untrusted\"]\nclean = marker-helper\n");
        var launched = false;

        var result = await GitStatusReader.ReadAsync(repo.Root.FullName, approval, executable, _ =>
        {
            launched = true;
            return false;
        }, CancellationToken.None);

        Assert.False(launched);
        Assert.False(result.TrustValid);
        Assert.Null(result.Status);
    }

    [Fact]
    public async Task ReadAsync_DoesNotLaunchForNestedUnapprovedRepository()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var repo = new TestRepository();
        var executable = repo.CreateExecutableFixture();
        var approval = Assert.IsType<GitStatusReader.ApprovalCandidate>(
            GitStatusReader.CaptureApproval(repo.Root.FullName, executable)).Snapshot;
        var nested = repo.Root.CreateSubdirectory("nested");
        File.WriteAllText(Path.Combine(nested.FullName, ".git"), "gitdir: ../.git");
        var launched = false;

        var result = await GitStatusReader.ReadAsync(nested.FullName, approval, executable, _ =>
        {
            launched = true;
            return false;
        }, CancellationToken.None);

        Assert.False(launched);
        Assert.True(result.TrustValid);
        Assert.Null(result.Status);
    }

    [Fact]
    public async Task ReadAsync_DoesNotLaunchAfterExecutableChanges()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var repo = new TestRepository();
        var executable = repo.CreateExecutableFixture();
        var approval = Assert.IsType<GitStatusReader.ApprovalCandidate>(
            GitStatusReader.CaptureApproval(repo.Root.FullName, executable)).Snapshot;
        File.AppendAllText(executable, "changed");
        var launched = false;

        var result = await GitStatusReader.ReadAsync(repo.Root.FullName, approval, executable, _ =>
        {
            launched = true;
            return false;
        }, CancellationToken.None);

        Assert.False(launched);
        Assert.False(result.TrustValid);
        Assert.Null(result.Status);
    }

    [Fact]
    public void CaptureApproval_UsesPortableGitImplementationInsteadOfWrapper()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var repo = new TestRepository();
        var installation = repo.Root.CreateSubdirectory("PortableGit");
        var wrapper = Path.Combine(installation.CreateSubdirectory("cmd").FullName, "git.exe");
        var executable = Path.Combine(installation.CreateSubdirectory("mingw64/bin").FullName, "git.exe");
        File.WriteAllText(wrapper, "wrapper fixture");
        File.WriteAllText(executable, "implementation fixture");

        var direct = Assert.IsType<GitStatusReader.ApprovalCandidate>(
            GitStatusReader.CaptureApproval(repo.Root.FullName, executable));
        Assert.Equal(direct, GitStatusReader.CaptureApproval(repo.Root.FullName, wrapper));
        Assert.Equal(executable, direct.Executable);
        Assert.Null(GitStatusReader.CaptureApproval(repo.Root.FullName, "git.exe", out var failure));
        Assert.Equal("Git status unavailable: Git executable could not be verified.", failure);
    }

    [ConfiguredGitFact]
    public async Task ReadAsync_ReportsUntrackedFileAndBranchWithConfiguredGit()
    {
        // Opt in only with an explicitly trusted, installed Git for Windows.
        // Never discover or launch a Git executable on ordinary test runs.
        var executable = Environment.GetEnvironmentVariable("TFX_TEST_GIT_EXECUTABLE");
        Assert.False(string.IsNullOrEmpty(executable));

        using var repo = new TestRepository();
        repo.Metadata.CreateSubdirectory("refs/heads");
        File.WriteAllText(Path.Combine(repo.Root.FullName, "pending.txt"), "fixture");
        var candidate = Assert.IsType<GitStatusReader.ApprovalCandidate>(
            GitStatusReader.CaptureApproval(repo.Root.FullName, executable));

        var result = await GitStatusReader.ReadAsync(repo.Root.FullName, candidate.Snapshot,
            executable, process => process.Start(), CancellationToken.None);

        Assert.True(result.TrustValid);
        Assert.NotNull(result.Status);
        Assert.Equal("main", result.Status.Branch);
        Assert.Equal(GitFileStatus.Untracked, result.Status.Files["pending.txt"]);
    }

    [Fact]
    public void Capture_RejectsSymbolicLinkAncestor()
    {
        using var repo = new TestRepository();
        var nested = repo.Root.CreateSubdirectory("nested");
        var linkPath = Path.Combine(repo.Root.FullName, "link");
        try
        {
            Directory.CreateSymbolicLink(linkPath, nested.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Windows may require elevated privileges or Developer Mode for symbolic links.
            return;
        }

        Assert.Null(GitTrustSnapshot.Capture(linkPath));
    }

    [Fact]
    public void Capture_RejectsSymbolicLinkConfig()
    {
        using var repo = new TestRepository();
        var target = Path.Combine(repo.Root.FullName, "external-config");
        File.Move(repo.Config, target);
        try
        {
            File.CreateSymbolicLink(repo.Config, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return;
        }

        Assert.Null(GitTrustSnapshot.Capture(repo.Root.FullName));
    }

    [Fact]
    public void Capture_WindowsDetectsReplacementWithIdenticalConfigBytes()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var repo = new TestRepository();
        var first = Assert.IsType<GitTrustSnapshot>(GitTrustSnapshot.Capture(repo.Root.FullName));
        File.Move(repo.Config, repo.Config + ".previous");
        File.WriteAllText(repo.Config, SafeConfig);
        var replacement = Assert.IsType<GitTrustSnapshot>(GitTrustSnapshot.Capture(repo.Root.FullName));
        Assert.NotEqual(first, replacement);
    }

    private sealed class TestRepository : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory();
        public DirectoryInfo Metadata { get; }
        public string Config { get; }

        public TestRepository()
        {
            Metadata = Root.CreateSubdirectory(".git");
            Metadata.CreateSubdirectory("objects");
            File.WriteAllText(Path.Combine(Metadata.FullName, "HEAD"), "ref: refs/heads/main\n");
            Config = Path.Combine(Metadata.FullName, "config");
            File.WriteAllText(Config, SafeConfig);
        }

        public string CreateExecutableFixture()
        {
            var path = Path.Combine(Root.FullName, "git.exe");
            // Deliberately not executable. These tests must never launch it.
            File.WriteAllText(path, "identity fixture");
            return path;
        }

        public void Dispose() => Root.Delete(recursive: true);
    }
}

public sealed class ConfiguredGitFactAttribute : FactAttribute
{
    public ConfiguredGitFactAttribute()
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TFX_TEST_GIT_EXECUTABLE")))
        {
            Skip = "Requires an explicitly trusted Git for Windows set in TFX_TEST_GIT_EXECUTABLE.";
        }
    }
}
