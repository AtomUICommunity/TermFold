using Avalonia.Input;
using Iciclecreek.Terminal;
using XT = XTerm;

namespace TermFold.Tests;

public class KittyWin32EnterTests
{
    [Theory]
    [InlineData(KeyModifiers.Control)]
    [InlineData(KeyModifiers.Shift)]
    [InlineData(KeyModifiers.Alt)]
    [InlineData(KeyModifiers.Meta)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift)]
    public void Modified_enter_prefers_kitty_over_win32_when_kitty_is_active(KeyModifiers modifiers)
    {
        Assert.True(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: true, Key.Enter, modifiers));
        Assert.True(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: true, Key.Return, modifiers));
    }

    [Fact]
    public void Plain_enter_and_non_enter_keys_stay_on_win32_path()
    {
        Assert.False(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: true, Key.Enter, KeyModifiers.None));
        Assert.False(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: true, Key.A, KeyModifiers.Control));
        Assert.False(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: true, Key.Escape, KeyModifiers.None));
    }

    [Fact]
    public void Modified_enter_stays_on_win32_when_kitty_is_not_active()
    {
        Assert.False(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: false, Key.Enter, KeyModifiers.Control));
        Assert.False(TerminalInputRouting.ShouldPreferKittyOverWin32(kittyKeyboardActive: false, Key.Enter, KeyModifiers.Shift));
    }

    [Theory]
    [InlineData(KeyModifiers.Control, "\u001b[13;5u")]
    [InlineData(KeyModifiers.Shift, "\u001b[13;2u")]
    [InlineData(KeyModifiers.Alt, "\u001b[13;3u")]
    [InlineData(KeyModifiers.Control | KeyModifiers.Shift, "\u001b[13;6u")]
    public void Kitty_disambiguate_mode_encodes_modified_enter_as_csi_u(KeyModifiers modifiers, string expected)
    {
        var terminal = new XT.Terminal();
        // Simulate ConPTY enabling win32-input-mode and an agent (Claude Code / Codex / Gemini CLI)
        // negotiating Kitty keyboard protocol flag 1 (disambiguate escape codes).
        terminal.Write("\u001b[?9001h\u001b[>1u");

        Assert.True(terminal.Win32InputMode);
        Assert.True(terminal.KittyKeyboardActive);

        var ev = new XT.Options.KeyEvent
        {
            Key = "Enter",
            Code = "Enter",
            CtrlKey = modifiers.HasFlag(KeyModifiers.Control),
            AltKey = modifiers.HasFlag(KeyModifiers.Alt),
            ShiftKey = modifiers.HasFlag(KeyModifiers.Shift),
            MetaKey = modifiers.HasFlag(KeyModifiers.Meta),
        };

        var sequence = terminal.GenerateKittyKeyInput(ev, XT.Input.KittyKeyboardEventType.Press);
        Assert.Equal(expected, sequence);
    }
}
