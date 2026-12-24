using TermFold.Protocol;

namespace TermFold.Desktop;

/// <summary>
/// The terminals whose paste confirmation the user turned off. Keyed by process, not by connection: leaving a
/// workspace can drop the connection of a program that goes on running, while a restart is a new program.
/// </summary>
internal sealed class PasteConfirmationMutes
{
    private readonly Dictionary<string, RunningProcess> _muted = new(StringComparer.Ordinal);

    public static RunningProcess? ProcessOf(SessionInfo? session) =>
        session is { State: SessionStates.Running } ? new RunningProcess(session.Id, session.Pid, session.CreatedAt) : null;

    public void Mute(RunningProcess? process)
    {
        if (process is not null) _muted[process.Id] = process;
    }

    public bool IsMuted(RunningProcess? process) =>
        process is not null && _muted.TryGetValue(process.Id, out var muted) && muted == process;
}
