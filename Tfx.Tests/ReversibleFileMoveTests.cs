using Tfx;
using Xunit;

namespace Tfx.Tests;

public sealed class ReversibleFileMoveTests
{
    [Fact]
    public void UndoRedoMovesOriginalAndNeverReplacesAnExistingDestination()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tfx-undo-");
        try
        {
            var source = Path.Combine(root.FullName, "original.txt");
            var destination = Path.Combine(root.CreateSubdirectory("target").FullName, "original.txt");
            File.WriteAllText(source, "original");
            var move = CompleteMove(source, destination);

            Assert.True(ReversibleFileMoves.Reverse([move], (_, _) => { }, out var redo));
            Assert.Equal("original", File.ReadAllText(source));
            Assert.False(File.Exists(destination));
            Assert.True(ReversibleFileMoves.Reverse(redo, (_, _) => { }, out var undo));
            Assert.Equal("original", File.ReadAllText(destination));
            Assert.False(File.Exists(source));

            File.WriteAllText(source, "new file");
            Assert.Throws<IOException>(() => ReversibleFileMoves.Reverse(undo, (_, _) => { }, out _));
            Assert.Equal("new file", File.ReadAllText(source));
            Assert.Equal("original", File.ReadAllText(destination));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReplacedSourcePreventsAnyBatchReversal()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tfx-undo-conflict-");
        try
        {
            var firstSource = Path.Combine(root.FullName, "first.txt");
            var secondSource = Path.Combine(root.FullName, "second.txt");
            var target = root.CreateSubdirectory("target").FullName;
            var firstDestination = Path.Combine(target, "first.txt");
            var secondDestination = Path.Combine(target, "second.txt");
            File.WriteAllText(firstSource, "first");
            File.WriteAllText(secondSource, "second");
            var first = CompleteMove(firstSource, firstDestination);
            var second = CompleteMove(secondSource, secondDestination);

            File.Move(secondDestination, secondDestination + ".saved");
            File.WriteAllText(secondDestination, "second");
            var mutationStarted = false;
            Assert.Throws<IOException>(() => ReversibleFileMoves.Reverse([first, second], (_, _) => { }, out _,
                () => mutationStarted = true));
            Assert.False(mutationStarted);
            Assert.False(File.Exists(firstSource));
            Assert.Equal("first", File.ReadAllText(firstDestination));
            Assert.False(File.Exists(secondSource));
            Assert.Equal("second", File.ReadAllText(secondDestination));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void FolderRenameCanBeUndoneWithItsContents()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tfx-undo-folder-");
        try
        {
            var source = root.CreateSubdirectory("folder").FullName;
            var destination = Path.Combine(root.FullName, "renamed");
            File.WriteAllText(Path.Combine(source, "child"), "contents");
            var candidate = ReversibleFileMoves.Prepare(source, destination);
            Assert.NotNull(candidate);
            Directory.Move(source, destination);
            var completed = ReversibleFileMoves.Confirm(candidate, destination);
            Assert.NotNull(completed);

            Assert.True(ReversibleFileMoves.Reverse([completed], (_, _) => { }, out _));
            Assert.Equal("contents", File.ReadAllText(Path.Combine(source, "child")));
            Assert.False(Directory.Exists(destination));
        }
        finally { root.Delete(recursive: true); }
    }

    private static ReversibleFileMove CompleteMove(string source, string destination)
    {
        var candidate = ReversibleFileMoves.Prepare(source, destination);
        Assert.NotNull(candidate);
        File.Move(source, destination);
        var completed = ReversibleFileMoves.Confirm(candidate, destination);
        Assert.NotNull(completed);
        return completed;
    }
}
