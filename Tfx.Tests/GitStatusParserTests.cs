using System.Linq;
using Xunit;

namespace Tfx.Tests;

public class GitStatusParserTests
{
    [Fact]
    public void ParseNul_PreservesLiteralPathsAndCaseSensitiveDirectoryBadges()
    {
        var output = "# branch.head main\0? src/name\twith\nnewline\0" +
            "1 .M N... 100644 100644 100644 a b SRC/\"name\"\0" +
            "? src/other\0? src/Other\0? docs/\0";
        var status = Assert.IsType<GitWorkingCopyStatus>(GitStatusParser.ParseNul(@"\\wsl$\Ubuntu\repo", output));
        Assert.Equal("main", status.Branch);
        Assert.Equal(5, status.Files.Count);
        Assert.Equal(GitFileStatus.Untracked, status.Files["src/name\twith\nnewline"]);
        Assert.Equal(GitFileStatus.Modified, status.Files["SRC/\"name\""]);
        Assert.Equal("?", status.DirectoryBadges["src"]);
        Assert.Equal("M", status.DirectoryBadges["SRC"]);
        Assert.Equal("?", status.DirectoryBadges["docs"]);
    }

    [Fact]
    public void ParseNul_RenameConsumesOriginalPathEvenWhenItLooksLikeARecord()
    {
        var output = "2 R. N... 100644 100644 100644 a b R100 new\tname\0? old\0? after\0";
        var status = Assert.IsType<GitWorkingCopyStatus>(GitStatusParser.ParseNul("/repo", output));
        Assert.Equal(2, status.Files.Count);
        Assert.Equal(GitFileStatus.Renamed, status.Files["new\tname"]);
        Assert.Equal(GitFileStatus.Untracked, status.Files["after"]);
    }

    [Theory]
    [InlineData("? complete\0? partial")]
    [InlineData("2 R. N... 100644 100644 100644 a b R100 new\0")]
    [InlineData("2 R. N... 100644 100644 100644 a b R100 new\0\0")]
    [InlineData("1 .M malformed\0")]
    public void ParseNul_RejectsIncompleteRecords(string output) => Assert.Null(GitStatusParser.ParseNul("/repo", output));

    [Fact]
    public void ParseNul_RejectsMisleadingBranchAndExcessiveDirectoryPrefixes()
    {
        Assert.Null(GitStatusParser.ParseNul("/repo", "# branch.head main\u202eother\0"));
        var deepPath = string.Concat(Enumerable.Repeat("d/", 2000));
        var output = string.Concat(Enumerable.Range(0, 10).Select(i => $"? {deepPath}{i}\0"));
        Assert.Null(GitStatusParser.ParseNul("/repo", output));
    }

    [Fact]
    public void ParseNul_DetachedHeadDisplaysShortObjectId()
    {
        var output = "# branch.head (detached)\0# branch.oid 1234567890123456789012345678901234567890\0";
        var status = Assert.IsType<GitWorkingCopyStatus>(GitStatusParser.ParseNul("/repo", output));
        Assert.Equal("HEAD (1234567)", status.Branch);
    }

    [Fact]
    public void Parse_CrlfAndMixedCaseAncestors_UpgradesUntrackedBadge()
    {
        var status = GitStatusParser.Parse("repo", "# branch.head main\r\n? src/lib/a\r\n1 .M N... 100644 100644 100644 abc def SRC/Lib/b c\r");
        Assert.Equal("main", status.Branch);
        Assert.Equal(GitFileStatus.Modified, status.Files["src/lib/b c"]);
        Assert.Equal(2, status.DirectoryBadges.Count);
        Assert.Equal("M", status.DirectoryBadges["src/lib"]);
        Assert.Equal("M", status.DirectoryBadges["src"]);
    }

    [Fact]
    public void Parse_Empty_ReturnsEmpty()
    {
        var r = GitStatusParser.Parse("C:\\repo", "");
        Assert.Empty(r.Files);
        Assert.Null(r.Branch);
        Assert.Equal("C:\\repo", r.Root);
    }

    [Fact]
    public void Parse_BranchHeader()
    {
        var output = "# branch.oid abc123\n# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -0\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal("main", r.Branch);
    }

    [Fact]
    public void Parse_DetachedHeadIgnored()
    {
        var output = "# branch.head (detached)\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Null(r.Branch);
    }

    [Fact]
    public void Parse_OrdinaryModified_WorktreeWins()
    {
        // "1 .M N... 100644 100644 100644 abc def src/file.cs"
        var output = "1 .M N... 100644 100644 100644 abcdef abcdef src/file.cs\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal(GitFileStatus.Modified, r.Files["src/file.cs"]);
    }

