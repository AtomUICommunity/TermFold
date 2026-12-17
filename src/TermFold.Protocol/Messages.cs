using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TermFold.Protocol;

public sealed record LaunchSpec
{
    public string? Id { get; init; }
    public string Name { get; init; } = "Terminal";
    public string? ProjectId { get; init; }
    public string Executable { get; init; } = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh";
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public IReadOnlyList<string> ResumeArguments { get; init; } = [];
    public string WorkingDirectory { get; init; } = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
    /// <summary>Overrides inherited environment. Empty values remove inherited variables (Porta.Pty semantics).</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public int Columns { get; init; } = 120;
    public int Rows { get; init; } = 32;
}

public sealed record SessionInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? ProjectId { get; init; }
    public required string Executable { get; init; }
    public required IReadOnlyList<string> Arguments { get; init; }
    public required string WorkingDirectory { get; init; }
    public int Pid { get; init; }
    public string State { get; init; } = SessionStates.Running;
    public int? ExitCode { get; init; }
    public int ExitSignal { get; init; }
    public bool RestoredFromState { get; init; }
    /// <summary>Title reported by the shell through OSC 0/2, when it emits one.</summary>
    public string? OscTitle { get; init; }
    public string TitleSource { get; init; } = "osc";
    public string AgentState { get; init; } = "unknown";
    public DateTimeOffset? AttentionAt { get; init; }
    public string? StateSource { get; init; }
    public int? LastCommandExitCode { get; init; }
    public int Columns { get; init; }
    public int Rows { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public required LaunchSpec Launch { get; init; }
}

public sealed record HostInfo(int ProcessId, int ProtocolVersion, string? ProgramVersion = null);
public sealed record SessionId(string Id);
public sealed record RestartRequest(string Id, string? Mode = null);
public sealed record RenameRequest(string Id, string Name, string? TitleSource = null);
public sealed record SetStateRequest(string Id, string AgentState, string? StateSource = "hook", DateTimeOffset? AttentionAt = null);
public sealed record ResizeRequest(int Columns, int Rows);
public sealed record InputRequest(byte[] Data);
public sealed record OutputFrame(long Offset, byte[] Data);
public sealed record ExitFrame(int ExitCode, int ExitSignal);
public sealed record AttachResult(SessionInfo Session, long ReplayStart, long ReplayEnd);
public sealed record SessionEvent(string Kind, IReadOnlyList<SessionInfo>? Sessions = null, SessionInfo? Session = null, string? SessionId = null);

/// <summary>
/// Values of <see cref="SessionInfo.State"/>. Strings on the wire, so a host and a desktop of different
/// versions keep understanding each other; named here so no caller spells one by hand.
/// </summary>
public static class SessionStates
{
    public const string Running = "running";
    public const string Exited = "exited";
}

/// <summary>Values of <see cref="SessionInfo.AgentState"/>, as reported by shell integration (OSC 133 and friends).</summary>
public static class AgentStates
{
    public const string Working = "working";
    public const string Idle = "idle";
    /// <summary>Waiting for the user: a prompt, a confirmation, a permission request.</summary>
    public const string Blocked = "blocked";
}

public static class ErrorCodes
{
    public const string AlreadyAttached = "already-attached";
    public const string Exited = "exited";
    public const string Restarting = "restarting";
    public const string NotFound = "not-found";
    public const string AlreadyExists = "already-exists";
    public const string InvalidDirectory = "invalid-directory";
    public const string SpawnFailed = "spawn-failed";
    public const string InvalidArgument = "invalid-argument";
    public const string HostStopping = "host-stopping";
    public const string ProtocolMismatch = "protocol-mismatch";
    public const string HostNotFound = "host-not-found";
    public const string HostStartFailed = "host-start-failed";
    public const string HostTimeout = "host-timeout";
    public const string HostDisconnected = "host-disconnected";
    public const string UnexpectedResponse = "unexpected-response";
}

/// <summary>One UTF-8 JSON object per line. Bytes use JSON's base64 representation, never text decoding.</summary>
public sealed record Message
{
    public string? Id { get; init; }
    public required string Action { get; init; }
    public JsonElement Payload { get; init; }
    public string? Error { get; init; }
    public string? Code { get; init; }
    public static Message Create(string? id, string action, object? payload = null, string? error = null, string? code = null) =>
        new() { Id = id, Action = action, Payload = Wire.SerializePayload(payload), Error = error, Code = code };
    public T Get<T>()
    {
        if (typeof(T) == typeof(SessionInfo[]))
        {
            var items = Payload.Deserialize(ProtocolJsonContext.TypeInfo<List<SessionInfo>>()) ?? throw new InvalidDataException("Missing session list payload");
            return (T)(object)items.ToArray();
        }
        return Payload.Deserialize(ProtocolJsonContext.TypeInfo<T>()) ?? throw new InvalidDataException($"Missing {typeof(T).Name} payload");
    }
}

