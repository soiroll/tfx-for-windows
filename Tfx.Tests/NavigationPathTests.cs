using System.IO.Compression;
using Xunit;

namespace Tfx.Tests;

public class NavigationPathTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public void OrdinaryPathsRequireAnExistingDirectory()
    {
        var file = Path.Combine(_root, "file.txt");
        File.WriteAllText(file, "");

        Assert.True(NavigationPath.Exists(_root, CancellationToken.None));
        Assert.False(NavigationPath.Exists(file, CancellationToken.None));
        Assert.False(NavigationPath.Exists(Path.Combine(_root, "missing"), CancellationToken.None));
    }

    [Fact]
    public void ArchivePathsRequireAReadableArchiveAndAnExistingFolder()
    {
        var zip = Path.Combine(_root, "sample.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("Docs/readme.txt");
            archive.CreateEntry("empty/");
            archive.CreateEntry("other/folder/file.txt");
        }

        Assert.True(NavigationPath.Exists(ArchivePath.Combine(zip, ""), CancellationToken.None));
        Assert.True(NavigationPath.Exists(ArchivePath.Combine(zip, "docs/"), CancellationToken.None));
        Assert.True(NavigationPath.Exists(ArchivePath.Combine(zip, "empty/"), CancellationToken.None));
        Assert.True(NavigationPath.Exists(ArchivePath.Combine(zip, "other/folder"), CancellationToken.None));
        Assert.False(NavigationPath.Exists(ArchivePath.Combine(zip, "missing/"), CancellationToken.None));
        Assert.False(NavigationPath.Exists(ArchivePath.Combine(zip, "Docs/readme.txt"), CancellationToken.None));

        var invalidZip = Path.Combine(_root, "invalid.zip");
        File.WriteAllText(invalidZip, "invalid archive");
        Assert.False(NavigationPath.Exists(ArchivePath.Combine(invalidZip, ""), CancellationToken.None));
        Assert.False(NavigationPath.Exists(ArchivePath.Combine(Path.Combine(_root, "missing.zip"), ""), CancellationToken.None));
    }

    [Fact]
    public void CancelledValidationDoesNotStart()
    {
        Assert.Throws<OperationCanceledException>(() => NavigationPath.Exists(_root, new CancellationToken(true)));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
