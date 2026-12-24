using Avalonia.Input;
using TermFold.Desktop;

namespace TermFold.Tests;

/// <summary>Every key is rebindable: several keys per command, none at all, and the terminal's own keys.</summary>
public sealed class ShortcutMapTests
{
    private const KeyModifiers Ctrl = KeyModifiers.Control, Shift = KeyModifiers.Shift, Alt = KeyModifiers.Alt;

    [StandardKeysFact]
    public void ParsesSeveralKeysAndRoundTrips()
    {
        Assert.True(ShortcutMap.TryParseChords("ctrl+shift+v / shift+insert", out var chords));
        Assert.Equal([new KeyChord(Key.V, Ctrl | Shift), new KeyChord(Key.Insert, Shift)], chords);
        Assert.Equal("Ctrl+Shift+V / Shift+Insert", ShortcutMap.FormatChords(chords));
    }

    [Theory]
    [InlineData("none")]
    [InlineData(" None ")]
    public void NoneUnbindsACommand(string text)
    {
        Assert.True(ShortcutMap.TryParseChords(text, out var chords));
        Assert.Empty(chords);
        var map = ShortcutMap.Resolve(new Dictionary<string, string> { ["terminal.new"] = text });
        Assert.Empty(map["terminal.new"]);
        Assert.Null(ShortcutMap.ActionFor(map, Key.T, Ctrl | Shift));
        Assert.Equal("", ShortcutMap.Hint(map, "terminal.new"));
        Assert.Equal("none", ShortcutMap.Compact(new Dictionary<string, string> { ["terminal.new"] = text })["terminal.new"]);
    }

