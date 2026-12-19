using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Path = System.IO.Path;

namespace Tfx;

internal static class GitStatusReader
{
    private const int MaxStatusChars = 8 * 1024 * 1024;
    private const long MaxGitExecutableBytes = 128 * 1024 * 1024;

    internal sealed record ApprovalCandidate(GitTrustSnapshot Snapshot, string Executable);

    private static string? ResolveGitExe(string? configuredExecutable)
    {
        // An explicitly configured absolute executable takes precedence.
        // Neither PATH nor the browsed folder participates in selection.
        if (configuredExecutable is not null)
        {
            var executable = ValidateGitExe(configuredExecutable);
            if (executable is null)
                return null;
            // Git for Windows' cmd/git.exe and bin/git.exe can be wrappers.
            // Bind approval to the actual implementation when given one of
            // the usual wrapper paths in a PortableGit installation.
            var directory = new FileInfo(executable).Directory!;
            if (directory.Name.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
                directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) &&
                !directory.Parent!.Name.Equals("mingw64", StringComparison.OrdinalIgnoreCase))
            {
                return ValidateGitExe(Path.Combine(directory.Parent!.FullName, "mingw64", "bin", "git.exe"));
            }
            return executable;
        }

        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            try
            {
                var programFiles = Environment.GetFolderPath(folder);
                if (!Path.IsPathFullyQualified(programFiles))
                {
                    continue;
                }
                var candidate = Path.Combine(programFiles, "Git", "mingw64", "bin", "git.exe");
                if (ValidateGitExe(candidate) is { } executable)
                {
                    return executable;
                }
            }
            catch
            {
            }
        }
        return null;
    }

    private static string? ValidateGitExe(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path))
                return null;
            var fullPath = Path.GetFullPath(path);
            if (fullPath.Length < 3 || !char.IsAsciiLetter(fullPath[0]) ||
                fullPath[1] != ':' || fullPath[2] != '\\' ||
                new DriveInfo(fullPath[..3]).DriveType != DriveType.Fixed ||
                !Path.GetFileName(fullPath).Equals("git.exe", StringComparison.OrdinalIgnoreCase) ||
                fullPath[3..].Split('\\').Any(part => part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':')))
                return null;

            var file = new FileInfo(fullPath);
            var ancestors = new Stack<DirectoryInfo>();
            for (var directory = file.Directory; directory is not null; directory = directory.Parent)
                ancestors.Push(directory);
            if (ancestors.Any(directory =>
                (directory.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory))
                return null;
            return (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0
                ? fullPath : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public static ApprovalCandidate? CaptureApproval(string? path, string? configuredExecutable) =>
        CaptureApproval(path, configuredExecutable, out _);

    public static ApprovalCandidate? CaptureApproval(string? path, string? configuredExecutable, out string? failure)
    {
        if (WslGitPath.IsWslPath(path))
            return WslGitStatusReader.CaptureApproval(path, out failure);
        var repository = GitTrustSnapshot.Capture(path, out failure);
        if (repository is null)
            return null;
        failure = "Git status unavailable: Git executable could not be verified.";
        if (ResolveGitExe(configuredExecutable) is not { } executable)
            return null;
        try
        {
            using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxGitExecutableBytes)
                return null;
            var executableHash = Convert.ToHexString(SHA256.HashData(stream));
            if (ValidateGitExe(executable) != executable)
                return null;
            var fields = repository.Fingerprint + "\n" + executable + "\n" + executableHash;
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fields)));
            failure = null;
            return new ApprovalCandidate(new GitTrustSnapshot(repository.Root, fingerprint), executable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public static async Task<(GitWorkingCopyStatus? Status, bool TrustValid)> ReadAsync(
        string path,
        GitTrustSnapshot approval,
        string? configuredExecutable,
        Func<Process, bool> launch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (WslGitPath.IsWslPath(path) || WslGitPath.IsWslPath(approval.Root))
            return await WslGitStatusReader.ReadAsync(path, approval, launch, cancellationToken);
        var candidate = CaptureApproval(path, configuredExecutable);
        if (candidate is null || candidate.Snapshot != approval)
        {
            return (null, CaptureApproval(approval.Root, configuredExecutable)?.Snapshot == approval);
        }

        var root = approval.Root;
        using var _ = PerformanceTrace.Begin($"git status({Path.GetFileName(root)})");
        var gitExe = candidate.Executable;
        try
        {
            using var job = new JobObject(512L * 1024 * 1024);
            using var process = new Process();
            process.StartInfo.FileName = gitExe;
            process.StartInfo.WorkingDirectory = Path.GetDirectoryName(gitExe)!;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.RedirectStandardInput = true;
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
            // Exclude inherited Git configuration, executable overrides and
            // environment-driven repository redirection.
            var environment = process.StartInfo.Environment;
            environment.Clear();
            environment["SystemRoot"] = Path.GetDirectoryName(Environment.SystemDirectory)!;
            environment["WINDIR"] = environment["SystemRoot"];
            environment["GIT_CONFIG_NOSYSTEM"] = "1";
            environment["GIT_CONFIG_GLOBAL"] = "NUL";
            environment["GIT_COMMON_DIR"] = Path.Combine(root, ".git");
            environment["GIT_TERMINAL_PROMPT"] = "0";
            environment["GIT_NO_LAZY_FETCH"] = "1";
            environment["GIT_ATTR_NOSYSTEM"] = "1";
            environment["PATH"] = Path.GetDirectoryName(gitExe) + Path.PathSeparator + Environment.SystemDirectory;
            process.StartInfo.ArgumentList.Add("--git-dir=" + Path.Combine(root, ".git"));
            process.StartInfo.ArgumentList.Add("--work-tree=" + root);
            process.StartInfo.ArgumentList.Add("--no-pager");
            process.StartInfo.ArgumentList.Add("--no-optional-locks");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.fsmonitor=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.hooksPath=NUL");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("protocol.allow=never");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("submodule.recurse=false");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.attributesFile=NUL");
            // -c core.quotepath=off avoids \xxx octal escapes for non-ASCII paths.
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=off");
            process.StartInfo.ArgumentList.Add("status");
            process.StartInfo.ArgumentList.Add("--porcelain=v2");
            process.StartInfo.ArgumentList.Add("--branch");
            process.StartInfo.ArgumentList.Add("--untracked-files=normal");
            process.StartInfo.ArgumentList.Add("--no-renames");
            process.StartInfo.ArgumentList.Add("--ignore-submodules=all");

            // Deny config writes/deletes while Git reads it. The additional
            // snapshot checks catch observable path or metadata replacement.
            using var configLease = new FileStream(Path.Combine(root, ".git", "config"),
                FileMode.Open, FileAccess.Read, FileShare.Read);
            // Block replacement and writes to the exact executable during the
            // scan. Its runtime DLLs remain part of the trusted installation.
            using var executableLease = new FileStream(gitExe, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (CaptureApproval(path, configuredExecutable) != candidate)
                {
                    return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
                }
                if (!launch(process))
                {
                    return (null, false);
                }
                if (!job.Assign(process))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
                }
                process.StandardInput.Close();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Missing or unusable installation — leave Git status blank.
                return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
            }

            var stdoutTask = ReadStatusOutputAsync(process.StandardOutput, cancellationToken);
            var stderrDrainTask = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
            var waitTask = process.WaitForExitAsync(cancellationToken);

            try
            {
                // A child process can keep a redirected pipe open after Git exits.
                await Task.WhenAll(waitTask, stdoutTask, stderrDrainTask)
                    .WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
            }
            catch (TimeoutException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            if (process.ExitCode != 0)
            {
                return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
            }

            var output = await stdoutTask;
            if (CaptureApproval(path, configuredExecutable) != candidate)
            {
                return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
            }
            return (output is null ? null : GitStatusParser.Parse(root, output), true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (null, CaptureApproval(root, configuredExecutable)?.Snapshot == approval);
        }
    }

    private static async Task<string?> ReadStatusOutputAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];
        var output = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            if (read > MaxStatusChars - output.Length)
            {
                // Keep draining so Git can exit normally, and skip this snapshot.
                await reader.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
                return null;
            }
            output.Append(buffer, 0, read);
        }
        return output.ToString();
    }
}
