using Avalonia.Input;
using TermFold.Desktop;

namespace TermFold.Tests;

/// <summary>WP-18: Ctrl+F searches the terminal, Ctrl+Shift+F filters projects/sessions, and full-screen programs keep bare Ctrl chords.</summary>
public sealed class ShortcutSearchTests
{
    private const KeyModifiers Ctrl = KeyModifiers.Control, Shift = KeyModifiers.Shift, Alt = KeyModifiers.Alt, Cmd = KeyModifiers.Meta;

    [Fact]
    public void Windows_and_linux_defaults_bind_search_and_project_filter_and_do_not_conflict()
    {
        foreach (var windows in new[] { true, false })
        {
            var defaults = ShortcutMap.Defaults(mac: false, windows);
            Assert.Equal([new KeyChord(Key.F, Ctrl)], defaults.First(c => c.Id == "terminal.search").DefaultChords);
            Assert.Equal([new KeyChord(Key.F, Ctrl | Shift)], defaults.First(c => c.Id == "project.filter").DefaultChords);
            Assert.Equal([new KeyChord(Key.K, Ctrl)], defaults.First(c => c.Id == "terminal.ai-command").DefaultChords);

            var seen = new Dictionary<KeyChord, string>();
            foreach (var command in defaults)
                foreach (var chord in command.DefaultChords)
                    Assert.True(seen.TryAdd(chord, command.Id), $"{chord} is bound to {seen.GetValueOrDefault(chord)} and {command.Id}");

            var map = ShortcutMap.Resolve(null);
            if (!OperatingSystem.IsMacOS())
            {
                Assert.Equal("terminal.search", ShortcutMap.ActionFor(map, Key.F, Ctrl));
                Assert.Equal("project.filter", ShortcutMap.ActionFor(map, Key.F, Ctrl | Shift));
                Assert.Equal("terminal.ai-command", ShortcutMap.ActionFor(map, Key.K, Ctrl));
            }
        }
    }

    [Fact]
    public void Macos_defaults_keep_cmd_f_and_cmd_shift_f()
    {
        var defaults = ShortcutMap.Defaults(mac: true, windows: false);
        Assert.Equal([new KeyChord(Key.F, Cmd)], defaults.First(c => c.Id == "terminal.search").DefaultChords);
        Assert.Equal([new KeyChord(Key.F, Cmd | Shift)], defaults.First(c => c.Id == "project.filter").DefaultChords);
        Assert.Equal([new KeyChord(Key.K, Cmd)], defaults.First(c => c.Id == "terminal.ai-command").DefaultChords);

        var seen = new Dictionary<KeyChord, string>();
        foreach (var command in defaults)
            foreach (var chord in command.DefaultChords)
                Assert.True(seen.TryAdd(chord, command.Id), $"{chord} is bound to {seen.GetValueOrDefault(chord)} and {command.Id}");
    }

    [Fact]
    public void Bare_ctrl_f_passes_through_only_in_the_alternate_buffer_on_windows_and_linux()
    {
        Assert.True(ShortcutMap.PassesThroughAlternateBuffer("terminal.search", Ctrl, isMac: false, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.search", Ctrl, isMac: false, isAlternateBuffer: false));

        // Modified chords and macOS Command+F always keep the window command.
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.search", Ctrl | Shift, isMac: false, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.search", Ctrl | Alt, isMac: false, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.search", Cmd, isMac: true, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.search", Cmd | Shift, isMac: true, isAlternateBuffer: true));

        // Other commands are unaffected.
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("project.filter", Ctrl, isMac: false, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer(null, Ctrl, isMac: false, isAlternateBuffer: true));
    }

    [Fact]
    public void Bare_ctrl_k_passes_through_only_in_the_alternate_buffer_on_windows_and_linux()
    {
        Assert.True(ShortcutMap.PassesThroughAlternateBuffer("terminal.ai-command", Ctrl, isMac: false, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.ai-command", Ctrl, isMac: false, isAlternateBuffer: false));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.ai-command", Ctrl | Shift, isMac: false, isAlternateBuffer: true));
        Assert.False(ShortcutMap.PassesThroughAlternateBuffer("terminal.ai-command", Cmd, isMac: true, isAlternateBuffer: true));
    }
}
