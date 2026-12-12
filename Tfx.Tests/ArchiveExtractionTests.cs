using System.IO.Compression;
using System.Text;
using Xunit;

namespace Tfx.Tests;

public sealed class ArchiveExtractionTests
{
    [Theory]
    [InlineData("docs/readme.txt", "docs", "readme.txt")]
    [InlineData("日本語/画像.png", "日本語", "画像.png")]
    public void RelativePathPreservesOrdinaryWindowsNames(string input, string parent, string file)
    {
        Assert.Equal(Path.Combine(parent, file), ArchiveExtraction.ValidateRelativePath(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("name.")]
    [InlineData("name ")]
    [InlineData("AUX.txt")]
    [InlineData("COM1")]
    [InlineData("part:stream")]
    public void RelativePathRejectsAmbiguousWindowsNames(string input)
    {
        Assert.Throws<InvalidDataException>(() => ArchiveExtraction.ValidateRelativePath(input));
    }

    [Fact]
    public void ExtractionCreatesNestedFilesAndInvokesCallbackAfterWriting()
    {
        WithArchive((archive, destination) =>
        {
            var callbacks = new List<string>();
            ArchiveExtraction.ExtractToNewDirectory(Entries(archive), destination, CancellationToken.None,
                path => callbacks.Add(File.ReadAllText(path)));
            Assert.Equal("hello", File.ReadAllText(Path.Combine(destination, "docs", "readme.txt")));
            Assert.Equal(new[] { "hello" }, callbacks);
        });
    }

    [Fact]
    public void FolderSelectionIncludesMixedCaseEntriesAndSkipsOverlappingSelections()
    {
        WithArchive((archive, destination) =>
        {
            var result = ArchiveExtraction.ExtractSelectionToNewDirectory(archive,
                ["Docs/", "docs/readme.txt", "DOCS\\second.txt", "missing/"], destination, CancellationToken.None);
            var folder = Path.Combine(destination, "Docs");
            Assert.Equal(folder, Assert.Single(result));
            Assert.Equal("hello", File.ReadAllText(Path.Combine(folder, "readme.txt")));
            Assert.Equal("hello", File.ReadAllText(Path.Combine(folder, "second.txt")));
        }, "DOCS\\second.txt");
    }

    [Fact]
    public void IndividualFileSelectionMatchesNormalizedNameWithExactCase()
    {
        WithArchive((archive, destination) =>
        {
            var result = ArchiveExtraction.ExtractSelectionToNewDirectory(archive,
                ["DOCS/readme.txt", "other/second.txt"], destination, CancellationToken.None);
            var file = Path.Combine(destination, "second.txt");
            Assert.Equal(file, Assert.Single(result));
            Assert.Equal("hello", File.ReadAllText(file));
        }, "other\\second.txt");
    }

    [Fact]
    public void EntryAndByteLimitsAreCheckedBeforeCreatingOutput()
    {
        WithArchive((archive, destination) =>
        {
            Assert.Throws<InvalidDataException>(() => ArchiveExtraction.ExtractToNewDirectory(
                Entries(archive), destination, CancellationToken.None, maxBytes: 4));
            Assert.False(Directory.Exists(destination));
            Assert.Throws<InvalidDataException>(() => ArchiveExtraction.ExtractToNewDirectory(
                Entries(archive), destination, CancellationToken.None, maxEntries: 0));
            Assert.False(Directory.Exists(destination));
        });
    }

    [Fact]
    public void FullExtractionEnforcesTheDefaultEntryLimit()
    {
        WithArchive((archive, destination) =>
        {
            var directory = archive.Entries.Single(entry => entry.FullName.EndsWith('/'));
            var entries = Enumerable.Repeat((directory, "empty/"), 100_001);

            Assert.Throws<InvalidDataException>(() => ArchiveExtraction.ExtractToNewDirectory(
                entries, destination, CancellationToken.None));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!));
        }, "empty/");
    }

    [Fact]
    public void RepeatedFileOutputIsRejectedBeforeCreatingOutput()
    {
        WithArchive((archive, destination) =>
        {
            var entry = archive.Entries.Single();
            var repeated = new[] { (entry, "readme.txt"), (entry, "README.txt") };
            Assert.Throws<InvalidDataException>(() => ArchiveExtraction.ExtractToNewDirectory(
                repeated, destination, CancellationToken.None));
            Assert.False(Directory.Exists(destination));
        });
    }

    [Fact]
    public void CallbackFailureRemovesOnlyOperationOutput()
    {
        WithArchive((archive, destination) =>
        {
            Assert.Throws<IOException>(() => ArchiveExtraction.ExtractToNewDirectory(
                Entries(archive), destination, CancellationToken.None,
                _ => throw new IOException("Unable to finish extraction")));
            Assert.False(Directory.Exists(destination));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!));
        });
    }

    [Fact]
    public void ExistingDirectoryIsPreserved()
    {
        WithArchive((archive, destination) =>
        {
            Directory.CreateDirectory(destination);
            var existing = Path.Combine(destination, "keep.txt");
            File.WriteAllText(existing, "keep");
            Assert.Throws<IOException>(() => ArchiveExtraction.ExtractToNewDirectory(
                Entries(archive), destination, CancellationToken.None));
            Assert.Equal("keep", File.ReadAllText(existing));
        });
    }

    [Fact]
    public void DirectoryCreatedDuringExtractionIsPreservedAndStagingIsRemoved()
    {
        WithArchive((archive, destination) =>
        {
            var existing = Path.Combine(destination, "keep.txt");
            Assert.ThrowsAny<IOException>(() => ArchiveExtraction.ExtractToNewDirectory(
                Entries(archive), destination, CancellationToken.None,
                _ =>
                {
                    Directory.CreateDirectory(destination);
                    File.WriteAllText(existing, "keep");
                }));
            Assert.Equal("keep", File.ReadAllText(existing));
            Assert.Equal(existing, Assert.Single(Directory.EnumerateFileSystemEntries(destination)));
            Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!)));
        });
    }

    [Fact]
    public void CancelledExtractionCreatesNoOutput()
    {
        WithArchive((archive, destination) =>
        {
            Assert.Throws<OperationCanceledException>(() => ArchiveExtraction.ExtractToNewDirectory(
                Entries(archive), destination, new CancellationToken(canceled: true)));
            Assert.False(Directory.Exists(destination));
        });
    }

    private static IEnumerable<(ZipArchiveEntry Entry, string RelativePath)> Entries(ZipArchive archive) =>
        archive.Entries.Select(entry => (entry, entry.FullName));

    private static void WithArchive(Action<ZipArchive, string> check, params string[] additionalPaths)
    {
        var root = Directory.CreateTempSubdirectory("tfx-archive-test-").FullName;
        try
        {
            using var bytes = new MemoryStream();
            using (var writer = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var path in additionalPaths.Prepend("docs/readme.txt"))
                {
                    using var text = new StreamWriter(writer.CreateEntry(path).Open(), new UTF8Encoding(false));
                    text.Write("hello");
                }
            }
            bytes.Position = 0;
            using var archive = new ZipArchive(bytes, ZipArchiveMode.Read);
            check(archive, Path.Combine(root, "output"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
