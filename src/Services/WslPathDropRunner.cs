using System.Diagnostics;
using System.IO;
using System.Text;

namespace Tfx;

internal static class WslPathDropRunner
{
    internal static string SystemWsl => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");

    // Fixed script: the selected paths are separate positional arguments.
    // Access the default account shell and the distro's own path conversion
    // rules without loading that shell's interactive startup scripts.
    private const string TranslateScript = """
        uid=$(/usr/bin/id -u) || exit 1
        entry=$(/usr/bin/getent passwd "$uid") || exit 1
        shell=${entry##*:}
        case "$shell" in
            /bin/bash|/usr/bin/bash|/bin/sh|/usr/bin/sh|/bin/zsh|/usr/bin/zsh) ;;
            *) exit 2 ;;
        esac
        printf '%s\n' "$shell"
        for path do
            /usr/bin/wslpath -a -u "$path" || exit 1
        done
        """;

    internal static async Task<string> TranslateAsync(WslPathDrop session, string[] paths)
    {
        if (paths.Any(path => !WslPathDrop.IsDrivePath(path)))
            throw new ArgumentException("WSL path drops require absolute Windows drive paths.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var info = new ProcessStartInfo(SystemWsl)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(SystemWsl)!,
            StandardOutputEncoding = new UTF8Encoding(false, true)
        };
        foreach (var arg in session.SessionArguments())
            info.ArgumentList.Add(arg);
        foreach (var arg in new[] { "--exec", "/bin/sh", "-c", TranslateScript.Replace("\r\n", "\n", StringComparison.Ordinal), "tfx-path-drop" })
            info.ArgumentList.Add(arg);
        foreach (var path in paths)
            info.ArgumentList.Add(path);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start WSL.");
        try
        {
            var stdout = ReadOutputAsync(process.StandardOutput, timeout.Token);
            var stderr = ReadOutputAsync(process.StandardError, timeout.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token))
                .WaitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode == 2)
                throw new ArgumentException("WSL path drops require Bash, sh, or Zsh as the default shell.");
            if (process.ExitCode != 0 || (await stderr) is null)
                throw new ArgumentException("Could not translate paths in WSL.");
            return WslPathDrop.FormatResult((await stdout) ?? "", paths.Length)
                ?? throw new ArgumentException("Could not translate paths in WSL.");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
            }
        }
    }

    // Continue draining both streams when the limit is exceeded so the child
    // cannot deadlock while writing to a full pipe. Oversized output is rejected.
    private static async Task<string?> ReadOutputAsync(StreamReader reader, CancellationToken token)
    {
        const int limit = 256 * 1024;
        var output = new StringBuilder();
        var buffer = new char[4096];
        var exceeded = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > limit)
                exceeded = true;
            if (!exceeded)
                output.Append(buffer, 0, count);
        }
        return exceeded ? null : output.ToString();
    }
}
