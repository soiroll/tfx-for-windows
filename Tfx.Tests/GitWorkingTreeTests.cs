using Xunit;

namespace Tfx.Tests;

public class GitWorkingTreeTests
{
    [Fact]
    public void FindTrustedRoot_RequiresExplicitTrustForTheNearestWorkingTree()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            root.CreateSubdirectory(".git");
            var nested = root.CreateSubdirectory("nested").FullName;
            var trusted = new HashSet<string>(StringComparer.Ordinal);

            Assert.Equal(root.FullName, GitWorkingTree.FindRoot(nested));
            Assert.Null(GitWorkingTree.FindTrustedRoot(nested, trusted));

            trusted.Add(root.FullName);
            Assert.Equal(root.FullName, GitWorkingTree.FindTrustedRoot(nested, trusted));

            File.WriteAllText(Path.Combine(nested, ".git"), "");
            Assert.Null(GitWorkingTree.FindTrustedRoot(nested, trusted));

            trusted.Add(nested);
            Assert.Equal(nested, GitWorkingTree.FindTrustedRoot(nested, trusted));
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
