using System.Text.Json.Nodes;
using TermFold.Protocol;

namespace TermFold.Cli;

/// <summary>
/// The fields of a session that scripts and agents may see by default. Arguments and environment stay out: they can
/// hold tokens, and an agent that lists the terminals would carry them into its conversation.
/// </summary>
internal static class SessionSummary
{
    public static JsonObject Json(SessionInfo s) => new()
    {
        ["id"] = s.Id,
        ["name"] = s.Name,
        ["projectId"] = s.ProjectId,
        ["state"] = s.State,
        ["agentState"] = s.AgentState,
        ["stateSource"] = s.StateSource,
        ["agentKind"] = s.AgentKind,
        ["agentSessionId"] = s.AgentSessionId,
        ["oscTitle"] = s.OscTitle,
        ["cwd"] = s.WorkingDirectory,
        ["remoteDirectory"] = s.RemoteDirectory,
        ["notice"] = s.Notice,
        ["usageLimit"] = s.UsageLimit,
        ["lastCommandExitCode"] = s.LastCommandExitCode,
        ["exitCode"] = s.ExitCode,
        ["progressState"] = s.ProgressState,
        ["progressValue"] = s.ProgressValue
    };

    public static JsonArray Json(IEnumerable<SessionInfo> sessions) => new(sessions.Select(s => (JsonNode?)Json(s)).ToArray());

    public static JsonObject Json(SessionEvent ev)
    {
        var result = new JsonObject { ["kind"] = ev.Kind };
        if (ev.Sessions is not null)
        {
            result["sessions"] = Json(ev.Sessions);
        }
        if (ev.Session is not null)
        {
            result["session"] = Json(ev.Session);
        }
        if (ev.SessionId is not null)
        {
            result["sessionId"] = ev.SessionId;
        }
        return result;
    }

    /// <summary>Exit codes of <c>termfold wait</c>; 2 is left for wrong arguments.</summary>
    public static int ExitCode(WaitOutcome outcome) => outcome switch
    {
        WaitOutcome.Reached => 0,
        WaitOutcome.Exited => 3,
        WaitOutcome.Removed => 4,
        WaitOutcome.TimedOut => 124,
        _ => 1
    };

    public static string Describe(WaitResult result, string id, string state) => result.Outcome switch
    {
        WaitOutcome.Exited => $"Session '{id}' ended with exit code {result.Session?.ExitCode?.ToString() ?? "unknown"} before it reached '{state}'.",
        WaitOutcome.Removed => $"Session '{id}' does not exist or was removed.",
        WaitOutcome.TimedOut => $"Timed out waiting for session '{id}' to reach '{state}'.",
        WaitOutcome.Disconnected => "The session host closed the connection.",
        _ => $"Session '{id}' reached '{state}'."
    };
}
