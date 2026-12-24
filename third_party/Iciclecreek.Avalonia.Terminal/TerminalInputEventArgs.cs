using System;

namespace Iciclecreek.Terminal
{
    /// <summary>Where data sent to the program came from.</summary>
    public enum TerminalInputKind
    {
        /// <summary>A key or composed text.</summary>
        Key,
        /// <summary>Pasted text, framed for this terminal's modes.</summary>
        Paste,
        /// <summary>The host called <see cref="TerminalView.SendInputAsync"/>.</summary>
        Host,
        /// <summary>Keystrokes the view made up to edit this terminal's own line, such as deleting a selection.</summary>
        Edit,
        /// <summary>A mouse report, or the arrow keys a wheel turn stands for.</summary>
        Mouse,
        /// <summary>A focus report.</summary>
        Focus,
        /// <summary>The emulator's answer to the program, paste announcements included.</summary>
        Reply,
    }

    /// <summary>Data about to be sent to the program, with its origin.</summary>
    public sealed class TerminalInputEventArgs : EventArgs
    {
        public TerminalInputEventArgs(string data, TerminalInputKind kind)
        {
            Data = data;
            Kind = kind;
        }

        public string Data { get; }
        public TerminalInputKind Kind { get; }
    }
}
