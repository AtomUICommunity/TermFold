using TermFold.Protocol;
namespace TermFold.SessionHost;

/// <summary>
/// Observes OSC 7 (working directory) and OSC 0/2 (window title) in the raw PTY byte stream
/// without altering output. Sequences may span reads, and an unterminated sequence is bounded so a
/// hostile program cannot grow host memory.
/// </summary>
internal readonly record struct OscObservation(
    string? Directory = null,
    string? Title = null,
    string? AgentState = null,
    int? CommandExitCode = null,
    bool Attention = false,
    string? Notice = null,
    string? AgentKind = null,
    string? RemoteDirectory = null,
    int? ProgressState = null,
    int? ProgressValue = null)
{
    public bool HasAny => Directory is not null || RemoteDirectory is not null || Title is not null || AgentState is not null || CommandExitCode.HasValue || Attention
        || Notice is not null || AgentKind is not null || ProgressState.HasValue;
}

internal sealed class OscDirectoryTracker
{
    private const int MaxPayload = 4096;
    private enum State { Normal, Escape, Osc, OscEscape, Discard, DiscardEscape }
    private readonly string? _wslDistro;
    private State _state;

    public OscDirectoryTracker(string? wslDistro = null) => _wslDistro = wslDistro;
    private readonly char[] _payload = new char[MaxPayload];
    private int _length;
    private readonly System.Text.Decoder _decoder = System.Text.Encoding.UTF8.GetDecoder();

    /// <summary>Feeds raw output and returns the last accepted directory/title update in this chunk.</summary>
    public (string? Directory, string? Title) Feed(ReadOnlySpan<byte> data)
    {
        var obs = FeedAll(data);
        return (obs.Directory, obs.Title);
    }

    /// <summary>Feeds raw output and merges directory, title, shell command boundaries (OSC 133/633) and attention cues.</summary>
    public OscObservation FeedAll(ReadOnlySpan<byte> data)
    {
        var accepted = new OscObservation();
        foreach (var b in data)
        {
            switch (_state)
            {
                case State.Normal:
                    if (b == 0x1B) _state = State.Escape;
                    break;
                case State.Escape:
                    _state = b switch { (byte)']' => BeginOsc(), 0x1B => State.Escape, _ => State.Normal };
                    break;
                case State.Osc:
                    if (b == 0x07) { accepted = Merge(accepted, Complete()); }
                    else if (b == 0x1B) _state = State.OscEscape;
                    else if (!Append(b)) _state = State.Discard;
                    break;
                case State.OscEscape:
                    if (b == (byte)'\\') { accepted = Merge(accepted, Complete()); }
                    else if (b == 0x1B) _state = State.OscEscape;
                    else { _state = State.Osc; if (!Append(b)) _state = State.Discard; }
                    break;
                case State.Discard:
                    if (b == 0x07) { _state = State.Normal; _length = 0; }
                    else if (b == 0x1B) _state = State.DiscardEscape;
                    break;
                case State.DiscardEscape:
                    if (b == (byte)'\\') { _state = State.Normal; _length = 0; }
                    else if (b != 0x1B) _state = State.Discard;
                    break;
            }
        }
        return accepted;
    }

    private static OscObservation Merge(OscObservation current, OscObservation? next)
    {
        if (next is not { } n) return current;
        return new OscObservation(
            n.Directory ?? current.Directory,
            n.Title ?? current.Title,
            n.AgentState ?? current.AgentState,
            n.CommandExitCode ?? (n.AgentState == AgentStates.Working ? null : current.CommandExitCode),
            current.Attention || n.Attention,
            n.Notice ?? current.Notice,
            n.AgentKind ?? current.AgentKind,
            n.RemoteDirectory ?? current.RemoteDirectory,
            n.ProgressState ?? current.ProgressState,
            n.ProgressState.HasValue ? n.ProgressValue : current.ProgressValue);
    }

    private State BeginOsc()
    {
        _length = 0;
        _decoder.Reset();
        return State.Osc;
    }

    private bool Append(byte value)
    {
        Span<char> chars = stackalloc char[2];
        Span<byte> single = stackalloc byte[1];
        single[0] = value;
        var produced = _decoder.GetChars(single, chars, false);
        if (_length + produced > MaxPayload) return false;
        for (var i = 0; i < produced; i++) _payload[_length++] = chars[i];
        return true;
    }

