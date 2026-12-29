using System.Text;
using Xunit;

namespace Tfx.Tests;

public sealed class EditorFileSessionTests
{
    [Fact]
    public void SavesCompleteFileWithOriginalEncodingAndCanSaveAgain()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tfx-editor-");
        try
        {
            var path = Path.Combine(root.FullName, "sample.txt");
            var encoding = new UTF8Encoding(true);
            File.WriteAllText(path, "before\r\n", encoding);
            var session = Assert.IsType<EditorFileSession>(EditorFileSession.TryOpen(path, CancellationToken.None));
            session.Save("after\n");
            session.Save("again\n");
            Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("again\r\n")).ToArray(), File.ReadAllBytes(path));
            Assert.False(session.IsDirty("again\r\n"));
            Assert.Single(root.GetFiles());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExternalContentChangePreventsOverwrite()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tfx-editor-conflict-");
        try
        {
            var path = Path.Combine(root.FullName, "sample.txt");
            File.WriteAllText(path, "original");
            var timestamp = File.GetLastWriteTimeUtc(path);
            var session = Assert.IsType<EditorFileSession>(EditorFileSession.TryOpen(path, CancellationToken.None));
            File.WriteAllText(path, "external"); // same byte length
            File.SetLastWriteTimeUtc(path, timestamp);
            Assert.Throws<IOException>(() => session.Save("edited"));
            Assert.Equal("external", File.ReadAllText(path));
            Assert.True(session.IsDirty("edited"));
            Assert.Single(root.GetFiles());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReplacedFileWithIdenticalContentsPreventsOverwrite()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tfx-editor-identity-");
        try
        {
            var path = Path.Combine(root.FullName, "sample.txt");
            File.WriteAllText(path, "original");
            var session = Assert.IsType<EditorFileSession>(EditorFileSession.TryOpen(path, CancellationToken.None));
            File.Move(path, path + ".saved");
            File.WriteAllText(path, "original");
            Assert.Throws<IOException>(() => session.Save("edited"));
            Assert.Equal("original", File.ReadAllText(path));
            Assert.Equal("original", File.ReadAllText(path + ".saved"));
            Assert.True(session.IsDirty("edited"));
        }
        finally { root.Delete(recursive: true); }
    }
}
