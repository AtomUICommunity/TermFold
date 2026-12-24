using Iciclecreek.Terminal;

namespace TermFold.Desktop;

/// <summary>Which input of the focused terminal its broadcast siblings receive.</summary>
internal static class TerminalBroadcastPolicy
{
    /// <summary>
    /// What the user meant for every pane. Mouse and focus reports, the emulator's answers and the edits of the
    /// source's own line describe that one terminal, and another program would read them as typing.
    /// Paste is coordinated separately, before each terminal applies its own framing.
    /// </summary>
    public static bool IsBroadcast(TerminalInputKind kind) =>
        kind is TerminalInputKind.Key or TerminalInputKind.Host;
}
