using System.Text;
using System.Text.RegularExpressions;
using TermFold.Protocol;

namespace TermFold.SessionHost;

public sealed record TriggerEvent(string RuleId, string Name, bool Attention, string? Url, string Line);

/// <summary>Line-oriented, bounded and rate-limited regex matcher for project output triggers.</summary>
public sealed class TriggerMatcher
{
    public const int MaxLineLength = 8192;
    public const int MaxRules = 64;
    private static readonly Regex UrlRegex = new(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private sealed record Rule(TriggerDefinition Definition, Regex? Expression);

    private readonly List<Rule> _rules = [];
    private readonly Dictionary<string, DateTimeOffset> _lastFired = new(StringComparer.Ordinal);
    private readonly TimeSpan _minInterval;
    private readonly List<byte> _line = [];
    private bool _discardingLine;

    public TriggerMatcher(IEnumerable<TriggerDefinition>? rules, TimeSpan? minInterval = null)
    {
        _minInterval = minInterval ?? TimeSpan.FromMilliseconds(500);
        if (rules is null) return;
        foreach (var rule in rules.Take(MaxRules))
        {
            if (string.IsNullOrWhiteSpace(rule.Pattern) || rule.Pattern.Length > 512) { _rules.Add(new Rule(rule, null)); continue; }
            try
            {
                var regex = new Regex(rule.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                _rules.Add(new Rule(rule, regex));
            }
            catch (ArgumentException) { _rules.Add(new Rule(rule, null)); }
        }
    }

    public int RuleCount => _rules.Count;

    public IReadOnlyList<TriggerEvent> Observe(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        var events = new List<TriggerEvent>();
        foreach (var b in data)
        {
            if (b == (byte)'\n')
            {
                CompleteLine(now, events);
                continue;
            }
            if (_discardingLine) continue;
            if (b == (byte)'\r') continue;
            if (_line.Count >= MaxLineLength) { _line.Clear(); _discardingLine = true; continue; }
            _line.Add(b);
        }
        return events;
    }

    public IReadOnlyList<TriggerEvent> Flush(DateTimeOffset now)
    {
        var events = new List<TriggerEvent>();
        CompleteLine(now, events);
        return events;
    }

    private void CompleteLine(DateTimeOffset now, List<TriggerEvent> events)
    {
        if (_discardingLine) { _discardingLine = false; _line.Clear(); return; }
        if (_line.Count > 0)
        {
            var line = Encoding.UTF8.GetString(_line.ToArray()).TrimEnd();
            _line.Clear();
            if (line.Length > 0) MatchLine(line, now, events);
        }
    }

    private void MatchLine(string line, DateTimeOffset now, List<TriggerEvent> events)
    {
        foreach (var rule in _rules)
        {
            if (rule.Expression is null || events.Count >= 8) continue;
            if (_lastFired.TryGetValue(rule.Definition.Id, out var last) && now - last < _minInterval) continue;
            bool matched;
            try { matched = rule.Expression.IsMatch(line); }
            catch (RegexMatchTimeoutException) { continue; }
            if (!matched) continue;
            var isUrl = string.Equals(rule.Definition.Action, "url", StringComparison.OrdinalIgnoreCase);
            string? url = null;
            if (isUrl)
            {
                string candidate = "";
                try
                {
                    var match = rule.Expression.Match(line);
                    if (match.Success)
                    {
                        var group = match.Groups["url"];
                        candidate = group.Success ? group.Value
                            : match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1].Value : "";
                    }
                }
                catch (RegexMatchTimeoutException) { }
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    var urlMatch = UrlRegex.Match(line);
                    if (urlMatch.Success) candidate = urlMatch.Value;
                }
                candidate = candidate.TrimEnd('.', ',', ')', ']', ';');
                if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")) continue;
                url = candidate;
            }
            _lastFired[rule.Definition.Id] = now;
            events.Add(new TriggerEvent(rule.Definition.Id, rule.Definition.Name, !isUrl || rule.Definition.Action == "attention", url, line));
            if (!isUrl) return;
        }
    }
}
