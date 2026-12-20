using Xunit;

namespace Tfx.Tests;

public class PortableDataPathsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;

    [Fact]
    public void UsesExecutableDirectoryWhenWritable()
    {
        var fallback = Path.Combine(_root, "local", "tfx", "pdf-cache");
        Directory.CreateDirectory(fallback);
        var oldCacheEntry = Path.Combine(fallback, "cached.png");
        File.WriteAllText(oldCacheEntry, "old cache entry");

        var actual = PortableDataPaths.SelectDirectory(_root, "pdf-cache", fallback);

        Assert.Equal(Path.Combine(_root, "data", "pdf-cache"), actual);
        Assert.Empty(Directory.GetFiles(actual));
        Assert.Equal("old cache entry", File.ReadAllText(oldCacheEntry));
    }

    [Fact]
    public void FallsBackWhenPreferredDirectoryCannotBeCreated()
    {
        File.WriteAllText(Path.Combine(_root, "data"), "blocked");
        var fallback = Path.Combine(_root, "local", "tfx", "pdf-cache");
        var actual = PortableDataPaths.SelectDirectory(_root, "pdf-cache", fallback);
        Assert.Equal(fallback, actual);
        Assert.True(Directory.Exists(actual));
    }

    [Fact]
    public void CacheFallbackDoesNotForceLogsToFallback()
    {
        var portable = Directory.CreateDirectory(Path.Combine(_root, "data")).FullName;
        File.WriteAllText(Path.Combine(portable, "pdf-cache"), "blocked");
        var local = Path.Combine(_root, "local", "tfx", "pdf-cache");
        var roaming = Path.Combine(_root, "roaming", "tfx");

        var pdfCache = PortableDataPaths.SelectDirectory(_root, "pdf-cache", local);
        PortableDataPaths.AppendCrashLog(_root, roaming, "entry\n");

        Assert.Equal(local, pdfCache);
        Assert.Equal("entry\n", File.ReadAllText(Path.Combine(portable, "logs", "crash.log")));
        Assert.False(Directory.Exists(roaming));
    }

    [Fact]
    public void AppendsToPortableCrashLogAndKeepsOldLog()
    {
        var fallback = Directory.CreateDirectory(Path.Combine(_root, "roaming", "tfx")).FullName;
        var oldLog = Path.Combine(fallback, "crash.log");
        File.WriteAllText(oldLog, "old entry\n");

        PortableDataPaths.AppendCrashLog(_root, fallback, "first entry\n");
        PortableDataPaths.AppendCrashLog(_root, fallback, "second entry\n");

        Assert.Equal("first entry\nsecond entry\n", File.ReadAllText(Path.Combine(_root, "data", "logs", "crash.log")));
        Assert.Equal("old entry\n", File.ReadAllText(oldLog));
    }

    [Fact]
    public void FallsBackWhenPortableCrashLogCannotBeAppended()
    {
        Directory.CreateDirectory(Path.Combine(_root, "data", "logs", "crash.log"));
        var fallback = Path.Combine(_root, "roaming", "tfx");

        PortableDataPaths.AppendCrashLog(_root, fallback, "entry\n");

        Assert.Equal("entry\n", File.ReadAllText(Path.Combine(fallback, "crash.log")));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
