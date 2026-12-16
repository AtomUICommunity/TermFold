using TermFold.Protocol;
namespace TermFold.Desktop;

internal sealed record PaletteDestination(string Id, string Project, string? Workspace, string Title,
    string State, string? Agent, int? ExitCode, DateTimeOffset? AttentionAt)
{
    public string Label { get; } = string.IsNullOrWhiteSpace(Workspace)
        ? $"{Project} / {Title}" : $"{Project} / {Workspace} / {Title}";

    public static bool NeedsAttention(string state, string? agent, int? exitCode) =>
        state == SessionStates.Running && (agent == AgentStates.Blocked || exitCode > 0);

    public static IEnumerable<PaletteDestination> Pending(IEnumerable<PaletteDestination> sessions, string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return sessions.Where(s => NeedsAttention(s.State, s.Agent, s.ExitCode)
                && terms.All(term => s.Label.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.Agent == AgentStates.Blocked).ThenByDescending(s => s.AttentionAt)
            .ThenBy(s => s.Label, StringComparer.OrdinalIgnoreCase);
    }
}
