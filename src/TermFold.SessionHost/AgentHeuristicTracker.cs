using System.Text;
using System.Text.RegularExpressions;
using TermFold.Protocol;

namespace TermFold.SessionHost;

/// <summary>
/// Fallback agent state heuristic for terminals without hooks or recent OSC 7501 reports:
/// output means working, a quiet stream ending in an approval question means blocked, and OSC 133;A means idle.
/// </summary>
public sealed class AgentHeuristicTracker
{
    private static readonly string[] DefaultApprovalPatterns =
    [
        @"\[y/N\]", @"\[Y/n\]", @"\(y/n\)", @"\bAllow\?", @"\bApprove\b", @"\bPress Enter\b",
        @"\bContinue\?", @"\b(?:grant|needs?|requires?|requests?|requesting|asks? for|your) (?:your )?permission\b", @"\bpermission to\b[^?]*\?",
        @"\bDo you want to\b"
    ];

    private readonly double _quietSeconds;
    private readonly Regex _approval;
    private readonly TimeSpan _explicitCooldown;
    private readonly Lock _sync = new();
    private readonly StringBuilder _tail = new();
    private DateTimeOffset? _lastOutputAt;
    private DateTimeOffset? _lastExplicitAt;
    private bool _hookActive;
    private string _state = AgentStates.Unknown;

    public AgentHeuristicTracker(double quietSeconds = 2.5, IEnumerable<string>? approvalPatterns = null, TimeSpan? explicitCooldown = null)
    {
        _quietSeconds = quietSeconds > 0 ? quietSeconds : 2.5;
        _explicitCooldown = explicitCooldown ?? TimeSpan.FromSeconds(30);
        var patterns = approvalPatterns?.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        if (patterns is not { Length: > 0 }) patterns = DefaultApprovalPatterns;
        _approval = new Regex(string.Join("|", patterns.Select(p => $"(?:{p})")),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    }

    /// <summary>
    /// Only an agent's output is read this way. In a plain terminal output says nothing about a task, and an error
    /// text such as "Permission denied" is not a question.
    /// </summary>
    public bool Enabled { get { lock (_sync) { return _enabled; } } set { lock (_sync) { _enabled = value; } } }
    private bool _enabled = true;

    public string CurrentState { get { lock (_sync) return _state; } }

    public void MarkHookState()
    {
        lock (_sync)
        {
            _hookActive = true;
            _state = AgentStates.Unknown;
        }
    }

    public void MarkOsc7501(DateTimeOffset now)
    {
        lock (_sync) _lastExplicitAt = now;
    }

    public void MarkExternalState(DateTimeOffset now)
    {
        lock (_sync) _lastExplicitAt = now;
    }

    public string? OnPrompt(DateTimeOffset now)
    {
        lock (_sync)
        {
            _lastOutputAt = null;
            _tail.Clear();
            if (_hookActive) return null;
            _state = AgentStates.Idle;
            return _state;
        }
    }

    public string? OnOutput(ReadOnlySpan<byte> data, DateTimeOffset now)
    {
        if (data.IsEmpty) return null;
        var text = Encoding.UTF8.GetString(data);
        lock (_sync)
        {
            AppendTail(text);
            _lastOutputAt = now;
            if (text.Contains("]7501;", StringComparison.Ordinal)) _lastExplicitAt = now;
            if (!_enabled || _hookActive || IsExplicitlyReported(now)) return null;
            if (text.Contains("]133;A", StringComparison.Ordinal) || text.Contains("]633;A", StringComparison.Ordinal))
            {
                _tail.Clear();
                _state = AgentStates.Idle;
                return _state;
            }
            _state = AgentStates.Working;
            return _state;
        }
    }

    public string? Evaluate(DateTimeOffset now)
    {
        string snapshot;
        lock (_sync)
        {
            if (!_enabled || _hookActive || IsExplicitlyReported(now)) return null;
            if (_lastOutputAt is not { } last) return null;
            if ((now - last).TotalSeconds < _quietSeconds) return null;
            if (_state == AgentStates.Blocked) return null;
            snapshot = _tail.ToString();
        }
        var lines = LastLines(snapshot, 3);
        if (lines.Any(line => SafeIsMatch(line)))
        {
            lock (_sync)
            {
                if (_hookActive || _state == AgentStates.Blocked) return null;
                _state = AgentStates.Blocked;
                return _state;
            }
        }
        return null;
    }

    public bool IsApprovalText(string? text) => !string.IsNullOrEmpty(text) && SafeIsMatch(text);

    private bool IsExplicitlyReported(DateTimeOffset now) =>
        _lastExplicitAt is { } explicitAt && now - explicitAt < _explicitCooldown;

    private bool SafeIsMatch(string line)
    {
        try { return _approval.IsMatch(line); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private void AppendTail(string text)
    {
        _tail.Append(text);
        if (_tail.Length > 8192) _tail.Remove(0, _tail.Length - 4096);
    }

    private static IReadOnlyList<string> LastLines(string text, int count)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.TakeLast(count).ToArray();
    }
}
