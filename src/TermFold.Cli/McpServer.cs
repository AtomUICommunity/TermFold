using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TermFold.Protocol;
using TermFold.Sessions;

namespace TermFold.Cli;

/// <summary>
/// Minimal, AOT-safe Model Context Protocol (MCP) server over stdio (newline-delimited JSON-RPC 2.0).
/// Exposes TermFold's non-attaching Protocol v2 session operations so MCP-capable agents can inspect,
/// spawn, read, drive, and wait on terminal panes without screen-scraping.
/// </summary>
internal interface IMcpSessionBridge
{
    Task<IReadOnlyList<SessionInfo>> ListAsync(CancellationToken ct);
    Task<SessionInfo> CreateAsync(LaunchSpec spec, CancellationToken ct);
    Task<string> ReadAsync(string sessionId, int lines, CancellationToken ct);
    Task WriteInputAsync(string sessionId, byte[] data, CancellationToken ct);
    Task<SessionInfo> NotifyAsync(string sessionId, string message, bool attention, CancellationToken ct);
    Task<SessionInfo?> WaitStateAsync(string sessionId, string targetState, TimeSpan timeout, CancellationToken ct);
}

internal sealed class SessionClientMcpBridge(SessionClient client) : IMcpSessionBridge
{
    public async Task<IReadOnlyList<SessionInfo>> ListAsync(CancellationToken ct)
    {
        if (!await client.ProbeAsync(ct)) return [];
        return await client.ListAsync(ct);
    }

    public async Task<SessionInfo> CreateAsync(LaunchSpec spec, CancellationToken ct)
    {
        await client.EnsureHostAsync(ct);
        return await client.CreateAsync(spec, ct);
    }

    public Task<string> ReadAsync(string sessionId, int lines, CancellationToken ct) =>
        client.ReadAsync(sessionId, lines, ct);

    public async Task WriteInputAsync(string sessionId, byte[] data, CancellationToken ct) =>
        await client.WriteInputAsync(sessionId, data, ct);

    public Task<SessionInfo> NotifyAsync(string sessionId, string message, bool attention, CancellationToken ct) =>
        client.NotifyAsync(sessionId, message, attention, ct);

