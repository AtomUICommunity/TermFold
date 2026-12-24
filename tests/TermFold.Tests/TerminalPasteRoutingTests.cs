using Avalonia.Input;
using TermFold.Desktop;

namespace TermFold.Tests;

public class TerminalPasteRoutingTests
{
    [Theory]
    [InlineData("pwsh.exe", @"C:\中文\O'Brien $test", @"'C:\中文\O''Brien $test'")]
    [InlineData("bash", "/tmp/O'Brien", "'/tmp/O'\\''Brien'")]
    [InlineData("bash", "/tmp/a\"b", "'/tmp/a\"b'")]
    [InlineData("cmd.exe", @"C:\a&b", "\"C:\\a&b\"")]
    [InlineData("cmd.exe", @"C:\%PATH%", "")]
    [InlineData("pwsh", "unsafe\r\nname", "")]
    public void Paths_are_quoted_or_declined_as_a_unit(string shell, string path, string expected) =>
        Assert.Equal(expected, MainWindow.FormatDroppedPaths([path], shell));

    [Theory]
    [InlineData("wsl.exe", false, true)]
    [InlineData("ssh", false, true)]
    [InlineData("podman", false, true)]
    [InlineData("bash", true, true)]
    [InlineData("pwsh", false, false)]
    public void Remote_paths_require_explicit_consent(string shell, bool child, bool expected) =>
        Assert.Equal(expected, MainWindow.NeedsPathWarning(shell, child));

    [Fact]
    public async Task Plain_path_text_remains_broadcastable()
    {
        using var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("/tmp/a b"));
        var content = await MainWindow.ReadPasteContentAsync(data, false);
        Assert.True(content.Broadcast);
        Assert.Equal("/tmp/a b", content.Text);
        Assert.Null(content.Paths);
    }

    [Fact]
    public async Task Broken_image_without_an_alternative_fails_but_text_is_still_usable()
    {
        using var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DataFormat.CreateBytesPlatformFormat("PNG"), new byte[] { 1, 2 }));
        await Assert.ThrowsAsync<InvalidDataException>(() => MainWindow.ReadPasteContentAsync(data, true));
        data.Add(DataTransferItem.CreateText("caption"));
        var rich = await MainWindow.ReadPasteContentAsync(data, true);
        Assert.Equal("caption", rich.Formats?.Text);
        Assert.False(rich.Broadcast);
        Assert.Null(rich.Image);
    }
}
