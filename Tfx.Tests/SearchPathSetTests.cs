using Xunit;

namespace Tfx.Tests;

public class SearchPathSetTests
{
    [Fact]
    public void MatchesExactAndNestedPathsButNotSiblingPrefixes()
    {
        var root = Path.GetFullPath("src");
        var paths = new SearchPathSet([root + Path.DirectorySeparatorChar, Path.GetFullPath("other")]);
        Assert.True(paths.ContainsOrIsAncestorOf(root.ToUpperInvariant()));
        Assert.True(paths.ContainsOrIsAncestorOf(Path.Combine(root, "lib", "file")));
        Assert.True(paths.ContainsOrIsAncestorOf(Path.Combine(root, "..", "other")));
        Assert.False(paths.ContainsOrIsAncestorOf(Path.Combine(root + "-old", "file")));
        Assert.False(paths.ContainsOrIsAncestorOf(Path.GetFullPath(".")));
    }
}