public static class Wire
{
    public const int ProtocolVersion = 2;
    public const int MaxLineCharacters = 2 * 1024 * 1024;
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
    internal static JsonElement SerializePayload(object? payload) => payload switch
    {
        null => JsonDocument.Parse("null").RootElement.Clone(),
        LaunchSpec x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<LaunchSpec>()),
        SessionInfo x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<SessionInfo>()),
        SessionInfo[] x => JsonSerializer.SerializeToElement(x.ToList(), ProtocolJsonContext.TypeInfo<List<SessionInfo>>()),
        HostInfo x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<HostInfo>()),
        SessionId x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<SessionId>()),
        RestartRequest x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<RestartRequest>()),
        RenameRequest x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<RenameRequest>()),
        SetStateRequest x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<SetStateRequest>()),
        ResizeRequest x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<ResizeRequest>()),
        InputRequest x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<InputRequest>()),
        OutputFrame x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<OutputFrame>()),
        ExitFrame x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<ExitFrame>()),
        AttachResult x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<AttachResult>()),
        SessionEvent x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<SessionEvent>()),
        string x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<string>()),
        int x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<int>()),
        bool x => JsonSerializer.SerializeToElement(x, ProtocolJsonContext.TypeInfo<bool>()),
        _ => throw new NotSupportedException($"No protocol JSON metadata registered for {payload.GetType()}.")
    };
    public static string DefaultPipeName { get; } = "termfold-v1-" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(System.Environment.UserDomainName + "\\" + System.Environment.UserName)))[..20];

    /// <summary>
    /// Unix pipes are unix domain sockets under the temp directory and that path is limited to 104
    /// characters. A long custom name (or a long TMPDIR) would otherwise fail deep inside .NET, so an
    /// oversized name is replaced by a short, stable hash before either side uses it.
    /// </summary>
    public static string FitPipeName(string name)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrEmpty(name)) return name;
        var budget = 104 - Path.Combine(Path.GetTempPath(), "CoreFxPipe_").Length;
        if (name.Length <= budget) return name;
        return "tf-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..20].ToLowerInvariant();
    }
    public static string DefaultDataDirectory => Path.GetFullPath(System.Environment.GetEnvironmentVariable("TERMFOLD_DATA")
        is { Length: > 0 } custom ? custom : Path.Combine(System.Environment.GetFolderPath(
        System.Environment.SpecialFolder.LocalApplicationData), "TermFold"));
    public static string DefaultStatePath(string pipeName) => Path.Combine(DefaultDataDirectory, "host",
        $"sessions-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pipeName)))[..20]}.json");
    public static string DefaultLogPath => Path.Combine(DefaultDataDirectory, "host", "session-host.log");

    private sealed class LineBuffer
    {
        public readonly char[] Characters = new char[8192];
        public int Position;
        public int Length;
        // The line being read and its UTF-8, owned by this reader. Deserialize(string) would transcode through
        // ArrayPool<byte>.Shared instead, whose per-thread caches keep a 2-4 MB array for every thread that ever
        // read a large replay: about 28 MB in the desktop after a few workspace switches.
        public char[] Line = new char[SmallLine];
        public byte[] Utf8 = new byte[SmallLine];
    }
    // Holds a live 8 KiB or replay 16 KiB output frame as base64 JSON; a reader never keeps more than this.
    private const int SmallLine = 24 * 1024;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StreamReader, LineBuffer> Buffers = new();

    public static async Task<Message?> ReadAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        // One reader per pipe. Keep surplus characters for the next line, avoiding a per-byte async call.
        // Unlike ReadLineAsync this enforces a limit before allocating an arbitrarily large message.
        var buffer = Buffers.GetValue(reader, _ => new LineBuffer());
        var length = 0;
        while (true)
        {
            if (buffer.Position == buffer.Length)
            {
                buffer.Length = await reader.ReadAsync(buffer.Characters.AsMemory(), cancellationToken).ConfigureAwait(false);
                buffer.Position = 0;
                if (buffer.Length == 0)
                {
                    if (length == 0) return null;
                    throw new EndOfStreamException("Incomplete JSON line");
                }
            }
            var remaining = buffer.Characters.AsSpan(buffer.Position, buffer.Length - buffer.Position);
            var newline = remaining.IndexOf('\n');
            var count = newline >= 0 ? newline : remaining.Length;
            if (length + count > MaxLineCharacters) throw new InvalidDataException("Protocol line is too large");
            if (length + count > buffer.Line.Length)
                Array.Resize(ref buffer.Line, Math.Min(MaxLineCharacters, Math.Max(length + count, buffer.Line.Length * 2)));
            remaining[..count].CopyTo(buffer.Line.AsSpan(length));
            length += count;
            buffer.Position += count + (newline >= 0 ? 1 : 0);
            if (newline >= 0) break;
        }
        var characters = buffer.Line.AsSpan(0, length);
        var needed = Encoding.UTF8.GetByteCount(characters);
        var bytes = needed <= buffer.Utf8.Length ? buffer.Utf8 : new byte[needed];
        var used = Encoding.UTF8.GetBytes(characters, bytes);
        // A reader lives as long as its pipe, one per terminal: a large line must not keep its buffer.
        if (buffer.Line.Length > SmallLine) buffer.Line = new char[SmallLine];
        return JsonSerializer.Deserialize(bytes.AsSpan(0, used), ProtocolJsonContext.TypeInfo<Message>()) ?? throw new InvalidDataException("Empty JSON message");
    }

    public static async Task WriteAsync(StreamWriter writer, Message message, CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(message, ProtocolJsonContext.TypeInfo<Message>()).AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static StreamReader Reader(Stream stream) => new(stream, new UTF8Encoding(false, true), false, 8192, leaveOpen: true);
    public static StreamWriter Writer(Stream stream) => new(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { NewLine = "\n" };
}
