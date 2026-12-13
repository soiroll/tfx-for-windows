using Xunit;

namespace Tfx.Tests;

public class TerminalLauncherTests
{
    [Theory]
    [InlineData("", "", @"E:\", "-d \"E:\\\\\"")]
    [InlineData("wt.exe", "-d \"{path}\" new-tab", @"E:\", "-d \"E:\\\\\" new-tab")]
    [InlineData("wt.exe", "-d {path}", @"\\server\share\", "-d \"\\\\server\\share\\\\\"")]
    [InlineData("wt.exe", "-d {path}", @"E:\My Folder", "-d \"E:\\My Folder\"")]
    public void ResolveCommandQuotesWorkingDirectory(
        string command, string template, string directory, string expectedArguments)
    {
        var (executable, arguments) = TerminalLauncher.ResolveCommand(command, template, directory);

        Assert.Equal("wt.exe", executable);
        Assert.Equal(expectedArguments, arguments);
    }
}
