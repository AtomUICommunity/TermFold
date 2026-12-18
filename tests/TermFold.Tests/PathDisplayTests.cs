using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class PathDisplayTests
{
    private const string Home = @"C:\Users\dev";

    [Theory]
    [InlineData(@"D:\Codes\app", 40, @"D:\Codes\app")]
    [InlineData(@"D:\Codes\groupcli-clone\src\TermFold.Desktop", 30, @"D:\…\src\TermFold.Desktop")]
    [InlineData(@"D:\Codes\groupcli-clone\src\TermFold.Desktop", 22, @"D:\…\TermFold.Desktop")]
    [InlineData(@"D:\Codes\a-very-long-folder-name-indeed", 12, "…name-indeed")]
    [InlineData(@"D:\", 10, @"D:\")]
    [InlineData(@"D:\Codes\app\", 40, @"D:\Codes\app")]
    [InlineData("", 10, "")]
    public void KeepsTheLastFolderWhole(string path, int width, string expected) =>
        Assert.Equal(expected, PathDisplay.Compact(path, width, Home));

    [Theory]
    [InlineData(@"C:\Users\dev", @"C:\Users\dev")]
    [InlineData(@"C:\Users\dev\Codes\app", @"~\Codes\app")]
    [InlineData(@"c:\users\DEV\Codes", @"~\Codes")]
    [InlineData(@"C:\Users\developer\Codes", @"C:\Users\developer\Codes")]
    public void ReplacesTheHomeFolder(string path, string expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Equal(expected, PathDisplay.Compact(path, 60, Home));
    }

    [Fact]
    public void UnixAndUncPathsKeepTheirRoot()
    {
        Assert.Equal("/…/project/src", PathDisplay.Compact("/home/someone/work/project/src", 16, Home));
        Assert.Equal(@"\\server\share\…\deep\leaf", PathDisplay.Compact(@"\\server\share\a\b\c\deep\leaf", 28, Home));
    }

    [Fact]
    public void CountsCjkAsDoubleWidth()
    {
        // "项目代码" is 8 columns wide: the parent does not fit beside it, the last folder alone does.
        Assert.Equal(@"D:\…\项目代码", PathDisplay.Compact(@"D:\工作\仓库\项目代码", 13, Home));
        Assert.Equal(13, PathDisplay.Width(@"D:\…\项目代码"));
    }
}
