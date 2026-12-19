using System.Text.Json;
using Avalonia.Media;
using TermFold.Data;
using TermFold.Desktop;
using XTerm.Common;

namespace TermFold.Tests;

public sealed class TerminalSettingsTests
{
    [Fact]
    public void New_terminal_settings_have_compatible_defaults()
    {
        var settings = new AppSettings();
        Assert.Equal(10000, settings.ScrollbackLines);
        Assert.False(settings.TerminalLigatures);
        Assert.Equal("bar", settings.CursorStyle);
        Assert.Equal("", settings.CursorColor);
        Assert.True(settings.ConfirmMultiLinePaste);
        Assert.True(settings.ShowPromptGutter);
    }

    [Fact]
    public void Old_settings_json_without_new_fields_loads_defaults()
    {
        var loaded = JsonSerializer.Deserialize("{\"language\":\"en-US\"}", DesktopJsonContext.Instance.AppSettings)!;
        Assert.Equal("en-US", loaded.Language);
        Assert.Equal(10000, loaded.ScrollbackLines);
        Assert.False(loaded.TerminalLigatures);
        Assert.Equal("bar", loaded.CursorStyle);
        Assert.Equal("", loaded.CursorColor);
        Assert.True(loaded.ConfirmMultiLinePaste);
        Assert.True(loaded.ShowPromptGutter);
    }

    [Theory]
    [InlineData(0, 1000)]
    [InlineData(999, 1000)]
    [InlineData(1000, 1000)]
    [InlineData(10000, 10000)]
    [InlineData(50000, 50000)]
    [InlineData(50001, 50000)]
    [InlineData(999999, 50000)]
    public void Scrollback_lines_are_clamped(int input, int expected)
        => Assert.Equal(expected, TerminalAppearanceSettings.ClampScrollbackLines(input));

    [Theory]
    [InlineData("bar", CursorStyle.Bar)]
    [InlineData("block", CursorStyle.Block)]
    [InlineData("underline", CursorStyle.Underline)]
    [InlineData("UNKNOWN", CursorStyle.Bar)]
    [InlineData(null, CursorStyle.Bar)]
    public void Cursor_style_parses_known_values_and_falls_back(string? input, CursorStyle expected)
        => Assert.Equal(expected, TerminalAppearanceSettings.ParseCursorStyle(input));

    [Fact]
    public void Cursor_color_follows_theme_when_empty_or_invalid()
    {
        Assert.Equal("", TerminalAppearanceSettings.NormalizeCursorColor(""));
        Assert.Equal("", TerminalAppearanceSettings.NormalizeCursorColor("red"));
        Assert.Equal("#A1B2C3", TerminalAppearanceSettings.NormalizeCursorColor(" #a1b2c3 "));
        Assert.Equal(Color.Parse("#112233"), TerminalAppearanceSettings.ResolveCursorColor("", "#112233"));
        Assert.Equal(Color.Parse("#A1B2C3"), TerminalAppearanceSettings.ResolveCursorColor("#a1b2c3", "#112233"));
    }

    [Theory]
    [InlineData("ls -la", false)]
    [InlineData("echo hello", false)]
    [InlineData("echo one\necho two", true)]
    [InlineData("echo one\recho two", true)]
    [InlineData("rm -rf /tmp/x", true)]
    [InlineData("sudo apt update", true)]
    [InlineData("git push origin main --force", true)]
    [InlineData("DROP TABLE users;", true)]
    public void Paste_guard_detects_multiline_and_dangerous_commands(string text, bool expected)
        => Assert.Equal(expected, TerminalPasteGuard.NeedsConfirmation(text));

    [Fact]
    public void Paste_preview_keeps_first_ten_lines_and_total_count()
    {
        var text = string.Join("\n", Enumerable.Range(1, 14).Select(i => $"line {i}"));
        Assert.Equal(14, TerminalPasteGuard.LineCount(text));
        var preview = TerminalPasteGuard.PreviewLines(text, 10);
        Assert.Equal(10, preview.Count);
        Assert.Equal("line 1", preview[0]);
        Assert.Equal("line 10", preview[^1]);
    }
}
