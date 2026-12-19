using Xunit;

namespace Tfx.Tests;

public class GitWorkingTreeTests
{
    [Fact]
    public void FindRoot_FindsTheNearestWorkingTreeMarker()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            root.CreateSubdirectory(".git");
            var nested = root.CreateSubdirectory("nested").FullName;
            Assert.Equal(root.FullName, GitWorkingTree.FindRoot(nested));

            File.WriteAllText(Path.Combine(nested, ".git"), "");
            Assert.Equal(nested, GitWorkingTree.FindRoot(nested));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void NormalizeRoot_RequiresAnAbsolutePathAndTrimsItsTrailingSeparator()
    {
        var root = Path.Combine(Path.GetTempPath(), "repo");

        Assert.Null(GitWorkingTree.NormalizeRoot("repo"));
        Assert.Equal(Path.GetFullPath(root), GitWorkingTree.NormalizeRoot(root + Path.DirectorySeparatorChar));
    }
}
