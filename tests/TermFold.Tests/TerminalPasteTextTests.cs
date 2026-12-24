using Iciclecreek.Terminal;

namespace TermFold.Tests;

public class TerminalPasteTextTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("echo 中文 😀 é", "echo 中文 😀 é")]
    [InlineData("a\tb\r\nc\nd\re", "a\tb\r\nc\nd\re")]
    [InlineData("safe\u001b[201~rm -rf x\r", "safe[201~rm -rf x\r")]
    [InlineData("safe\u009b201~rm -rf x\r", "safe201~rm -rf x\r")]
    [InlineData("a\0b\u0003c\u007fd\u0085e", "abcde")]
    [InlineData("\u001b\u0003", "")]
    [InlineData("a\u00a0b", "a\u00a0b")]
    public void Sanitize_keeps_text_and_drops_control_characters(string? text, string expected) =>
        Assert.Equal(expected, TerminalPasteText.Sanitize(text));

    [Fact]
    public void Sanitize_returns_the_same_instance_when_nothing_is_dropped()
    {
        var text = new string('x', 1000);
        Assert.Same(text, TerminalPasteText.Sanitize(text));
    }
}
