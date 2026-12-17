using Avalonia.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Iciclecreek.Terminal
{
    /// <summary>
    /// The keys a <see cref="TerminalView"/> answers to for its own operations, as one replaceable table, so a
    /// host can let its users rebind them. Without one the view uses <see cref="ForMode"/> of its
    /// <see cref="ShortcutMode"/>, which is exactly the fixed behaviour of <see cref="TerminalKeyGestures"/>.
    /// </summary>
    /// <remarks>
    /// The rules that make a terminal's keys safe stay with the view whatever the table says: a copy key without
    /// a selection reaches the program, a cut needs something it can remove, and a plain Ctrl+letter paste,
    /// cut or select-input stands aside for a full-screen program (vim's Ctrl+V is blockwise visual). An empty
    /// list switches the operation off.
    /// </remarks>
    public sealed class TerminalGestureTable
    {
        private static readonly bool IsMacOS = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        private static readonly KeyGesture[] None = Array.Empty<KeyGesture>();

        /// <summary>Copy the selection; without one the key goes on to the program.</summary>
        public IReadOnlyList<KeyGesture> Copy { get; init; } = None;
        /// <summary>Same as <see cref="Copy"/>; listed apart because without a selection it is the program's SIGINT.</summary>
        public IReadOnlyList<KeyGesture> CopyOrInterrupt { get; init; } = None;
        public IReadOnlyList<KeyGesture> Paste { get; init; } = None;
        /// <summary>Cut the selection out of the shell's input, when the selection is in it.</summary>
        public IReadOnlyList<KeyGesture> Cut { get; init; } = None;
        /// <summary>Select the shell's editable input (<see cref="TerminalView.SelectInputAsync"/>).</summary>
        public IReadOnlyList<KeyGesture> SelectAll { get; init; } = None;
        public IReadOnlyList<KeyGesture> ZoomIn { get; init; } = None;
        public IReadOnlyList<KeyGesture> ZoomOut { get; init; } = None;
        public IReadOnlyList<KeyGesture> ResetZoom { get; init; } = None;
        /// <summary>Scrollback keys; a full-screen program has no scrollback and keeps them.</summary>
        public IReadOnlyList<KeyGesture> ScrollPageUp { get; init; } = None;
        public IReadOnlyList<KeyGesture> ScrollPageDown { get; init; } = None;
        public IReadOnlyList<KeyGesture> ScrollToTop { get; init; } = None;
        public IReadOnlyList<KeyGesture> ScrollToBottom { get; init; } = None;

        /// <summary>The keys of <see cref="ShortcutMode.Terminal"/>: <see cref="TerminalKeyGestures"/>, plain Ctrl+C copying a selection, and the macOS Cmd chords.</summary>
        public static TerminalGestureTable Terminal { get; } = new()
        {
            Copy = TerminalKeyGestures.Copy,
            CopyOrInterrupt = new[] { new KeyGesture(Key.C, KeyModifiers.Control) },
            Paste = TerminalKeyGestures.Paste,
            Cut = IsMacOS ? new[] { new KeyGesture(Key.X, KeyModifiers.Meta) } : None,
            SelectAll = TerminalKeyGestures.SelectAll,
            ZoomIn = TerminalKeyGestures.ZoomIn,
            ZoomOut = TerminalKeyGestures.ZoomOut,
            ResetZoom = TerminalKeyGestures.ResetZoom,
            ScrollPageUp = TerminalKeyGestures.ScrollPageUp,
            ScrollPageDown = TerminalKeyGestures.ScrollPageDown,
            ScrollToTop = TerminalKeyGestures.ScrollToTop,
            ScrollToBottom = TerminalKeyGestures.ScrollToBottom,
        };

        /// <summary>The keys of <see cref="ShortcutMode.Desktop"/>: Terminal's, with plain Ctrl+A, Ctrl+V and Ctrl+X on Windows and Linux.</summary>
        public static TerminalGestureTable Desktop { get; } = IsMacOS ? Terminal : new()
        {
            Copy = Terminal.Copy,
            CopyOrInterrupt = Terminal.CopyOrInterrupt,
            Paste = Terminal.Paste.Append(new KeyGesture(Key.V, KeyModifiers.Control)).ToArray(),
            Cut = new[] { new KeyGesture(Key.X, KeyModifiers.Control) },
            SelectAll = Terminal.SelectAll.Append(new KeyGesture(Key.A, KeyModifiers.Control)).ToArray(),
            ZoomIn = Terminal.ZoomIn,
            ZoomOut = Terminal.ZoomOut,
            ResetZoom = Terminal.ResetZoom,
            ScrollPageUp = Terminal.ScrollPageUp,
            ScrollPageDown = Terminal.ScrollPageDown,
            ScrollToTop = Terminal.ScrollToTop,
            ScrollToBottom = Terminal.ScrollToBottom,
        };

        /// <summary>The table a view uses when the host gave it none.</summary>
        public static TerminalGestureTable ForMode(ShortcutMode mode) => mode == ShortcutMode.Desktop ? Desktop : Terminal;

        /// <summary>True when any operation in the table answers to <paramref name="e"/>.</summary>
        public bool Binds(Key key, KeyModifiers modifiers)
        {
            foreach (var list in new[] { Copy, CopyOrInterrupt, Paste, Cut, SelectAll, ZoomIn, ZoomOut, ResetZoom, ScrollPageUp, ScrollPageDown, ScrollToTop, ScrollToBottom })
                foreach (var gesture in list)
                    if (gesture.Key == key && gesture.KeyModifiers == modifiers)
                        return true;
            return false;
        }
    }
}
