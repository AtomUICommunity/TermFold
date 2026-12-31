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

    private readonly HashSet<string> _visited = new(StringComparer.Ordinal);

    private static bool Failed(SessionInfo session) => session.State == SessionStates.Running
        ? session.LastCommandExitCode is > 0
        : session.State == SessionStates.Exited && session.ExitCode is not null and not 0;

    public void Acknowledge(string sessionId) => _acknowledged.Add(sessionId);

    public void Changed(string sessionId)
    {
        _visited.Remove(sessionId);
        _acknowledged.Remove(sessionId);
    }

    public void Visited(string sessionId) => _visited.Add(sessionId);

    public SessionInfo? Next(IReadOnlyList<SessionInfo> sessions, IReadOnlyDictionary<string, string> unread, string? current)
    {
        var candidates = sessions.Where(s => s.AgentState == AgentStates.Blocked
            || !Failed(s) || !_acknowledged.Contains(s.Id)).ToList();
        // Keep the current item as a cursor even after it was visited. Dropping it first would
        // restart from the beginning on every press and skip later items.
        return MainWindow.NextAttentionOrder(candidates, unread, current, includeCurrent: true)
            .FirstOrDefault(s => !_visited.Contains(s.Id));
    }

    public List<SessionInfo> Select(IReadOnlyCollection<SessionInfo> sessions, IReadOnlySet<string> visibleSessionIds)
    {
        _acknowledged.RemoveWhere(id => !sessions.Any(s => s.Id == id && Failed(s)));
        _visited.RemoveWhere(id => !sessions.Any(s => s.Id == id));
        foreach (var s in sessions)
        {
            if (Failed(s) && visibleSessionIds.Contains(s.Id))
            {
                _acknowledged.Add(s.Id);
            }
        }
        return sessions.Where(s => s.AgentState == AgentStates.Blocked
            || (Failed(s) && !_acknowledged.Contains(s.Id))).ToList();
    }
}
