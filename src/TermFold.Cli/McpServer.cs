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
    Task<WaitResult> WaitStateAsync(string sessionId, string targetState, TimeSpan timeout, CancellationToken ct);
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

    public Task<WaitResult> WaitStateAsync(string sessionId, string targetState, TimeSpan timeout, CancellationToken ct) =>
        client.WaitAsync(sessionId, targetState, timeout, ct);
}

internal static class McpServer
{
    private const string ProtocolVersion = "2024-11-05";

    public static async Task<int> RunAsync(SessionClient client, CancellationToken ct = default)
    {
        await ServeAsync(Console.In, Console.Out, new SessionClientMcpBridge(client), ct);
        return 0;
    }

    /// <summary>
    /// Reads on while calls run, so a long wait can be cancelled and a ping is answered at once. Calls that act on
    /// terminals keep the order they were sent in; only waits run beside them.
    /// </summary>
    internal static async Task ServeAsync(TextReader input, TextWriter output, IMcpSessionBridge bridge, CancellationToken ct = default)
    {
        using var writing = new SemaphoreSlim(1);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = new System.Collections.Concurrent.ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        var tasks = new List<Task>();
        var queue = Task.CompletedTask;

        async Task AnswerAsync(string line, string? key, Task after)
        {
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(ended.Token);
            if (key is not null)
            {
                running[key] = cancel;
            }
            try
            {
                await after.WaitAsync(cancel.Token);
                var response = await HandleLineAsync(line, bridge, cancel.Token);
                // A cancelled request gets no answer.
                if (response is null || cancel.IsCancellationRequested)
                {
                    return;
                }
                await writing.WaitAsync(ct);
                try
                {
                    await output.WriteLineAsync(response);
                    await output.FlushAsync(ct);
                }
                finally { writing.Release(); }
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (key is not null)
                {
                    running.TryRemove(new(key, cancel));
                }
                cancel.Dispose();
            }
        }

        while (!ct.IsCancellationRequested && await input.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var (method, key, tool, cancelled) = Peek(line);
            if (method == "notifications/cancelled")
            {
                if (cancelled is not null && running.TryGetValue(cancelled, out var target))
                {
                    try { target.Cancel(); }
                    catch (ObjectDisposedException) { }
                }
                continue;
            }
            tasks.RemoveAll(task => task.IsCompleted);
            var answer = method != "tools/call" ? AnswerAsync(line, null, Task.CompletedTask) : AnswerAsync(line, key, queue);
            tasks.Add(answer);
            if (method == "tools/call" && tool != "wait_state")
            {
                queue = answer;
            }
        }
        // The client has gone. Finish what it asked for, but do not keep waiting for a terminal on its behalf.
        await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
        ended.Cancel();
        await Task.WhenAll(tasks);
    }

    private static (string? Method, string? Id, string? Tool, string? Cancelled) Peek(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return default;
            }
            var parameters = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
            return (GetString(root, "method"), root.TryGetProperty("id", out var id) ? id.GetRawText() : null, GetString(parameters, "name"),
                parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("requestId", out var target) ? target.GetRawText() : null);
        }
        catch (JsonException) { return default; }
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
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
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
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return OkResponse(id, ToolResult(ex.Message, isError: true));
        }
    }

    private static async Task<string> CallListAsync(IMcpSessionBridge bridge, CancellationToken ct)
    {
        var sessions = await bridge.ListAsync(ct);
        return SessionSummary.Json(sessions).ToJsonString();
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
        return SessionSummary.Json(session).ToJsonString();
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
        if (!SessionWait.States.Contains(state))
        {
            throw new ArgumentException($"Unknown state '{state}'. Use one of: {string.Join(", ", SessionWait.States)}.");
        }
        var timeoutSec = Math.Clamp(GetInt(args, "timeout_seconds") ?? 60, 1, 600);
        var result = await bridge.WaitStateAsync(sessionId, state, TimeSpan.FromSeconds(timeoutSec), ct);
        return result is { Outcome: WaitOutcome.Reached, Session: { } session } ? SessionSummary.Json(session).ToJsonString()
            : throw new InvalidOperationException(SessionSummary.Describe(result, sessionId, state));
    }

    private static async Task<string> CallNotifyAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var message = GetString(args, "message");
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("message is required.");
        var attention = GetBool(args, "attention") ?? false;
        var updated = await bridge.NotifyAsync(sessionId, message, attention, ct);
        return SessionSummary.Json(updated).ToJsonString();
    }

    private static async Task<string> CallExplainAsync(IMcpSessionBridge bridge, JsonElement args, CancellationToken ct)
    {
        var sessionId = ResolveSessionId(GetString(args, "session_id"));
        var session = (await bridge.ListAsync(ct)).FirstOrDefault(s => s.Id == sessionId)
            ?? throw new InvalidOperationException($"Session '{sessionId}' was not found.");
        return SessionSummary.Json(session).ToJsonString();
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
