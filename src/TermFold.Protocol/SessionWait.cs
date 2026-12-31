namespace TermFold.Protocol;

public enum WaitOutcome { Reached, Exited, Removed, TimedOut, Disconnected }

public sealed record WaitResult(WaitOutcome Outcome, SessionInfo? Session = null);

/// <summary>Decides from the host's events how a wait for a state ends; the CLI and the MCP server share it.</summary>
public static class SessionWait
{
    public static readonly string[] States =
        [AgentStates.Idle, AgentStates.Working, AgentStates.Blocked, AgentStates.Done, SessionStates.Exited];

    /// <summary>Null while there is nothing to report yet.</summary>
    public static WaitResult? Evaluate(SessionEvent ev, string sessionId, string target)
    {
        if (ev.Kind == "removed" && ev.SessionId == sessionId)
        {
            return new(WaitOutcome.Removed);
        }
        var session = ev.Kind == "snapshot" ? ev.Sessions?.FirstOrDefault(s => s.Id == sessionId)
            : ev.Session?.Id == sessionId ? ev.Session : null;
        if (session is null)
        {
            return ev is { Kind: "snapshot", Sessions: not null } ? new(WaitOutcome.Removed) : null;
        }
        if (session.State == SessionStates.Exited)
        {
            return new(target == SessionStates.Exited ? WaitOutcome.Reached : WaitOutcome.Exited, session);
        }
        return session.AgentState == target ? new(WaitOutcome.Reached, session) : null;
    }
}
