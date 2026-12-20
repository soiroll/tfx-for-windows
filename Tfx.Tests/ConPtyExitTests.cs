using System.Text;
using Xunit;

namespace Tfx.Tests;

public sealed class ConPtyExitTests
{
    [Fact]
    public async Task ImmediateProcessExitDrainsTheFinalOutput()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;

        using var output = new MemoryStream();
        using var pty = new ConPty();
        var finished = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pty.OutputReceived += chunk => output.Write(chunk);
        pty.Exited += () => finished.TrySetResult(Encoding.UTF8.GetString(output.ToArray()));
        pty.OutputFailed += failure => finished.TrySetException(failure);

        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        // VSTest redirects its standard output. Target the child's console
        // device explicitly so the test observes ConPTY's output pipe.
        var command = $"\"{cmd}\" /d /q /c \"(for /L %i in (1,1,3000) do @echo TFX-EXIT-%i) >CON & echo TFX-FINAL-OUTPUT >CON\"";
        pty.Start(command, Path.GetTempPath(), 80, 25);

        var text = await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("TFX-FINAL-OUTPUT", text);
    }
}