    [Fact]
    public void Parse_OrdinaryStagedAdded_UsesX()
    {
        var output = "1 A. N... 100644 100644 100644 abcdef abcdef src/new.cs\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal(GitFileStatus.Added, r.Files["src/new.cs"]);
    }

    [Fact]
    public void Parse_Untracked()
    {
        var output = "? untracked.txt\n? path/with/space file.txt\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal(GitFileStatus.Untracked, r.Files["untracked.txt"]);
        Assert.Equal(GitFileStatus.Untracked, r.Files["path/with/space file.txt"]);
    }

    [Fact]
    public void Parse_Ignored()
    {
        var output = "! bin/Debug/output.dll\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal(GitFileStatus.Ignored, r.Files["bin/Debug/output.dll"]);
    }

    [Fact]
    public void Parse_Unmerged()
    {
        var output = "u UU N... 100644 100644 100644 100644 a b c conflict.txt\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal(GitFileStatus.Conflicted, r.Files["conflict.txt"]);
    }

    [Fact]
    public void Parse_Renamed_UsesNewPath()
    {
        // type 2 has Xnnn field (e.g. R100) then "newpath\toldpath"
        var output = "2 R. N... 100644 100644 100644 abcdef abcdef R100 src/new.cs\tsrc/old.cs\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal(GitFileStatus.Renamed, r.Files["src/new.cs"]);
        Assert.False(r.Files.ContainsKey("src/old.cs"));
    }

    [Fact]
    public void Parse_MultipleEntries()
    {
        var output = string.Join("\n",
            "# branch.head feature/x",
            "1 .M N... 100644 100644 100644 a b src/a.cs",
            "1 A. N... 100644 100644 100644 c d src/b.cs",
            "? newfile.txt",
            ""
        );
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal("feature/x", r.Branch);
        Assert.Equal(3, r.Files.Count);
        Assert.Equal(GitFileStatus.Modified, r.Files["src/a.cs"]);
        Assert.Equal(GitFileStatus.Added, r.Files["src/b.cs"]);
        Assert.Equal(GitFileStatus.Untracked, r.Files["newfile.txt"]);
    }

    [Fact]
    public void Parse_PathWithSpaces()
    {
        var output = "1 .M N... 100644 100644 100644 a b src/file with spaces.cs\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.True(r.Files.ContainsKey("src/file with spaces.cs"));
    }

    [Fact]
    public void DirectoryBadges_TrackedChangeMarksAncestors()
    {
        var output = "1 .M N... 100644 100644 100644 a b src/deep/inner/file.cs\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal("M", r.DirectoryBadges["src"]);
        Assert.Equal("M", r.DirectoryBadges["src/deep"]);
        Assert.Equal("M", r.DirectoryBadges["src/deep/inner"]);
        Assert.False(r.DirectoryBadges.ContainsKey("src/deep/inner/file.cs"));
    }

    [Fact]
    public void DirectoryBadges_UntrackedOnlyIsQuestionMark_TrackedWins()
    {
        var output =
            "? docs/new.txt\n" +
            "1 .M N... 100644 100644 100644 a b docs/api/changed.md\n";
        var r = GitStatusParser.Parse("/r", output);
        // docs contains both an untracked file and (via docs/api) a tracked
        // change — the tracked change wins.
        Assert.Equal("M", r.DirectoryBadges["docs"]);
        Assert.Equal("M", r.DirectoryBadges["docs/api"]);
    }

    [Fact]
    public void DirectoryBadges_UntrackedOnly()
    {
        var output = "? docs/new.txt\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Equal("?", r.DirectoryBadges["docs"]);
    }

    [Fact]
    public void DirectoryBadges_IgnoredFilesExcluded()
    {
        var output = "! bin/out.dll\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.False(r.DirectoryBadges.ContainsKey("bin"));
    }

    [Fact]
    public void DirectoryBadges_RootLevelFileAddsNoDirectories()
    {
        var output = "1 .M N... 100644 100644 100644 a b rootfile.cs\n";
        var r = GitStatusParser.Parse("/r", output);
        Assert.Empty(r.DirectoryBadges);
    }

    [Theory]
    [InlineData(GitFileStatus.Modified, "M")]
    [InlineData(GitFileStatus.Added, "A")]
    [InlineData(GitFileStatus.Deleted, "D")]
    [InlineData(GitFileStatus.Renamed, "R")]
    [InlineData(GitFileStatus.Copied, "C")]
    [InlineData(GitFileStatus.Untracked, "?")]
    [InlineData(GitFileStatus.Ignored, "!")]
    [InlineData(GitFileStatus.Conflicted, "U")]
    [InlineData(GitFileStatus.Unmodified, "")]
    public void Badge_ReturnsExpectedChar(GitFileStatus s, string expected)
    {
        Assert.Equal(expected, GitStatusParser.Badge(s));
    }
}
