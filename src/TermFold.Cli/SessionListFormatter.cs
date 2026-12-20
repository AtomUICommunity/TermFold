using TermFold.Protocol;

namespace TermFold.Cli;

internal static class SessionListFormatter
{
    public static IEnumerable<string> Lines(IReadOnlyList<SessionInfo> sessions, bool compact)
    {
        var prefixLength = 8;
        while (compact && sessions.Select(s => s.Id[..Math.Min(prefixLength, s.Id.Length)])
            .Distinct(StringComparer.Ordinal).Count() < sessions.Count && prefixLength < sessions.Max(s => s.Id.Length))
            prefixLength++;
        foreach (var s in sessions)
        {
            var title = s.TitleSource == "manual" || string.IsNullOrWhiteSpace(s.OscTitle) ? s.Name : s.OscTitle;
            if (compact)
            {
                var shortId = s.Id[..Math.Min(prefixLength, s.Id.Length)];
                var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(s.WorkingDirectory));
                yield return ($"{shortId}  {s.State}  {s.AgentState}  {title}  {(string.IsNullOrEmpty(leaf) ? s.WorkingDirectory : leaf)}");
                continue;
            }
            yield return ($"{s.Id}\t{s.State}\t{s.AgentState}\t{title}\t{s.WorkingDirectory}");
        }
    }
}
