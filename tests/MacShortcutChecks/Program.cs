using Avalonia.Input;
using TermFold.Desktop;

foreach (var mac in new[] { false, true })
{
    var catalog = ShortcutMap.Defaults(mac);
    var gestures = new Dictionary<(Key, KeyModifiers), string>();
    foreach (var c in catalog)
    {
        var display = ShortcutMap.Format(c.Key, c.Modifiers, mac);
        if (!ShortcutMap.TryParse(display, out var key, out var mods) || (key, mods) != (c.Key, c.Modifiers))
            throw new Exception($"Invalid round trip for {display} ({c.Id})");
        gestures.Add((key, mods), c.Id);
    }
    if (gestures.ContainsKey((Key.C, KeyModifiers.Control)) || gestures.ContainsKey((Key.D, KeyModifiers.Control))
        || gestures.ContainsKey((Key.Z, KeyModifiers.Control)) || gestures.ContainsKey((Key.L, KeyModifiers.Control)))
        throw new Exception("Shell control sequence intercepted");
    foreach (var (text, id) in mac ? new Dictionary<string, string>
    {
        ["Cmd+T"]="terminal.new", ["⌘W"]="session.close", ["⌘,"]="window.settings", ["⌘9"]="workspace.last",
        ["⌘C"]="terminal.copy", ["⌘V"]="terminal.paste", ["⌘F"]="terminal.search", ["⇧⌘P"]="palette.open",
        ["⌘D"]="pane.split-vertical", ["⇧⌘D"]="pane.split-horizontal", ["⌃⌘F"]="window.fullscreen",
        ["⌘+"]="terminal.zoom-in", ["⌘-"]="terminal.zoom-out", ["⌘0"]="terminal.zoom-reset", ["Command+Q"]="window.quit"
    } : new Dictionary<string, string> { ["Ctrl+Shift+T"]="terminal.new", ["Ctrl+Alt+9"]="workspace.last", ["F11"]="window.fullscreen" })
    {
        if (!ShortcutMap.TryParse(text, out var key, out var mods) || gestures.GetValueOrDefault((key, mods)) != id)
            throw new Exception($"Unexpected binding: {text} -> {id}");
    }
    Console.WriteLine($"PASS mac={mac}: {gestures.Count} unique gestures");
}

namespace TermFold.Desktop.Localization
{
    internal static class Strings { public static string T(string key) => key; }
}
