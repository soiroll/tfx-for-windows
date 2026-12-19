using Xunit;

namespace Tfx.Tests;

public class WslPathDropTests
{
    private const string SystemWsl = @"C:\Windows\System32\wsl.exe";

    [Fact]
    public void PreparesMixedDriveAndWslPaths()
    {
        var session = new WslPathDrop("Ubuntu", null, null);
        Assert.Equal(new[] { @"E:\file.txt", "/home/Sam's 日本語.txt", "/" },
            session.PreparePaths(new[] { @"E:\file.txt", @"\\wsl.localhost\ubuntu\home\Sam's 日本語.txt", @"\\wsl$\Ubuntu\" }));
    }

    [Theory]
    [InlineData(@"\\wsl.localhost\Ubuntu", "/")]
    [InlineData(@"\\wsl$\Ubuntu\home\a & b", "/home/a & b")]
    [InlineData(@"\\WSL.LOCALHOST\UBUNTU\home\", "/home/")]
    [InlineData("\\\\wsl$\\Ubuntu\\home\\\"$()`!.txt", "/home/\"$()`!.txt")]
    public void PreparesWslUncPaths(string path, string expected)
    {
        Assert.Equal(new[] { expected }, new WslPathDrop("Ubuntu", null, null).PreparePaths(new[] { path }));
    }

    [Theory]
    [InlineData(@"\\wsl$\Other\home")]
    [InlineData(@"\\wsl$\Ubuntu-22.04\home")]
    [InlineData(@"\\server\Ubuntu\home")]
    [InlineData(@"\\?\UNC\wsl$\Ubuntu\home")]
    [InlineData(@"/home/file")]
    [InlineData(@"\\wsl$\Ubuntu\..\home")]
    [InlineData(@"\\wsl$\Ubuntu\home\\file")]
    [InlineData(@"\\wsl$\Ubuntu\home\\")]
    [InlineData(@"\\wsl$\Ubuntu\home/file")]
    [InlineData("\\\\wsl$\\Ubuntu\\bad\nname")]
    public void RejectsUnsupportedPathsInMixedSelection(string path)
    {
        var session = new WslPathDrop("Ubuntu", null, null);
        Assert.Throws<ArgumentException>(() => session.PreparePaths(new[] { @"C:\ok", path }));
    }

    [Fact]
    public void ParsesConfiguredUbuntuWithZshDefault()
    {
        var session = WslPathDrop.Parse("wsl.exe -d Ubuntu-22.04 --cd /mnt/e/", SystemWsl, out var launch);
        Assert.NotNull(session);
        Assert.Equal("Ubuntu-22.04", session.Distribution);
        Assert.Null(session.User);
        Assert.Equal("/mnt/e/", session.WorkingDirectory);
        Assert.Equal("\"" + SystemWsl + "\" -d Ubuntu-22.04 --cd /mnt/e/", launch);
    }

    [Fact]
    public void ParsesQuotedExecutableAndOptions()
    {
        var configured = "\"" + SystemWsl + "\" --distribution \"My Ubuntu\" --user alice --cd \"/home/alice/my dir\"";
        var session = WslPathDrop.Parse(configured, SystemWsl, out var launch);
        Assert.NotNull(session);
        Assert.Equal("My Ubuntu", session.Distribution);
        Assert.Equal("alice", session.User);
        Assert.Equal("/home/alice/my dir", session.WorkingDirectory);
        Assert.Equal(new[] { "--distribution", "My Ubuntu", "--user", "alice" }, session.SessionArguments());
        Assert.Equal(configured, launch);
    }

    [Theory]
    [InlineData("wsl.exe")]
    [InlineData("wsl.exe --cd /mnt/e/")]
    [InlineData("wsl.exe -d")]
    [InlineData("wsl.exe -d --exec")]
    [InlineData("wsl.exe -d Ubuntu -d Other")]
    [InlineData("wsl.exe -d Ubuntu -u user --user other")]
    [InlineData("wsl.exe -d Ubuntu --cd / --cd /tmp")]
    [InlineData("wsl.exe -d Ubuntu --exec zsh")]
    [InlineData("wsl.exe -d Ubuntu bash")]
    [InlineData("wsl.exe -d Ubuntu --shell-type none")]
    [InlineData("wsl.exe -d \"Ubuntu")]
    [InlineData("wsl.exe -d \"Ubuntu\"extra")]
    [InlineData("wsl.exe -d Ubuntu\n--exec")]
    [InlineData(@"C:\Users\alice\wsl.exe -d Ubuntu")]
    [InlineData("cmd.exe /c wsl.exe -d Ubuntu")]
    public void RejectsUnboundOrAmbiguousLaunches(string commandLine)
    {
        Assert.Null(WslPathDrop.Parse(commandLine, SystemWsl, out var launch));
        Assert.Equal(commandLine, launch);
    }

    [Theory]
    [InlineData(@"E:\my dir\Sam's 日本語.txt", true)]
    [InlineData(@"C:\", true)]
    [InlineData(@"e:\file&name.txt", true)]
    [InlineData(@"E:file.txt", false)]
    [InlineData(@"\file.txt", false)]
    [InlineData(@"\\wsl.localhost\Ubuntu\home", false)]
    [InlineData(@"\\server\share\file.txt", false)]
    [InlineData(@"\\?\C:\file.txt", false)]
    [InlineData(@"C:\file.txt:ads", false)]
    [InlineData("C:\\file\n.txt", false)]
    public void ValidatesWindowsDrivePath(string path, bool expected)
    {
        Assert.Equal(expected, WslPathDrop.IsDrivePath(path));
    }

    [Theory]
    [InlineData("/bin/zsh")]
    [InlineData("/usr/bin/bash")]
    [InlineData("/bin/sh")]
    public void FormatsTranslatedPathsUsingPosixLiterals(string shell)
    {
        Assert.Equal("'/drives/e/my dir/Sam'\"'\"'s 日本語.txt' '/drives/e/file&name.txt' ",
            WslPathDrop.FormatResult(shell + "\n/drives/e/my dir/Sam's 日本語.txt\n/drives/e/file&name.txt\n", 2));
    }

    [Theory]
    [InlineData("/usr/bin/fish\n/mnt/e/file\n", 1)]
    [InlineData("/bin/zsh\nrelative\n", 1)]
    [InlineData("/bin/zsh\n/a\n", 2)]
    [InlineData("/bin/zsh\n/a\n/b\n", 1)]
    [InlineData("/bin/zsh\n/a", 1)]
    [InlineData("/bin/zsh\n/a\r\n", 1)]
    [InlineData("/bin/zsh\n/a\u001b\n", 1)]
    public void RejectsInvalidOrIncompleteResults(string output, int count)
    {
        Assert.Null(WslPathDrop.FormatResult(output, count));
    }
}
