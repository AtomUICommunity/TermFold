using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class LinkSafetyTests
{
    [Fact]
    public void ExistingLocalDirectoryUri_ResolvesSafely()
    {
        var dir = Path.Combine(Path.GetTempPath(), "termfold-link-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var uri = new Uri(dir).AbsoluteUri;
            Assert.True(MainWindow.TryResolveSafeLocalDirectory(uri, out var resolved));
            Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(resolved!));
            Assert.False(MainWindow.IsSafeExternalUrl(uri, out _));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FileUriAndNonExistentPaths_AreRejected()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var fileUri = new Uri(tempFile).AbsoluteUri;
            Assert.False(MainWindow.TryResolveSafeLocalDirectory(fileUri, out _));
            Assert.False(MainWindow.TryResolveSafeLocalDirectory("file:///C:/definitely-missing-termfold-dir-12345", out _));
            Assert.False(MainWindow.TryResolveSafeLocalDirectory("file://server/share/folder", out _));
            Assert.False(MainWindow.TryResolveSafeLocalDirectory("https://github.com/AtomUICommunity/TermFold", out _));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
