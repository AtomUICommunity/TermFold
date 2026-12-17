using Avalonia.Input;
using Iciclecreek.Terminal;

namespace TermFold.Desktop;

/// <summary>Turns the user's key map into the terminal control's own gesture table.</summary>
internal static class TerminalGestures
{
    public static TerminalGestureTable From(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> map)
    {
        IReadOnlyList<KeyGesture> Of(string id) => map.TryGetValue(id, out var chords)
            ? chords.Select(chord => new KeyGesture(chord.Key, chord.Modifiers)).ToArray()
            : [];
        return new TerminalGestureTable
        {
            Copy = Of("terminal.copy"),
            CopyOrInterrupt = Of("terminal.copy-or-interrupt"),
            Paste = Of("terminal.paste"),
            Cut = Of("terminal.cut"),
            SelectAll = Of("terminal.select-input"),
            ZoomIn = Of("terminal.zoom-in"),
            ZoomOut = Of("terminal.zoom-out"),
            ResetZoom = Of("terminal.zoom-reset"),
            ScrollPageUp = Of("terminal.scroll-page-up"),
            ScrollPageDown = Of("terminal.scroll-page-down"),
            ScrollToTop = Of("terminal.scroll-top"),
            ScrollToBottom = Of("terminal.scroll-bottom")
        };
    }
}
