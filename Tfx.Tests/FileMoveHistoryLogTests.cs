using System.Text.Json;
using Tfx;
using Xunit;

namespace Tfx.Tests;

public sealed class FileMoveHistoryLogTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("tfx-move-history-");
    private string LogPath => Path.Combine(_directory.FullName, "file-moves.jsonl");

    [Fact]
    public void KeepsOnlyLatestOperationsIncludingMultiItemMoves()
    {
        FileMoveHistoryLog.Append(LogPath, Entry("first"), 1);
        var latest = new FileMoveLogEntry(DateTimeOffset.Now, "Move", "unknown-or-incomplete",
        [
            new("one\nname", "requested", "actual", "moved", 0),
            new("two", "target", null, "failed", unchecked((int)0x80004005))
        ]);
        FileMoveHistoryLog.Append(LogPath, latest, 1);

        var entries = Read();
        var entry = Assert.Single(entries);
        Assert.Equal(latest.Items, entry.Items);
        Assert.Equal(latest.Result, entry.Result);
    }

    [Fact]
    public void MalformedRecordDoesNotEraseValidHistory()
    {
        FileMoveHistoryLog.Append(LogPath, Entry("first"), 3);
        File.AppendAllText(LogPath, "{\"Items\":[\n");
        FileMoveHistoryLog.Append(LogPath, Entry("second"), 3);

        Assert.Equal(new[] { "first", "second" }, Read().Select(entry => entry.Items[0].Source));
    }

    [Fact]
    public void ConcurrentWritersDoNotLoseEntries()
    {
        Parallel.For(0, 16, index => FileMoveHistoryLog.Append(LogPath, Entry(index.ToString()), 16));
        Assert.Equal(16, Read().Select(entry => entry.Items[0].Source).Distinct().Count());
    }

    private static FileMoveLogEntry Entry(string source) =>
        new(DateTimeOffset.Now, "Rename", "completed", [new(source, "destination", "destination", "moved")]);

    private FileMoveLogEntry[] Read() => File.ReadAllLines(LogPath)
        .Select(line => JsonSerializer.Deserialize<FileMoveLogEntry>(line)!).ToArray();

    public void Dispose() => _directory.Delete(recursive: true);
}