    [StandardKeysTheory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+T / Bogus+K")]
    [InlineData("Ctrl+T / ")]
    public void AnUnusableOverrideKeepsTheDefaults(string text)
    {
        Assert.False(ShortcutMap.TryParseChords(text, out _));
        var map = ShortcutMap.Resolve(new Dictionary<string, string> { ["terminal.new"] = text });
        Assert.Equal("terminal.new", ShortcutMap.ActionFor(map, Key.T, Ctrl | Shift));
        Assert.Empty(ShortcutMap.Compact(new Dictionary<string, string> { ["terminal.new"] = text }));
    }

    [Fact]
    public void OldSingleKeyOverridesStillWork()
    {
        var map = ShortcutMap.Resolve(new Dictionary<string, string> { ["terminal.new"] = "Ctrl+Alt+T" });
        Assert.Equal([new KeyChord(Key.T, Ctrl | Alt)], map["terminal.new"]);
        Assert.Null(ShortcutMap.ActionFor(map, Key.T, Ctrl | Shift));
    }

    [StandardKeysFact]
    public void CompactDropsOverridesEqualToTheDefaults()
    {
        var fullscreen = ShortcutMap.Commands.First(c => c.Id == "window.fullscreen");
        var compact = ShortcutMap.Compact(new Dictionary<string, string>
        {
            ["window.fullscreen"] = fullscreen.DefaultGesture,
            ["terminal.new"] = "Ctrl+Alt+T / F9"
        });
        Assert.Equal(["terminal.new"], compact.Keys);
        Assert.Equal("Ctrl+Alt+T / F9", compact["terminal.new"]);
    }

    [StandardKeysFact]
    public void TheFormerAliasesAreDefaultKeysAndCanBeRemoved()
    {
        var defaults = ShortcutMap.Resolve(null);
        Assert.Equal("window.fullscreen", ShortcutMap.ActionFor(defaults, Key.Enter, Alt));
        Assert.Equal("terminal.zoom-in", ShortcutMap.ActionFor(defaults, Key.Add, Ctrl));
        Assert.Equal("workspace.last", ShortcutMap.ActionFor(defaults, Key.NumPad9, Ctrl | Alt));
        Assert.Equal("workspace.go-1", ShortcutMap.ActionFor(defaults, Key.D1, Ctrl | Alt));
        Assert.Equal("workspace.go-8", ShortcutMap.ActionFor(defaults, Key.NumPad8, Ctrl | Alt));

        var trimmed = ShortcutMap.Resolve(new Dictionary<string, string> { ["window.fullscreen"] = "F11", ["workspace.go-1"] = "none" });
        Assert.Null(ShortcutMap.ActionFor(trimmed, Key.Enter, Alt));
        Assert.Equal("window.fullscreen", ShortcutMap.ActionFor(trimmed, Key.F11, KeyModifiers.None));
        Assert.Null(ShortcutMap.ActionFor(trimmed, Key.D1, Ctrl | Alt));
    }

    [Fact]
    public void AKeyTheUserAssignedWinsOverANewerDefault()
    {
        // Ctrl+Shift+J became "next waiting terminal"; someone who had given it to the palette keeps that.
        var map = ShortcutMap.Resolve(new Dictionary<string, string> { ["palette.open"] = "Ctrl+Shift+J" });
        Assert.Equal("palette.open", ShortcutMap.ActionFor(map, Key.J, Ctrl | Shift));
    }

    [Fact]
    public void ExitedPaneKeysAreTheirOwnScope()
    {
        var defaults = ShortcutMap.Resolve(null);
        Assert.Null(ShortcutMap.ActionFor(defaults, Key.Escape, KeyModifiers.None));
        Assert.Equal("pane.exited-close", ShortcutMap.ActionFor(defaults, Key.Escape, KeyModifiers.None, ShortcutScope.ExitedPane));
        Assert.Null(ShortcutMap.ActionFor(defaults, Key.T, Ctrl | Shift, ShortcutScope.ExitedPane));
        Assert.DoesNotContain(ShortcutMap.ExtraPaletteCommands, c => c.Scope == ShortcutScope.ExitedPane);

        var rebound = ShortcutMap.Resolve(new Dictionary<string, string> { ["pane.exited-restart"] = "R / Enter" });
        Assert.Equal("pane.exited-restart", ShortcutMap.ActionFor(rebound, Key.R, KeyModifiers.None, ShortcutScope.ExitedPane));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void NoTwoDefaultCommandsShareAKey(bool mac, bool windows)
    {
        var seen = new Dictionary<KeyChord, string>();
        foreach (var command in ShortcutMap.Defaults(mac, windows))
            foreach (var chord in command.DefaultChords)
                Assert.True(seen.TryAdd(chord, command.Id), $"{chord} is bound to {seen.GetValueOrDefault(chord)} and {command.Id}");
    }

    [Fact]
    public void PlatformDefaults()
    {
        KeyChord[] Of(bool mac, bool windows, string id) => [.. ShortcutMap.Defaults(mac, windows).First(c => c.Id == id).DefaultChords];

        // Windows has the desktop clipboard chords; Linux leaves plain Ctrl+V/X/A to readline.
        Assert.Contains(new KeyChord(Key.V, Ctrl), Of(false, true, "terminal.paste"));
        Assert.DoesNotContain(new KeyChord(Key.V, Ctrl), Of(false, false, "terminal.paste"));
        Assert.Empty(Of(false, false, "terminal.cut"));
        Assert.Equal([new KeyChord(Key.X, Ctrl)], Of(false, true, "terminal.cut"));
        Assert.Empty(Of(false, true, "window.quit"));

        var cmd = KeyModifiers.Meta;
        Assert.Equal(new KeyChord(Key.C, cmd), Of(true, false, "terminal.copy")[0]);
        Assert.Equal([new KeyChord(Key.Q, cmd)], Of(true, false, "window.quit"));
        Assert.Equal([new KeyChord(Key.D4, cmd), new KeyChord(Key.NumPad4, cmd)], Of(true, false, "workspace.go-4"));
        Assert.Equal([new KeyChord(Key.F, cmd | Ctrl)], Of(true, false, "window.fullscreen"));
        Assert.Empty(Of(true, false, "terminal.copy-or-interrupt"));
        Assert.Equal([new KeyChord(Key.C, Ctrl)], Of(false, true, "terminal.copy-or-interrupt"));
        Assert.Equal([new KeyChord(Key.C, Ctrl)], Of(false, false, "terminal.copy-or-interrupt"));
    }

    [StandardKeysTheory]
    [InlineData("Toggle · {key:sidebar.toggle}", "Toggle · Ctrl+B")]
    [InlineData("Toggle · {key:no.such}", "Toggle")]
    [InlineData("Zoom Pane ({key:no.such})", "Zoom Pane")]
    [InlineData("点击重命名（{key:no.such}）；Enter 保存", "点击重命名；Enter 保存")]
    [InlineData("点击重命名（{key:session.rename}）", "点击重命名（F2）")]
    [InlineData("{key:no.such} switches", "— switches")]
    [InlineData("no tokens", "no tokens")]
    public void KeyTokensShowTheBoundKey(string text, string expected) =>
        Assert.Equal(expected, TermFold.Desktop.Localization.Strings.ExpandKeys(text));

    [Fact]
    public void EveryKeyTokenNamesACommand()
    {
        var ids = ShortcutMap.Commands.Select(c => c.Id).ToHashSet();
        var tables = typeof(TermFold.Desktop.Localization.Strings)
            .GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Dictionary<string, string>))
            .Select(f => (Dictionary<string, string>)f.GetValue(null)!)
            .ToList();
        Assert.True(tables.Count >= 3);
        foreach (var table in tables)
            foreach (var (key, value) in table)
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(value, @"\{key:([\w.-]+)\}"))
                    Assert.True(ids.Contains(m.Groups[1].Value), $"{key} names unknown command {m.Groups[1].Value}");
        // Every command has a label in every language.
        foreach (var table in tables)
            foreach (var id in ids)
                Assert.True(table.ContainsKey("Shortcut." + id), $"Shortcut.{id} missing");
    }

    [Fact]
    public void TheTerminalGetsTheUsersKeys()
    {
        var map = ShortcutMap.Resolve(new Dictionary<string, string>
        {
            ["terminal.copy"] = "Ctrl+Shift+C",
            ["terminal.select-input"] = "none",
            ["terminal.scroll-page-up"] = "Alt+PageUp"
        });
        var table = TerminalGestures.From(map);
        Assert.Single(table.Copy);
        Assert.Equal(Key.C, table.Copy[0].Key);
        Assert.Empty(table.SelectAll);
        Assert.Equal(KeyModifiers.Alt, table.ScrollPageUp[0].KeyModifiers);
        Assert.True(table.Binds(Key.PageUp, KeyModifiers.Alt));
        Assert.False(table.Binds(Key.PageUp, KeyModifiers.Shift));
        Assert.True(ShortcutMap.IsTerminalOwned("terminal.copy-or-interrupt"));
        Assert.False(ShortcutMap.IsTerminalOwned("terminal.paste"));
    }
}

/// <summary>
/// The Windows and Linux key map and its "Ctrl+B" spelling. macOS has its own defaults and ⌘ symbols, checked by
/// PlatformDefaults here and by tests/MacShortcutChecks on a Mac.
/// </summary>
public sealed class StandardKeysFactAttribute : FactAttribute
{
    public StandardKeysFactAttribute() { if (OperatingSystem.IsMacOS()) Skip = "Windows and Linux key map"; }
}

/// <inheritdoc cref="StandardKeysFactAttribute"/>
public sealed class StandardKeysTheoryAttribute : TheoryAttribute
{
    public StandardKeysTheoryAttribute() { if (OperatingSystem.IsMacOS()) Skip = "Windows and Linux key map"; }
}
