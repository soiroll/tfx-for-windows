using Xunit;

namespace Tfx.Tests;

public class WslGitStatusReaderTests
{
    [ConfiguredWslGitFact]
    public async Task ApprovedWslRepositoryReportsBranchAndFileStatusAndInvalidatesChangedConfig()
    {
        var distro = Environment.GetEnvironmentVariable("TFX_TEST_WSL_DISTRO")!;
        var name = "tfx-git-test-" + Guid.NewGuid().ToString("N");
        var root = @"\\wsl.localhost\" + distro + @"\tmp\" + name;
        var alias = @"\\wsl$\" + distro + @"\tmp\" + name;
        Directory.CreateDirectory(root);
        try
        {
            var metadata = Directory.CreateDirectory(Path.Combine(root, ".git"));
            metadata.CreateSubdirectory("objects");
            metadata.CreateSubdirectory("refs");
            File.WriteAllText(Path.Combine(metadata.FullName, "HEAD"), "ref: refs/heads/main\n");
            var config = Path.Combine(metadata.FullName, "config");
            File.WriteAllText(config, "[core]\nrepositoryformatversion = 0\nfilemode = true\nbare = false\n");
            File.WriteAllText(Path.Combine(root, "new.txt"), "new\n");

            Assert.Equal("main", await WslGitStatusReader.ReadBranchAsync(alias, CancellationToken.None));
            var approval = Assert.IsType<GitStatusReader.ApprovalCandidate>(
                GitStatusReader.CaptureApproval(root, null, out var failure)).Snapshot;
            Assert.Null(failure);
            Assert.Equal(approval, GitStatusReader.CaptureApproval(alias, null)?.Snapshot);

            var denied = await GitStatusReader.ReadAsync(alias, approval, null,
                _ => false, CancellationToken.None);
            Assert.Null(denied.Status);

            var allowed = await GitStatusReader.ReadAsync(alias, approval, null,
                process => process.Start(), CancellationToken.None);
            Assert.True(allowed.TrustValid);
            Assert.NotNull(allowed.Status);
            Assert.Equal("main", allowed.Status.Branch);
            Assert.Equal(GitFileStatus.Untracked, allowed.Status.Files["new.txt"]);

            File.AppendAllText(config, "[user]\nname = Changed\n");
            var changed = await GitStatusReader.ReadAsync(alias, approval, null,
                _ => throw new InvalidOperationException("Changed approval must not start Git."),
                CancellationToken.None);
            Assert.False(changed.TrustValid);
            Assert.Null(changed.Status);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class ConfiguredWslGitFactAttribute : FactAttribute
{
    public ConfiguredWslGitFactAttribute()
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TFX_TEST_WSL_DISTRO")))
            Skip = "Requires an explicitly trusted WSL2 distribution set in TFX_TEST_WSL_DISTRO.";
    }
}