    private OscObservation? Complete()
    {
        var text = new string(_payload, 0, _length);
        _state = State.Normal;
        _length = 0;
        if (text.StartsWith("7;", StringComparison.Ordinal))
        {
            // OSC 7 carries the working directory: file://host/path.
            if (TryParseLocalDirectory(text[2..], out var directory)) return new OscObservation(Directory: directory);
            if (!string.IsNullOrWhiteSpace(_wslDistro) && TryParseWslDirectory(text[2..], _wslDistro, out directory))
                return new OscObservation(Directory: directory);
            if (TryParseRemoteUnixDirectory(text[2..], out var remoteDir))
                return new OscObservation(RemoteDirectory: remoteDir);
            return null;
        }
        if (text.StartsWith("9;9;", StringComparison.Ordinal))
        {
            // OSC 9;9;path (Windows Terminal / PowerShell / Oh My Posh CWD notification).
            return TryParseLocalPath(text[4..], out var directory) ? new OscObservation(Directory: directory) : null;
        }
        if (text.StartsWith("0;", StringComparison.Ordinal) || text.StartsWith("2;", StringComparison.Ordinal))
        {
            // OSC 0/2 carry the window title. Keep it short and free of control characters.
            var title = text[2..].Trim();
            if (title.Length is 0 or > 512 || title.Any(char.IsControl)) return null;
            return new OscObservation(Title: title);
        }
        if (text.StartsWith("133;", StringComparison.Ordinal) || text.StartsWith("633;", StringComparison.Ordinal))
        {
            var body = text[4..];
            var parts = body.Split(';');
            if (parts.Length == 0 || parts[0].Length == 0) return null;
            return parts[0] switch
            {
                // B ends the prompt: the shell waits for a command. Only C says that one runs.
                "A" or "B" => new OscObservation(AgentState: AgentStates.Idle),
                "C" => new OscObservation(AgentState: AgentStates.Working),
                "D" => new OscObservation(AgentState: AgentStates.Idle, CommandExitCode: parts.Length > 1 && int.TryParse(parts[1], out var code) ? code : 0),
                _ => null
            };
        }
        if (text.StartsWith("7501;", StringComparison.Ordinal)) return ParseAgentStatus(text[5..]);
        if (text.StartsWith("9;4;", StringComparison.Ordinal)) return ParseProgress(text[4..]);
        // OSC 9 (excluding 9;4;... progress bars), OSC 99 (kitty), OSC 777;notify (rxvt / VTE) and iTerm2
        // RequestAttention ask for the user. Keep the message, so the attention list can say what is wanted.
        if (text.StartsWith("9;", StringComparison.Ordinal))
            return new OscObservation(Attention: true, Notice: CleanNotice(text[2..]));
        if (text.StartsWith("99;", StringComparison.Ordinal))
        {
            // OSC 99 ; metadata ; payload. A title chunk (p=title) and the body both read well as the notice.
            var rest = text[3..];
            var split = rest.IndexOf(';');
            return new OscObservation(Attention: true, Notice: split >= 0 ? CleanNotice(rest[(split + 1)..]) : null);
        }
        if (text.StartsWith("777;notify;", StringComparison.Ordinal))
        {
            // OSC 777 ; notify ; title ; body
            var parts = text[11..].Split(';', 2);
            var body = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : parts[0];
            return new OscObservation(Attention: true, Notice: CleanNotice(body));
        }
        if (text.StartsWith("1337;RequestAttention=", StringComparison.Ordinal))
            return new OscObservation(Attention: true);
        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex StatusField = new(
        @"(?<key>[A-Za-z_][A-Za-z0-9_-]*)=(?<value>.*?)(?=[:;][A-Za-z_][A-Za-z0-9_-]*=|$)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// OSC 7501 is an agent status report: <c>ESC ] 7501 ; state=blocked:app=claude:msg=Allow edit? ST</c>.
    /// Fields are key=value, separated by ':' or ';'. Unknown keys are ignored, so later fields never break it.
    /// </summary>
    internal static OscObservation? ParseAgentStatus(string body)
    {
        string? state = null, app = null, message = null;
        foreach (System.Text.RegularExpressions.Match match in StatusField.Matches(body))
        {
            var value = match.Groups["value"].Value.Trim();
            switch (match.Groups["key"].Value.ToLowerInvariant())
            {
                case "state" or "status": state = AgentStates.Parse(value); break;
                case "app" or "agent" or "name": app = value.Length is > 0 and <= 64 && !value.Any(char.IsControl) ? value : null; break;
                case "msg" or "message" or "text" or "detail": message = CleanNotice(value); break;
            }
        }
        if (state is null && message is null) return null;
        return new OscObservation(AgentState: state, Attention: state == AgentStates.Blocked, Notice: message, AgentKind: app);
    }

    /// <summary>
    /// OSC 9;4 (ConEmu / Windows Terminal progress bar): <c>ESC ] 9 ; 4 ; state [ ; progress ] ST</c>.
    /// State: 0=none, 1=normal, 2=error, 3=indeterminate, 4=paused. Progress is clamped to 0..100.
    /// </summary>
    internal static OscObservation? ParseProgress(string body)
    {
        var parts = body.Split(';');
        if (parts.Length == 0 || !int.TryParse(parts[0].Trim(), out var state)) return null;
        if (state is < ProgressStates.None or > ProgressStates.Paused) return null;
        var parsed = 0;
        var hasValue = parts.Length > 1 && int.TryParse(parts[1].Trim(), out parsed);
        var value = state switch
        {
            ProgressStates.None or ProgressStates.Indeterminate => 0,
            ProgressStates.Normal => hasValue ? Math.Clamp(parsed, 0, 100) : 0,
            ProgressStates.Error or ProgressStates.Paused => hasValue ? Math.Clamp(parsed, 0, 100) : 100,
            _ => 0
        };
        return new OscObservation(ProgressState: state, ProgressValue: value);
    }

    /// <summary>One line, no control characters, at most 200 characters; null when nothing is left.</summary>
    internal static string? CleanNotice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var builder = new System.Text.StringBuilder(Math.Min(text.Length, 200));
        foreach (var c in text)
        {
            if (builder.Length >= 200) break;
            builder.Append(char.IsControl(c) ? ' ' : c);
        }
        var cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    public static bool TryParseLocalPath(string rawPath, out string directory)
    {
        directory = "";
        var path = rawPath.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
            path = path[1..^1].Trim();
        if (path.Length is 0 or > MaxPayload || path.Contains('\0')) return false;
        if (!Path.IsPathFullyQualified(path)) return false;
        try
        {
            var full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) return false;
            directory = full;
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Maps a WSL Linux path to a Windows path: /mnt/c/... to C:\..., other paths to \\wsl$\&lt;distro&gt;\...</summary>
    public static bool TryMapWslPath(string unixPath, string? distro, out string windowsPath)
    {
        windowsPath = "";
        if (string.IsNullOrWhiteSpace(unixPath) || !unixPath.StartsWith('/') || unixPath.Length > MaxPayload || unixPath.Contains('\0'))
            return false;
        var path = unixPath.Replace('\\', '/');
        if (path.StartsWith("//", StringComparison.Ordinal)) return false;
        var driveMatch = System.Text.RegularExpressions.Regex.Match(path, @"^/mnt/([a-zA-Z])(?:/(.*))?$");
        if (driveMatch.Success)
        {
            var drive = char.ToUpperInvariant(driveMatch.Groups[1].Value[0]);
            var rest = driveMatch.Groups[2].Success ? driveMatch.Groups[2].Value.Replace('/', '\\') : "";
            windowsPath = $"{drive}:\\{rest}";
            if (windowsPath.Length > 3) windowsPath = windowsPath.TrimEnd('\\');
            return true;
        }
        var distroName = !string.IsNullOrWhiteSpace(distro) ? distro!.Trim()
            : Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is { Length: > 0 } envDistro ? envDistro.Trim() : "Ubuntu";
        var tail = path.Trim('/').Replace('/', '\\');
        windowsPath = tail.Length == 0 ? $@"\\wsl$\{distroName}" : $@"\\wsl$\{distroName}\{tail}";
        return true;
    }

    public static bool TryParseRemoteUnixDirectory(string uri, out string directory)
    {
        directory = "";
        if (uri.Length is 0 or > MaxPayload) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile) return false;
        string unixPath;
        try { unixPath = Uri.UnescapeDataString(parsed.AbsolutePath); }
        catch { return false; }
        if (!unixPath.StartsWith('/') || unixPath.StartsWith("//", StringComparison.Ordinal) || unixPath.Contains('\0'))
            return false;
        directory = unixPath;
        return true;
    }

    public static bool TryParseWslDirectory(string uri, string? distro, out string directory)
    {
        directory = "";
        if (uri.Length is 0 or > MaxPayload) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile) return false;
        string unixPath;
        try { unixPath = Uri.UnescapeDataString(parsed.AbsolutePath); }
        catch { return false; }
        if (!unixPath.StartsWith('/') || unixPath.StartsWith("//", StringComparison.Ordinal)) return false;
        if (!TryMapWslPath(unixPath, distro, out var mapped)) return false;
        var host = parsed.Host;
        if (host.Length != 0
            && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && !host.Equals(System.Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            && !unixPath.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(distro))
            return false;
        directory = mapped;
        return true;
    }

    /// <summary>Accepts file URIs for this machine whose target is an existing directory.</summary>
    public static bool TryParseLocalDirectory(string uri, out string directory)
    {
        directory = "";
        if (uri.Length is 0 or > MaxPayload) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        if (!parsed.IsFile || parsed.IsUnc) return false;
        var host = parsed.Host;
        // Empty host, "localhost" and the local machine name are the accepted local forms; WSL shells
        // under a different host name therefore cannot silently redirect a Windows restart.
        if (host.Length != 0
            && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            && !host.Equals(System.Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return false;
        string path;
        try { path = parsed.LocalPath; }
        catch (Exception) { return false; }
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0')) return false;
        try
        {
            var full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) return false;
            directory = full;
            return true;
        }
        catch (Exception) { return false; }
    }
}
