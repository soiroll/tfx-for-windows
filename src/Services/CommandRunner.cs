using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Path = System.IO.Path;

namespace Tfx;

/// <summary>
/// Evaluates user-defined <see cref="UserCommand"/> entries against the current
/// selection and launches matching ones as external processes (fire-and-forget).
/// This is the shell-script alternative to an embedded scripting runtime: tfx
/// hands the work off to whatever interpreter the user names in <c>run</c>.
/// </summary>
internal static class CommandRunner
{
    /// <summary>
    /// True when <paramref name="command"/> should appear in the current context.
    /// <paramref name="selection"/> excludes the ".." parent row (may be empty).
    /// <paramref name="isGitRepo"/> reports whether the current folder is inside a
    /// Git working copy, for the <c>requireGit</c> filter.
    /// </summary>
    public static bool Matches(UserCommand command, IReadOnlyList<FileItem> selection, bool isGitRepo)
    {
        if (command.RequireGit && !isGitRepo)
        {
            return false;
        }

        // target = "current" ignores the selection and acts on the current folder
        // (e.g. git push from the empty area). It needs no items selected.
        if (command.Target == "current")
        {
            return true;
        }

        if (selection.Count == 0)
        {
            return false;
        }

        // Selection-count filter.
        if (command.Selection == "single" && selection.Count != 1)
        {
            return false;
        }
        if (command.Selection == "multiple" && selection.Count < 2)
        {
            return false;
        }

        foreach (var item in selection)
        {
            // Target filter (file / folder).
            if (command.Target == "file" && item.IsDirectory)
            {
                return false;
            }
            if (command.Target == "folder" && !item.IsDirectory)
            {
                return false;
            }

            // Extension filter (files only; folders have no extension to match).
            if (HasExtensionFilter(command) && !item.IsDirectory)
            {
                var ext = Path.GetExtension(item.Name).TrimStart('.').ToLowerInvariant();
                if (!command.Extensions.Contains(ext))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool HasExtensionFilter(UserCommand command) =>
        command.Extensions.Count > 0 && !command.Extensions.Contains("*");

    private static (string Executable, string Arguments, string? ScriptPath, bool DirectProcess) PrepareInvocation(
        UserCommand command, IReadOnlyList<FileItem> selection, string cwd, string scriptsDir, string defaultShell)
    {
        var first = selection.Count > 0 ? selection[0].FullPath : cwd;
        var values = new Dictionary<string, string[]>
        {
            ["path"] = [first], ["paths"] = selection.Count > 0 ? selection.Select(i => i.FullPath).ToArray() : [cwd],
            ["cwd"] = [cwd], ["dir"] = [selection.Count > 0 ? Path.GetDirectoryName(first) ?? first : cwd],
            ["name"] = [Path.GetFileName(first)], ["stem"] = [Path.GetFileNameWithoutExtension(first)],
            ["ext"] = [Path.GetExtension(first).TrimStart('.')]
        };
        // Expand configured environment references before inserting the scripts folder.
        var template = Environment.ExpandEnvironmentVariables(command.Run);
        if (template.Contains('\n'))
        {
            var (shellExe, _) = SplitCommandLine(command.Shell ?? defaultShell);
            if (shellExe.Length == 0) shellExe = "powershell.exe";
            var shell = ShellPath.ForExecutable(shellExe)
                ?? throw new ArgumentException("Multiline commands require PowerShell, cmd, or Bash configured directly.");
            var script = ShellScriptTemplate.Expand(template, values, shell, scriptsDir);
            var (arguments, scriptPath) = PrepareScript(script, shell);
            return (shellExe, arguments, scriptPath, true);
        }

        var (executable, args) = SplitCommandLine(template);
        if (ShellScriptTemplate.HasPathTokens(executable))
            throw new ArgumentException("The executable must be specified in the command configuration.");
        executable = executable.Replace("{scripts}", scriptsDir, StringComparison.Ordinal);
        if (!ShellScriptTemplate.HasPathTokens(args))
            return (executable, args.Replace("{scripts}", scriptsDir, StringComparison.Ordinal), null, false);

        var extension = Path.GetExtension(executable);
        if (extension.Length > 0 && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".com", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Specify an executable to use path tokens in a single-line command.");

        var shellName = Path.GetFileNameWithoutExtension(executable).ToLowerInvariant();
        if (shellName is "cmd" or "pwsh" or "powershell" or "bash" or "sh" or "wsl")
        {
            var scriptFile = Regex.Match(args,
                "^(?:(?:-NoProfile|-NoLogo|-NonInteractive|-NoExit|-ExecutionPolicy[ \\t]+[a-z]+)[ \\t]+)*-File[ \\t]+(\"[^\"]+\"|[^ \\t\"]+)(?=[ \\t]|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (shellName is not ("pwsh" or "powershell") || !scriptFile.Success
                || ShellScriptTemplate.HasPathTokens(scriptFile.Groups[1].Value))
                throw new ArgumentException("Use a multiline command for shell code containing path tokens, or -File to invoke a script.");
        }
        return (executable, ShellScriptTemplate.ExpandWindowsArguments(args, values, scriptsDir), null, true);
    }

    /// <summary>
    /// Launches the command as an external process (fire-and-forget).
    /// <paramref name="cwd"/> is the current folder, used as the
    /// working directory and for the <c>{cwd}</c> token.
    /// </summary>
    public static bool Run(UserCommand command, IReadOnlyList<FileItem> selection, string cwd, string scriptsDir, string shellCommandLine, out string? error) =>
        Start(command, selection, cwd, scriptsDir, shellCommandLine, null, null, out error);

    /// <summary>
    /// Runs the command with its stdout/stderr redirected, streaming each line to
    /// <paramref name="onLine"/> (already marshalled is the caller's job). Used by
    /// the terminal pane's read-only Output tab. Returns false (with an error) if
    /// the process can't be started. Lines arrive on background threads.
    /// </summary>
    public static bool RunCaptured(
        UserCommand command,
        IReadOnlyList<FileItem> selection,
        string cwd,
        string scriptsDir,
        string shellCommandLine,
        Action<string> onLine,
        Action? onExit,
        out string? error) =>
        Start(command, selection, cwd, scriptsDir, shellCommandLine, onLine, onExit, out error);

    private static bool Start(
        UserCommand command, IReadOnlyList<FileItem> selection, string cwd, string scriptsDir,
        string shellCommandLine, Action<string>? onLine, Action? onExit, out string? error)
    {
        error = null;
        var workDir = WorkingDirectoryFor(selection, cwd);
        string? scriptPath = null;
        try
        {
            var (exe, args, file, directProcess) = PrepareInvocation(command, selection, cwd, scriptsDir, shellCommandLine);
            scriptPath = file;
            if (string.IsNullOrWhiteSpace(exe))
            {
                error = "empty command";
                return false;
            }

            var startInfo = new ProcessStartInfo(exe)
            {
                Arguments = args,
                WorkingDirectory = workDir,
                UseShellExecute = onLine is null && !directProcess
            };

            if (onLine is not null)
            {
                var process = StartWithOutput(startInfo, onLine);
                try
                {
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                }
                finally
                {
                    _ = CompleteProcessAsync(process, scriptPath, onExit);
                    scriptPath = null;
                }
            }
            else if (Process.Start(startInfo) is { } process)
            {
                if (scriptPath is not null)
                {
                    _ = CompleteProcessAsync(process, scriptPath, null);
                    scriptPath = null;
                }
                else
                {
                    process.Dispose();
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            DeleteScript(scriptPath);
        }
    }

    private static Process StartWithOutput(ProcessStartInfo startInfo, Action<string> onLine)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;

        var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += WriteLine;
        process.ErrorDataReceived += WriteLine;
        try
        {
            process.Start();
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }

        void WriteLine(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is { } line)
            {
                onLine(line);
            }
        }
    }

    /// <summary>
    /// Working directory for a command: the first selected item's folder, or the
    /// current folder when nothing is selected; falls back to the user profile if
    /// neither exists (e.g. inside a zip).
    /// </summary>
    private static string WorkingDirectoryFor(IReadOnlyList<FileItem> selection, string cwd)
    {
        var dir = selection.Count > 0
            ? (Path.GetDirectoryName(selection[0].FullPath) ?? cwd)
            : cwd;
        return Directory.Exists(dir) ? dir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private static (string Arguments, string ScriptPath) PrepareScript(string script, PathShell shell)
    {
        var directory = Path.Combine(Path.GetTempPath(), "tfx", "commands");
        Directory.CreateDirectory(directory);
        var extension = shell switch
        {
            PathShell.Cmd => ".bat",
            PathShell.Bash => ".sh",
            _ => ".ps1"
        };
        var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + extension);
        var arguments = shell switch
        {
            PathShell.Cmd => "/d /v:off /s /c \"" + ShellPath.Literal(path, shell) + "\"",
            PathShell.Bash => "-- " + ShellPath.WindowsArgument(path),
            _ => "-NoProfile -ExecutionPolicy Bypass -File " + ShellPath.WindowsArgument(path)
        };
        if (shell == PathShell.Bash) script = script.Replace("\r\n", "\n", StringComparison.Ordinal);

        var created = false;
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            created = true;
            // Windows PowerShell requires a BOM to read the script as UTF-8.
            using var writer = new StreamWriter(file, new UTF8Encoding(shell == PathShell.PowerShell));
            writer.Write(script);
            return (arguments, path);
        }
        catch
        {
            if (created) DeleteScript(path);
            throw;
        }
    }

    private static async Task CompleteProcessAsync(Process process, string? scriptPath, Action? onExit)
    {
        using (process)
        {
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            finally { DeleteScript(scriptPath); }
        }
        onExit?.Invoke();
    }

    private static void DeleteScript(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Splits a command line into (executable, arguments). A leading double-quote
    /// keeps a spaced executable path intact; otherwise the first whitespace run
    /// separates the two.
    /// </summary>
    internal static (string Executable, string Arguments) SplitCommandLine(string commandLine)
    {
        var s = commandLine.TrimStart();
        if (s.Length == 0)
        {
            return ("", "");
        }

        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            if (end > 0)
            {
                var exe = s[1..end];
                var rest = s[(end + 1)..].TrimStart();
                return (exe, rest);
            }
            return (s.Trim('"'), "");
        }

        var space = s.IndexOfAny([' ', '\t']);
        return space < 0 ? (s, "") : (s[..space], s[(space + 1)..].TrimStart());
    }
}