    public async Task<SessionInfo?> WaitStateAsync(string sessionId, string targetState, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        SessionInfo? matched = null;
        try
        {
            await client.SubscribeEventsAsync(ev =>
            {
                IEnumerable<SessionInfo> candidates = ev.Kind == "snapshot" && ev.Sessions is not null
                    ? ev.Sessions
                    : ev.Session is not null ? [ev.Session] : [];
                var s = candidates.FirstOrDefault(x => x.Id == sessionId);
                if (s is not null && MatchesState(s, targetState))
                {
                    matched = s;
                    cts.Cancel();
                }
                return Task.CompletedTask;
            }, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
        return matched;
    }

    internal static bool MatchesState(SessionInfo s, string target) => target switch
    {
        "exited" => s.State == SessionStates.Exited,
        _ => string.Equals(s.AgentState, target, StringComparison.OrdinalIgnoreCase)
    };
}

internal static class McpServer
{
    private const string ProtocolVersion = "2024-11-05";

    public static async Task<int> RunAsync(SessionClient client, CancellationToken ct = default)
    {
        var bridge = new SessionClientMcpBridge(client);
        var stdout = Console.Out;
        while (!ct.IsCancellationRequested)
        {
            var line = await Console.In.ReadLineAsync(ct);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var response = await HandleLineAsync(line, bridge, ct);
            if (response is not null)
            {
                await stdout.WriteLineAsync(response);
                await stdout.FlushAsync(ct);
            }
        }
        return 0;
    }

    internal static async Task<string?> HandleLineAsync(string line, IMcpSessionBridge bridge, CancellationToken ct = default)
    {
        JsonNode? id = null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ErrorResponse(null, -32600, "Invalid Request");

            if (root.TryGetProperty("id", out var idEl))
                id = JsonNode.Parse(idEl.GetRawText());

            var method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString() : null;
            if (string.IsNullOrEmpty(method))
                return id is null ? null : ErrorResponse(id, -32600, "Missing method");

            // Notifications have no id and must not receive a response.
            if (method.StartsWith("notifications/", StringComparison.Ordinal))
                return null;

            return method switch
            {
                "initialize" => OkResponse(id, BuildInitializeResult()),
                "ping" => OkResponse(id, new JsonObject()),
                "tools/list" => OkResponse(id, new JsonObject { ["tools"] = BuildToolList() }),
                "tools/call" => await HandleToolCallAsync(id, root, bridge, ct),
                _ => id is null ? null : ErrorResponse(id, -32601, $"Method not found: {method}")
            };
        }
        catch (JsonException ex)
        {
            return ErrorResponse(id, -32700, $"Parse error: {ex.Message}");
        }
        catch (Exception ex)
        {
            return id is null ? null : ErrorResponse(id, -32603, ex.Message);
        }
    }

    private static JsonObject BuildInitializeResult()
    {
        var version = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0.3.0";
        return new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject()
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "termfold",
                ["version"] = version
            }
        };
    }

    private static JsonArray BuildToolList() => new(
        ToolDef("list_sessions", "List all TermFold terminal sessions with state, agent status, directory, title, notice, and progress.",
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }),
        ToolDef("new_session", "Start a new persistent terminal session, optionally split beside an existing pane.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["executable"] = Prop("string", "Program to launch (e.g. pwsh, bash, claude, codex)."),
                    ["args"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = "Command-line arguments." },
                    ["cwd"] = Prop("string", "Working directory. Defaults to current directory or split anchor directory."),
                    ["name"] = Prop("string", "Display name for the pane."),
                    ["project_id"] = Prop("string", "Optional TermFold project id."),
                    ["split_of"] = Prop("string", "Optional session id to split beside (use '.' for $TERMFOLD_SESSION_ID)."),
                    ["direction"] = Prop("string", "Split direction: 'right' or 'down'.")
                },
                ["required"] = new JsonArray("executable")
            }),
        ToolDef("read_pane", "Read the last N lines of plain-text output from a terminal session.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["session_id"] = Prop("string", "Target session id (defaults to $TERMFOLD_SESSION_ID if omitted)."),
                    ["lines"] = Prop("integer", "Number of recent lines to read (default 50, max 500).")
                }
            }),
        ToolDef("send_input", "Write text or a command to a running terminal session without attaching.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["session_id"] = Prop("string", "Target session id."),
                    ["text"] = Prop("string", "Text to send to the terminal."),
                    ["enter"] = Prop("boolean", "Append a carriage return to submit the command (default false).")
                },
                ["required"] = new JsonArray("session_id", "text")
            }),
        ToolDef("wait_state", "Wait until a terminal session reaches a target state (idle, working, blocked, done, exited).",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["session_id"] = Prop("string", "Target session id."),
                    ["state"] = Prop("string", "Target state: idle, working, blocked, done, or exited (default idle)."),
                    ["timeout_seconds"] = Prop("integer", "Maximum seconds to wait (default 60, max 600).")
                },
                ["required"] = new JsonArray("session_id")
            }),
        ToolDef("notify", "Show a notification message for a terminal session and optionally mark it as needing attention.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["session_id"] = Prop("string", "Target session id (defaults to $TERMFOLD_SESSION_ID if omitted)."),
                    ["message"] = Prop("string", "Notification message text."),
                    ["attention"] = Prop("boolean", "Mark the session as blocked / needing user attention (default false).")
                },
                ["required"] = new JsonArray("message")
            }),
        ToolDef("explain_session", "Inspect detailed state and diagnostic metadata for a terminal session.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["session_id"] = Prop("string", "Target session id (defaults to $TERMFOLD_SESSION_ID if omitted).")
                }
            })
    );

    private static JsonObject ToolDef(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema
    };

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description
    };

    private static async Task<string> HandleToolCallAsync(JsonNode? id, JsonElement root, IMcpSessionBridge bridge, CancellationToken ct)
    {
        if (!root.TryGetProperty("params", out var p) || p.ValueKind != JsonValueKind.Object)
            return ErrorResponse(id, -32602, "Missing params");
        var name = p.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
        if (string.IsNullOrEmpty(name))
            return ErrorResponse(id, -32602, "Missing tool name");

        var args = p.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.Object
            ? aEl : default;

        try
        {
            var text = name switch
            {
                "list_sessions" => await CallListAsync(bridge, ct),
                "new_session" => await CallNewAsync(bridge, args, ct),
                "read_pane" => await CallReadAsync(bridge, args, ct),
                "send_input" => await CallSendAsync(bridge, args, ct),
                "wait_state" => await CallWaitAsync(bridge, args, ct),
                "notify" => await CallNotifyAsync(bridge, args, ct),
                "explain_session" => await CallExplainAsync(bridge, args, ct),
                _ => throw new InvalidOperationException($"Unknown tool '{name}'.")
            };
            return OkResponse(id, ToolResult(text, isError: false));
        }
        catch (Exception ex)
        {
            return OkResponse(id, ToolResult(ex.Message, isError: true));
        }
    }

    private static async Task<string> CallListAsync(IMcpSessionBridge bridge, CancellationToken ct)
    {
        var sessions = await bridge.ListAsync(ct);
        var arr = new JsonArray();
        foreach (var s in sessions) arr.Add((JsonNode)SessionSummaryJson(s));
        return arr.ToJsonString();
    }

    private static async Task<string> CallNewAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var exe = GetString(args, "executable");
        if (string.IsNullOrWhiteSpace(exe)) throw new ArgumentException("executable is required.");
        var exeArgs = GetStringArray(args, "args");
        var cwd = GetString(args, "cwd");
        var name = GetString(args, "name");
        var projectId = GetString(args, "project_id");
        var splitOf = GetString(args, "split_of");
        var direction = (GetString(args, "direction") ?? "right").ToLowerInvariant();
        if (direction is not ("right" or "down"))
            throw new ArgumentException("direction must be 'right' or 'down'.");

        SessionInfo? anchor = null;
        if (!string.IsNullOrWhiteSpace(splitOf))
        {
            if (splitOf == ".") splitOf = Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID");
            if (string.IsNullOrWhiteSpace(splitOf)) throw new ArgumentException("split_of='.' requires TERMFOLD_SESSION_ID.");
            anchor = (await bridge.ListAsync(ct)).FirstOrDefault(s => s.Id == splitOf)
                ?? throw new InvalidOperationException($"Session '{splitOf}' was not found.");
        }

        var session = await bridge.CreateAsync(new LaunchSpec
        {
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exe) : name,
            ProjectId = projectId ?? anchor?.ProjectId,
            Executable = exe,
            Arguments = exeArgs,
            WorkingDirectory = string.IsNullOrWhiteSpace(cwd) ? (anchor?.WorkingDirectory ?? Environment.CurrentDirectory) : Path.GetFullPath(cwd),
            PlaceNear = anchor?.Id,
            PlaceDirection = anchor is null ? null : direction
        }, ct);
        return SessionSummaryJson(session).ToJsonString();
    }

    private static async Task<string> CallReadAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var lines = Math.Clamp(GetInt(args, "lines") ?? 50, 1, 500);
        return await bridge.ReadAsync(sessionId, lines, ct);
    }

    private static async Task<string> CallSendAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var text = GetString(args, "text") ?? throw new ArgumentException("text is required.");
        var enter = GetBool(args, "enter") ?? false;
        var payload = Encoding.UTF8.GetBytes(enter ? text + "\r" : text);
        await bridge.WriteInputAsync(sessionId, payload, ct);
        return $"Sent {payload.Length} bytes to {sessionId}.";
    }

    private static async Task<string> CallWaitAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var state = (GetString(args, "state") ?? AgentStates.Idle).Trim().ToLowerInvariant();
        var timeoutSec = Math.Clamp(GetInt(args, "timeout_seconds") ?? 60, 1, 600);
        var matched = await bridge.WaitStateAsync(sessionId, state, TimeSpan.FromSeconds(timeoutSec), ct);
        if (matched is null)
            throw new TimeoutException($"Timed out after {timeoutSec}s waiting for session '{sessionId}' to reach '{state}'.");
        return SessionSummaryJson(matched).ToJsonString();
    }

    private static async Task<string> CallNotifyAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var message = GetString(args, "message");
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("message is required.");
        var attention = GetBool(args, "attention") ?? false;
        var updated = await bridge.NotifyAsync(sessionId, message, attention, ct);
        return SessionSummaryJson(updated).ToJsonString();
    }

    private static async Task<string> CallExplainAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var session = (await bridge.ListAsync(ct)).FirstOrDefault(s => s.Id == sessionId)
            ?? throw new InvalidOperationException($"Session '{sessionId}' was not found.");
        return SessionSummaryJson(session).ToJsonString();
    }

    private static string ResolveSessionId(string? explicitId)
    {
        var id = string.IsNullOrWhiteSpace(explicitId) || explicitId == "."
            ? Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID")
            : explicitId;
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("session_id is required when TERMFOLD_SESSION_ID is not set.");
        return id;
    }

    private static JsonObject SessionSummaryJson(SessionInfo s) => new()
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

    private static JsonObject ToolResult(string text, bool isError) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError
    };

    private static string OkResponse(JsonNode? id, JsonNode result) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result
    }.ToJsonString();

    private static string ErrorResponse(JsonNode? id, int code, string message) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    }.ToJsonString();

    private static string? GetString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() : null;

    private static int? GetInt(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)
            ? v : null;

    private static bool? GetBool(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            ? el.GetBoolean() : null;

    private static string[] GetStringArray(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s) list.Add(s);
        return list.ToArray();
    }
}
