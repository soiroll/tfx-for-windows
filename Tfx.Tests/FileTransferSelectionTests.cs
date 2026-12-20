using Xunit;

namespace Tfx.Tests;

public sealed class FileTransferSelectionTests
{
    private static bool SamePath(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void MoveFiltersDestinationSourcesAndPreservesOrderAndDuplicates()
    {
        var destination = Path.Combine("root", "target");
        var same = Path.Combine(destination, "same.txt");
        var other = Path.Combine("root", "other", "other.txt");
        var last = Path.Combine("root", "other", "last.txt");
        Assert.Equal(new[] { other, last, other },
            FileTransferSelection.FilterSources([same, other, last, other], destination, true, SamePath));
        Assert.Empty(FileTransferSelection.FilterSources([same], destination, true, SamePath));
        Assert.Empty(FileTransferSelection.FilterSources([], destination, true, SamePath));
    }

    [Fact]
    public void CopyRetainsAllSourcesAndRequiresEverySourceInDestinationForRename()
    {
        var destination = Path.Combine("root", "target");
        var same = Path.Combine("root", "TARGET", "same.txt");
        var other = Path.Combine("root", "other", "other.txt");
        var sources = FileTransferSelection.FilterSources([same, other], destination, false, SamePath);
        Assert.Equal(new[] { same, other }, sources);
        Assert.False(FileTransferSelection.IsSameFolderCopy(sources, destination, false, SamePath));
        Assert.True(FileTransferSelection.IsSameFolderCopy([same], destination, false, SamePath));
        Assert.False(FileTransferSelection.IsSameFolderCopy([same], destination, true, SamePath));
    }

    [Fact]
    public void EmptyCopyRetainsExistingAllSemantics()
    {
        Assert.True(FileTransferSelection.IsSameFolderCopy([], "target", false, SamePath));
    }

    [Fact]
    public void RelativeFileWithoutParentUsesEmptyDirectoryForComparison()
    {
        string? observed = null;
        bool Capture(string parent, string destination)
        {
            observed = parent;
            return false;
        }

        Assert.Equal(new[] { "file.txt" },
            FileTransferSelection.FilterSources(["file.txt"], "target", true, Capture));
        Assert.Equal("", observed);
    }
}
