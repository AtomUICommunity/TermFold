using TermFold.Protocol;

namespace TermFold.Desktop;

/// <summary>Values of <c>AppSettings.CloseOnExit</c>.</summary>
internal static class CloseOnExitModes
{
    /// <summary>Close after exit code 0, keep the pane (and its output) after a failure.</summary>
    public const string Graceful = "graceful";
    public const string Always = "always";
    public const string Never = "never";
}

/// <summary>Values of <c>AppSettings.RestoreOnHostRestart</c>.</summary>
internal static class RestoreModes
{
    public const string Ask = "ask";
    public const string Auto = "auto";
    public const string Never = "never";
}

/// <summary>Decisions about session lifecycle that depend only on state and settings, kept out of the window.</summary>
internal static class SessionPolicies
{
    public static bool CanBroadcast(string? sourceWorkspace, string? currentWorkspace,
        IReadOnlySet<string> participants, IReadOnlySet<string> running) =>
        sourceWorkspace is not null && sourceWorkspace == currentWorkspace && participants.IsSubsetOf(running);

    public static string? Notification(SessionInfo previous, SessionInfo current)
    {
        if (previous.State == SessionStates.Running && current.State == SessionStates.Exited)
            return current.ExitCode is not null and not 0 ? "failed" : "exited";
        var changed = previous.AgentState != current.AgentState;
        var message = HasNewMessage(previous, current);
        if ((changed || message) && current.AgentState is AgentStates.Blocked or "waiting") return AgentStates.Blocked;
        if (changed && (current.AgentState == AgentStates.Done ||
            (previous.AgentState == AgentStates.Working && current.AgentState == AgentStates.Idle)))
            return current.LastCommandExitCode is not null and not 0 ? "failed-command" : AgentStates.Done;
        return message ? "message" : null;
    }

    public static bool HasNewMessage(SessionInfo previous, SessionInfo current) =>
        current.NoticeAt is not null && current.NoticeAt != previous.NoticeAt && !string.IsNullOrWhiteSpace(current.Notice);

    public static List<SessionInfo> WindowSessions(IEnumerable<SessionInfo> sessions, object window) =>
        sessions.Where(s => !SessionWindowClaimTable.IsClaimedByOther(s.Id, window)).ToList();

    /// <summary>
    /// Whether an exited session's pane closes by itself. A session the host restored from its state file
    /// after a restart never does, whatever the restore setting: it did not exit, the host went away, and
    /// closing it took its workspace with it. "never" only means it is not started again by itself.
    /// </summary>
    public static bool ShouldCloseExited(SessionInfo session, string closeOnExit, string restoreOnHostRestart) =>
        session.State == SessionStates.Exited
        && !session.RestoredFromState
        && (closeOnExit == CloseOnExitModes.Always || (closeOnExit == CloseOnExitModes.Graceful && session.ExitCode == 0));
}

/// <summary>
/// Which sessions the sidebar lists as needing attention. A blocked agent always does: it waits for the
/// user. A failed command is news only until it has been seen -- on screen in the current workspace, or
/// jumped to from the list -- and stays quiet until its session runs a new command, which clears
/// <see cref="SessionInfo.LastCommandExitCode"/>.
/// </summary>
internal sealed class AttentionTracker
{
    private readonly HashSet<string> _acknowledged = new(StringComparer.Ordinal);

    public void Acknowledge(string sessionId) => _acknowledged.Add(sessionId);

    public List<SessionInfo> Select(IReadOnlyCollection<SessionInfo> sessions, IReadOnlySet<string> visibleSessionIds)
    {
        _acknowledged.RemoveWhere(id => !sessions.Any(s => s.Id == id && s.LastCommandExitCode is > 0));
        foreach (var s in sessions)
            if (s.LastCommandExitCode is > 0 && visibleSessionIds.Contains(s.Id)) _acknowledged.Add(s.Id);
        return sessions.Where(s => s.AgentState == AgentStates.Blocked
            || (s.State == SessionStates.Running && s.LastCommandExitCode is > 0 && !_acknowledged.Contains(s.Id))).ToList();
    }
}
