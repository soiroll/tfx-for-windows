using Xunit;

namespace Tfx.Tests;

public class WslGitPathTests
{
    [Theory]
    [InlineData(@"\\wsl$\Ubuntu\home\Alice\my repo\")]
    [InlineData(@"\\WSL.LOCALHOST\UBUNTU\home\Alice\my repo")]
    public void Parse_CanonicalizesAliasAndDistributionPreservingLinuxCase(string input)
    {
        var path = Assert.IsType<WslGitPath>(WslGitPath.Parse(input));
        Assert.Equal("ubuntu", path.Distribution);
        Assert.Equal("/home/Alice/my repo", path.LinuxPath);
        Assert.Equal(@"\\wsl.localhost\ubuntu\home\Alice\my repo", path.CanonicalPath);
        Assert.Equal(path.CanonicalPath, GitWorkingTree.NormalizeRoot(input));
        Assert.Equal(path, WslGitPath.FromLinuxPath("Ubuntu", path.LinuxPath));
    }

    [Theory]
    [InlineData(@"\\wsl$\Ubuntu")]
    [InlineData(@"\\wsl.localhost\Ubuntu\")]
    public void Parse_DistributionRootHasNoParent(string input)
    {
        var path = Assert.IsType<WslGitPath>(WslGitPath.Parse(input));
        Assert.Equal("/", path.LinuxPath);
        Assert.Equal(@"\\wsl.localhost\ubuntu\", path.CanonicalPath);
        Assert.Null(path.Parent);
        Assert.Equal("home", path.GetRelativePath(WslGitPath.Parse(@"\\wsl$\Ubuntu\home")!));
    }

    [Fact]
    public void RelativePath_UsesOrdinalLinuxCaseAndSegmentBoundaries()
    {
        var root = WslGitPath.Parse(@"\\wsl$\Ubuntu\home\Repo")!;
        Assert.Equal(@"\\wsl.localhost\ubuntu\home", root.Parent!.CanonicalPath);
        Assert.Equal("Dir/File", root.GetRelativePath(WslGitPath.Parse(@"\\wsl.localhost\UBUNTU\home\Repo\Dir\File")!));
        Assert.Equal("", root.GetRelativePath(root));
        Assert.Null(root.GetRelativePath(WslGitPath.Parse(@"\\wsl$\Ubuntu\home\repo\Dir")!));
        Assert.Null(root.GetRelativePath(WslGitPath.Parse(@"\\wsl$\Ubuntu\home\Repo2")!));
        Assert.Null(root.GetRelativePath(WslGitPath.Parse(@"\\wsl$\Debian\home\Repo")!));
    }

    [Theory]
    [InlineData(@"C:\repo")]
    [InlineData(@"\\server\Ubuntu\home")]
    [InlineData(@"\\wsl$\")]
    [InlineData(@"\\wsl$\-d\home")]
    [InlineData(@"\\wsl$\Ubuntu\..\repo")]
    [InlineData(@"\\wsl$\Ubuntu\home\.\repo")]
    [InlineData(@"\\wsl$\Ubuntu\home\\repo")]
    [InlineData(@"\\wsl$\Ubuntu\home/repo")]
    [InlineData("\\\\wsl$\\Ubuntu\\home\\bad\npath")]
    [InlineData("\\\\wsl$\\Ubuntu\\home\\bad\u202epath")]
    public void Parse_RejectsInvalidOrUnsupportedPath(string input) => Assert.Null(WslGitPath.Parse(input));
}
