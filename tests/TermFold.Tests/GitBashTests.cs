using TermFold.Data;
using Xunit;

namespace TermFold.Tests;

public sealed class GitBashTests
{
    private static string FakeGit()
    {
        var root = Path.Combine(Path.GetTempPath(), "tf-git-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        File.WriteAllText(Path.Combine(root, "bin", "bash.exe"), "");
        File.WriteAllText(Path.Combine(root, "git-bash.exe"), "");
        return root;
    }

    [Fact]
    public void GitBashExeRunsAsBashInsideTheTerminal()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = FakeGit();
        try
        {
            var (exe, args) = ShellDiscovery.InTerminalGitBash(Path.Combine(root, "git-bash.exe"), ["--cd-to-home"]);
            Assert.Equal(Path.Combine(root, "bin", "bash.exe"), exe);
            Assert.Equal(["--login", "-i"], args);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void OtherProgramsAreLeftAlone()
    {
        var (exe, args) = ShellDiscovery.InTerminalGitBash(@"C:\Program Files\Git\bin\bash.exe", ["--login", "-i"]);
        Assert.Equal(@"C:\Program Files\Git\bin\bash.exe", exe);
        Assert.Equal(["--login", "-i"], args);
        Assert.Equal("pwsh.exe", ShellDiscovery.InTerminalGitBash("pwsh.exe", []).Executable);
    }
}
