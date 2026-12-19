using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Tfx;

/// <summary>Runs the fixed guest helper through the system WSL launcher.</summary>
internal static class WslGitStatusReader
{
    private const int MaxStatusChars = 8 * 1024 * 1024;
    private const string Unavailable = "Git status unavailable: WSL repository or sandbox could not be verified.";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Lazy<string> Helper = new(() =>
    {
        using var stream = typeof(WslGitStatusReader).Assembly.GetManifestResourceStream("Tfx.WslGitStatus.py")
            ?? throw new IOException("Missing WSL Git helper.");
        using var reader = new StreamReader(stream, StrictUtf8);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    });

    private sealed record Result(int ExitCode, string? Output);

    internal static GitStatusReader.ApprovalCandidate? CaptureApproval(string? path, out string? failure)
    {
        var candidate = CaptureApprovalAsync(path, CancellationToken.None).GetAwaiter().GetResult();
        failure = candidate is null ? Unavailable : null;
        return candidate;
    }

    private static async Task<GitStatusReader.ApprovalCandidate?> CaptureApprovalAsync(string? path, CancellationToken token)
    {
        if (WslGitPath.Parse(path) is not { } wsl)
            return null;
        try
        {
            var result = await RunAsync(wsl, "capture", null, p => p.Start(), token).ConfigureAwait(false);
            if (result is not { ExitCode: 0, Output: { } output })
                return null;
            using var json = JsonDocument.Parse(output);
            var data = json.RootElement;
            var linuxRoot = data.GetProperty("root").GetString();
            var fingerprint = data.GetProperty("fingerprint").GetString();
            var config = Convert.FromBase64String(data.GetProperty("configBase64").GetString()!);
            if (linuxRoot is null || !linuxRoot.StartsWith('/') ||
                fingerprint is null || fingerprint.Length != 64 ||
                !fingerprint.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ||
                config.Length is <= 0 or > 64 * 1024 ||
                !GitTrustSnapshot.IsAllowedConfig(StrictUtf8.GetString(config)))
                return null;
            var root = WslGitPath.FromLinuxPath(wsl.Distribution, linuxRoot);
            if (root is null || root.LinuxPath != linuxRoot || root.GetRelativePath(wsl) is null)
                return null;
            return new(new GitTrustSnapshot(root.CanonicalPath, fingerprint),
                $"WSL ({wsl.Distribution}): /usr/bin/git via bubblewrap");
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or InvalidOperationException
                                   or KeyNotFoundException or IOException)
        {
            return null;
        }
    }

    internal static async Task<(GitWorkingCopyStatus? Status, bool TrustValid)> ReadAsync(
        string path, GitTrustSnapshot approval, Func<Process, bool> launch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (WslGitPath.Parse(path) is not { } wsl ||
            (await CaptureApprovalAsync(path, token).ConfigureAwait(false))?.Snapshot != approval)
            return (null, (await CaptureApprovalAsync(approval.Root, token).ConfigureAwait(false))?.Snapshot == approval);

        var result = await RunAsync(wsl, "status", approval.Fingerprint, launch, token).ConfigureAwait(false);
        if (result is { ExitCode: 3 })
            return (null, false);
        if (result is not { ExitCode: 0, Output: { } output })
            return (null, true);
        return (GitStatusParser.ParseNul(approval.Root, output), true);
    }

    internal static async Task<string?> ReadBranchAsync(string? path, CancellationToken token)
    {
        if (WslGitPath.Parse(path) is not { } wsl)
            return null;
        var result = await RunAsync(wsl, "branch", null, p => p.Start(), token).ConfigureAwait(false);
        if (result is not { ExitCode: 0, Output: { } output })
            return null;
        var branch = output.TrimEnd('\n');
        return branch.Length is > 0 and <= 4096 && !branch.Any(c => char.IsControl(c) ||
            char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ? branch : null;
    }

    private static async Task<Result?> RunAsync(WslGitPath path, string mode, string? expected,
        Func<Process, bool> launch, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var executable = Path.Combine(Environment.SystemDirectory, "wsl.exe");
        using var process = new Process();
        var info = process.StartInfo;
        info.FileName = executable;
        info.WorkingDirectory = Environment.SystemDirectory;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.RedirectStandardInput = true;
        info.StandardOutputEncoding = StrictUtf8;
        info.Environment.Clear();
        info.Environment["SystemRoot"] = Path.GetDirectoryName(Environment.SystemDirectory)!;
        info.Environment["WINDIR"] = info.Environment["SystemRoot"];
        try
        {
            foreach (var arg in new[] { "--distribution", path.Distribution, "--cd", "/", "--exec",
                         "/usr/bin/python3", "-I", "-S", "-c", Helper.Value, mode, path.Distribution, path.LinuxPath })
                info.ArgumentList.Add(arg);
            if (expected is not null)
                info.ArgumentList.Add(expected);
            token.ThrowIfCancellationRequested();
            if (!launch(process))
                return null;

            process.StandardInput.Close();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var limit = mode == "status" ? MaxStatusChars : 128 * 1024;
            var stdout = ReadOutputAsync(process.StandardOutput, limit, timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token))
                .WaitAsync(timeout.Token).ConfigureAwait(false);
            return new Result(process.ExitCode, await stdout.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or
                                   InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    private static async Task<string?> ReadOutputAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var buffer = new char[4096];
        var output = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            if (count > limit - output.Length)
                return null;
            output.Append(buffer, 0, count);
        }
        return output.ToString();
    }
}
