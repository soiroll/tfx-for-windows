using Xunit;

namespace Tfx.Tests;

public class ShellPathTests
{
    [Theory]
    [InlineData("pwsh.exe", PathShell.PowerShell)]
    [InlineData("cmd", PathShell.Cmd)]
    [InlineData("BASH.EXE", PathShell.Bash)]
    [InlineData("bash.cmd", null)]
    public void ShellDetectionRequiresTheDirectExecutable(string executable, PathShell? shell)
    {
        Assert.Equal(shell, ShellPath.ForExecutable(executable));
    }

    [Fact]
    public void PowerShellLiteralPreservesApostropheInNormalName()
    {
        Assert.Equal("'C:\\photos\\Sam''s album.jpg'", ShellPath.Literal(@"C:\photos\Sam's album.jpg", PathShell.PowerShell));
    }

    [Theory]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201a')]
    [InlineData('\u201b')]
    public void PowerShellLiteralDoublesRecognizedUnicodeQuotes(char quote)
    {
        Assert.Equal($"'C:\\photos\\Sam{quote}{quote}s album.jpg'",
            ShellPath.Literal($@"C:\photos\Sam{quote}s album.jpg", PathShell.PowerShell));
    }

    [Theory]
    [InlineData("summary%2026.txt")]
    [InlineData("notes!.txt")]
    [InlineData("summary & notes.txt")]
    public void CmdRejectsPathsThatNeedContextSpecificEscaping(string path)
    {
        Assert.Throws<ArgumentException>(() => ShellPath.Literal(path, PathShell.Cmd));
    }

    [Fact]
    public void WindowsArgumentPreservesTrailingDirectorySeparator()
    {
        Assert.Equal("\"C:\\My Files\\\\\"", ShellPath.WindowsArgument(@"C:\My Files\"));
    }

    [Theory]
    [InlineData(PathShell.PowerShell, "'C:\\My Files\\report.txt'")]
    [InlineData(PathShell.Bash, "'C:\\My Files\\report.txt'")]
    [InlineData(PathShell.Cmd, "\"C:\\My Files\\report.txt\"")]
    public void BareScriptTokenUsesSelectedShell(PathShell shell, string expected)
    {
        var values = new Dictionary<string, string[]> { ["path"] = [@"C:\My Files\report.txt"] };
        Assert.Equal("print " + expected + "\n", ShellScriptTemplate.Expand("print {path}\n", values, shell));
    }

    [Fact]
    public void QuotedScriptTokenReportsUnsupportedContext()
    {
        var values = new Dictionary<string, string[]> { ["path"] = [@"C:\report.txt"] };
        Assert.Throws<ArgumentException>(() => ShellScriptTemplate.Expand("print \"{path}\"\n", values, PathShell.PowerShell));
    }

    [Theory]
    [InlineData("print \u201c{path}\u201d\n", PathShell.PowerShell)]
    [InlineData("# documentation for {path}\n", PathShell.PowerShell)]
    [InlineData("<# documentation for {path} #>\n", PathShell.PowerShell)]
    [InlineData("print --% {path}\n", PathShell.PowerShell)]
    [InlineData("print prefix\\ {path}\n", PathShell.Bash)]
    public void ScriptTokenRejectsAmbiguousParsingContexts(string template, PathShell shell)
    {
        var values = new Dictionary<string, string[]> { ["path"] = [@"C:\report.txt"] };
        Assert.Throws<ArgumentException>(() => ShellScriptTemplate.Expand(template, values, shell));
    }

    [Fact]
    public void PowerShellPathListProducesSeparateArguments()
    {
        var values = new Dictionary<string, string[]> { ["paths"] = [@"C:\one.txt", @"C:\two.txt"] };
        Assert.Equal("print 'C:\\one.txt' 'C:\\two.txt'\n",
            ShellScriptTemplate.Expand("print {paths}\n", values, PathShell.PowerShell));
    }

    [Fact]
    public void WindowsArgumentsKeepScriptFolderAndSelectedPathsSeparate()
    {
        var values = new Dictionary<string, string[]> { ["paths"] = [@"C:\{scripts}\one.txt", @"C:\My Files\two.txt"] };
        Assert.Equal("-File \"C:\\My Scripts\\inspect.ps1\" \"C:\\{scripts}\\one.txt\" \"C:\\My Files\\two.txt\"",
            ShellScriptTemplate.ExpandWindowsArguments("-File \"{scripts}\\inspect.ps1\" {paths}", values, @"C:\My Scripts"));
    }

    [Theory]
    [InlineData("--file={path}")]
    [InlineData("\"prefix {path} suffix\"")]
    [InlineData("\"{path}\"")]
    public void WindowsPathTokenRequiresAnEntireUnquotedArgument(string template)
    {
        var values = new Dictionary<string, string[]> { ["path"] = [@"C:\report.txt"] };
        Assert.Throws<ArgumentException>(() => ShellScriptTemplate.ExpandWindowsArguments(template, values));
    }
}
