using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tfx;

public sealed record FileMoveLogItem(string Source, string? RequestedDestination, string? Destination,
    string Result, int? HResult = null);

public sealed record FileMoveLogEntry(DateTimeOffset Timestamp, string Operation, string Result,
    FileMoveLogItem[] Items);

public static class FileMoveHistoryLog
{
    public static void Append(string path, FileMoveLogEntry entry, int maxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        path = Path.GetFullPath(path);
        var lockPath = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        var lockName = "Tfx.FileMoveLog." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lockPath)));
        if (OperatingSystem.IsWindows()) lockName = @"Global\" + lockName;

        using var mutex = new Mutex(false, lockName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(TimeSpan.FromSeconds(3));
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }
        if (!acquired) throw new IOException("Timed out waiting for the file move log.");

        try
        {
            AppendLocked(path, entry, maxEntries);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static void AppendLocked(string path, FileMoveLogEntry entry, int maxEntries)
    {
        var entries = new Queue<string>();
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                try
                {
                    // Ignore an interrupted/malformed record without losing preceding valid records.
                    if (JsonSerializer.Deserialize<FileMoveLogEntry>(line)?.Items is null) continue;
                }
                catch (JsonException)
                {
                    continue;
                }
                entries.Enqueue(line);
                while (entries.Count >= maxEntries) entries.Dequeue();
            }
        }
        catch (FileNotFoundException) { }
        entries.Enqueue(JsonSerializer.Serialize(entry));

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true))
                {
                    foreach (var record in entries) writer.WriteLine(record);
                    writer.Flush();
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
