using System.Diagnostics;
using System.IO;
using System.Text;
using Path = System.IO.Path;

namespace Tfx;

internal static class GitStatusReader
{
    // Cache the first Git in an absolute PATH directory. Relative PATH entries
    // can resolve against the folder from which the application was launched.
    private static string? _resolvedGitPath;
    private static readonly object GitPathLock = new();

    private static string? ResolveGitExe()
    {
        lock (GitPathLock)
        {
            if (_resolvedGitPath is not null)
            {
                return _resolvedGitPath.Length == 0 ? null : _resolvedGitPath;
            }
            try
            {
                var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    var directory = dir.Trim().Trim('"');
                    if (!Path.IsPathFullyQualified(directory))
                    {
                        continue;
                    }
                    var candidate = Path.Combine(directory, "git.exe");
                    if (File.Exists(candidate))
                    {
                        _resolvedGitPath = candidate;
                        return candidate;
                    }
                }
            }
            catch
            {
            }
            _resolvedGitPath = "";
            return null;
        }
    }

    public static async Task<GitWorkingCopyStatus?> ReadAsync(
        string root,
        IReadOnlySet<string> trustedRoots,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (GitWorkingTree.FindTrustedRoot(root, trustedRoots) != root)
        {
            return null;
        }

        using var _ = PerformanceTrace.Begin($"git status({Path.GetFileName(root)})");
        var gitExe = ResolveGitExe();
        if (gitExe is null)
        {
            return null;
        }
        try
        {
            using var process = new Process();
            process.StartInfo.FileName = gitExe;
            process.StartInfo.WorkingDirectory = root;
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
            // Keep a shell's repository overrides from redirecting this scan.
            process.StartInfo.Environment.Remove("GIT_DIR");
            process.StartInfo.Environment.Remove("GIT_COMMON_DIR");
            process.StartInfo.Environment.Remove("GIT_WORK_TREE");
            process.StartInfo.Environment.Remove("GIT_INDEX_FILE");
            if (Path.GetDirectoryName(root) is { } parent)
            {
                process.StartInfo.Environment["GIT_CEILING_DIRECTORIES"] = parent;
            }
            // These settings reduce side effects within repositories the user
            // trusts. Git still reads the repository's own configuration.
            process.StartInfo.ArgumentList.Add("--no-optional-locks");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.fsmonitor=");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.hooksPath=NUL");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("protocol.file.allow=never");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.sshCommand=");
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.pager=cat");
            // -c core.quotepath=off avoids \xxx octal escapes for non-ASCII paths.
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("core.quotepath=off");
            process.StartInfo.ArgumentList.Add("status");
            process.StartInfo.ArgumentList.Add("--porcelain=v2");
            process.StartInfo.ArgumentList.Add("--branch");
            process.StartInfo.ArgumentList.Add("--untracked-files=normal");
            process.StartInfo.ArgumentList.Add("--no-renames");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                process.Start();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // git not on PATH — silently disable Git features.
                return null;
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            // Drain stderr too: git writes warnings there, and once the ~4KB
            // pipe buffer fills an unread stderr blocks git itself — every
            // status call then rides the 8s timeout and the badges never load.
            var stderrDrainTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var waitTask = process.WaitForExitAsync(cancellationToken);

            try
            {
                // Await (never block) the exit, with an 8s cap. Blocking here with
                // waitTask.Wait(...) would stall the calling thread for the whole
                // duration of `git status`; since this is awaited from the UI
                // thread, that froze the window on slow/large repos.
                await waitTask.WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
            }
            catch (TimeoutException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            if (process.ExitCode != 0)
            {
                return null;
            }

            var output = await stdoutTask;
            return GitStatusParser.Parse(root, output);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
