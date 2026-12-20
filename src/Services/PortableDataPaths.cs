using System.IO;

namespace Tfx;

internal static class PortableDataPaths
{
    internal static string SelectDirectory(string executableDirectory, string name, string fallbackDirectory)
    {
        var portable = Path.Combine(executableDirectory, "data", name);
        try
        {
            Directory.CreateDirectory(portable);
            var probePath = Path.Combine(portable, ".write-test-" + Guid.NewGuid().ToString("N"));
            using (var probe = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       1, FileOptions.DeleteOnClose))
            {
                probe.WriteByte(0);
            }
            return portable;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        Directory.CreateDirectory(fallbackDirectory);
        return fallbackDirectory;
    }

    internal static void AppendCrashLog(string executableDirectory, string fallbackDirectory, string entry)
    {
        var portable = Path.Combine(executableDirectory, "data", "logs");
        try
        {
            Directory.CreateDirectory(portable);
            File.AppendAllText(Path.Combine(portable, "crash.log"), entry);
            return;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        Directory.CreateDirectory(fallbackDirectory);
        File.AppendAllText(Path.Combine(fallbackDirectory, "crash.log"), entry);
    }
}
