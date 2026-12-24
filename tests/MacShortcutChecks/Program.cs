using Avalonia.Input;
using TermFold.Desktop;

foreach (var mac in new[] { false, true })
foreach (var windows in mac ? new[] { false } : new[] { false, true })
{
    var catalog = ShortcutMap.Defaults(mac, windows);
    var gestures = new Dictionary<(Key, KeyModifiers), string>();
    foreach (var c in catalog)
    {
        // The whole list round-trips through the settings format, and so does each key's display form.
        if (!ShortcutMap.TryParseChords(ShortcutMap.FormatChords(c.DefaultChords), out var parsed) || !parsed.SequenceEqual(c.DefaultChords))
            throw new Exception($"Invalid list round trip for {c.Id}");
        foreach (var chord in c.DefaultChords)
        {
            var display = ShortcutMap.Format(chord.Key, chord.Modifiers, mac);
            if (!ShortcutMap.TryParse(display, out var key, out var mods) || (key, mods) != (chord.Key, chord.Modifiers))
                throw new Exception($"Invalid round trip for {display} ({c.Id})");
            if (!gestures.TryAdd((key, mods), c.Id))
                throw new Exception($"{display} is bound to both {gestures[(key, mods)]} and {c.Id}");
        }
    }
    // Ctrl+C copies only with a selection on Windows/Linux (macOS keeps Ctrl+C exclusively for the shell).
    foreach (var shellKey in new[] { Key.C, Key.D, Key.Z, Key.L })
        if (gestures.TryGetValue((shellKey, KeyModifiers.Control), out var taker)
            && (mac || taker != "terminal.copy-or-interrupt"))
            throw new Exception($"Shell control sequence Ctrl+{shellKey} intercepted by {taker}");
    foreach (var (text, id) in mac ? new Dictionary<string, string>
    {
        ["Cmd+T"]="terminal.new", ["⌘W"]="session.close", ["⌘,"]="window.settings", ["⌘9"]="workspace.last",
        ["⌘C"]="terminal.copy", ["⌘V"]="terminal.paste", ["⌘F"]="terminal.search", ["⇧⌘P"]="palette.open",
        ["⌘D"]="pane.split-vertical", ["⇧⌘D"]="pane.split-horizontal", ["⌃⌘F"]="window.fullscreen",
        ["⌘+"]="terminal.zoom-in", ["⌘-"]="terminal.zoom-out", ["⌘0"]="terminal.zoom-reset", ["Command+Q"]="window.quit",
        ["⌘1"]="workspace.go-1", ["⌘X"]="terminal.cut", ["⌘A"]="terminal.select-input", ["⌘Enter"]="pane.exited-resume"
    } : new Dictionary<string, string>
    {
        ["Ctrl+Shift+T"]="terminal.new", ["Ctrl+Alt+9"]="workspace.last", ["F11"]="window.fullscreen", ["Alt+Enter"]="window.fullscreen",
        ["Ctrl+Alt+1"]="workspace.go-1", ["Ctrl+Alt+NumPad8"]="workspace.go-8", ["Shift+Insert"]="terminal.paste",
        ["Ctrl+Insert"]="terminal.copy", ["Ctrl+Enter"]="pane.exited-resume", ["Esc"]="pane.exited-close"
    })
    {
        if (!ShortcutMap.TryParse(text, out var key, out var mods) || gestures.GetValueOrDefault((key, mods)) != id)
            throw new Exception($"Unexpected binding: {text} -> {id}");
    }
    // Plain Ctrl+V, Ctrl+A and Ctrl+X are the desktop chords on Windows only; Linux keeps them for the shell.
    var desktopChords = gestures.ContainsKey((Key.V, KeyModifiers.Control));
    if (!mac && desktopChords != windows || gestures.ContainsKey((Key.X, KeyModifiers.Control)) != (!mac && windows))
        throw new Exception($"Desktop clipboard chords wrong for windows={windows}");
    if (!mac && gestures.ContainsKey((Key.Q, KeyModifiers.Control | KeyModifiers.Shift)))
        throw new Exception("Quit must be unbound by default outside macOS");
    Console.WriteLine($"PASS mac={mac} windows={windows}: {gestures.Count} unique gestures");
}

namespace TermFold.Desktop.Localization
{
    internal static class Strings { public static string T(string key) => key; }
}
