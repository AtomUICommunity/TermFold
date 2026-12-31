using System.Diagnostics;
using System.Text.Json;
using TermFold.Protocol;
using TermFold.Sessions;

namespace TermFold.Cli;

/// <summary>
/// <c>termfold hook claude|codex</c>: turns an agent's hook call into a state report for the terminal it runs in.
/// The report carries the agent's own session id, so a restart can resume exactly that conversation.
/// A hook runs inside the agent's turn, so it answers within a few seconds, writes nothing, and always exits 0:
/// a missing TermFold must never break the agent.
/// </summary>
internal static class AgentHooks
{
    /// <summary>The Claude Code hook events TermFold installs, in the order they happen.</summary>
    public static readonly string[] ClaudeEvents = TermFold.Data.AgentIntegration.ClaudeEvents;
    /// <summary>The Gemini CLI hook events TermFold installs, in the order they happen.</summary>
    public static readonly string[] GeminiEvents = TermFold.Data.AgentIntegration.GeminiEvents;

    /// <summary>The top-level line in ~/.codex/config.toml that makes Codex call TermFold after each turn.</summary>
    public const string CodexNotifyLine = TermFold.Data.AgentIntegration.CodexNotifyLine;

    public static async Task<int> RunAsync(string pipeName, string[] args)
    {
        try
        {
            var terminal = Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID");
            if (args.Length == 0) return 0;
            // Before the terminal check: the user's own notification has to run outside TermFold as well.
            if (args[0].Equals(TermFold.Data.AgentIntegration.CodexChainPrefix, StringComparison.OrdinalIgnoreCase))
                return await RunCodexChainAsync(pipeName, terminal, args);
            if (string.IsNullOrWhiteSpace(terminal)) return 0;
            var report = args[0].ToLowerInvariant() switch
            {
                // Claude Code passes the event as JSON on standard input.
                "claude" => Claude(terminal, args.Length > 1 ? args[1] : null, await ReadStandardInputAsync()),
                // Gemini CLI passes the event as JSON on standard input.
                "gemini" => Gemini(terminal, args.Length > 1 ? args[1] : null, await ReadStandardInputAsync()),
                // Codex passes it as the last command-line argument.
                "codex" => Codex(terminal, args.Length > 1 ? args[^1] : await ReadStandardInputAsync()),
                _ => null
            };
            if (report is null) return 0;
            using var client = new SessionClient(new SessionClientOptions { PipeName = pipeName, RequestTimeout = TimeSpan.FromSeconds(3) });
            await client.ReportAgentAsync(report);
        }
        catch (Exception) { /* Never fail the agent's turn. */ }
        return 0;
    }

    private static async Task<int> RunCodexChainAsync(string pipeName, string? terminal, string[] args)
    {
        var marker = Array.IndexOf(args, "--");
        if (marker < 0 || marker + 1 >= args.Length) return 0;
        var originalExecutable = args[marker + 1];
        var originalRest = args[(marker + 2)..];
        string? json = null;
        for (var i = originalRest.Length - 1; i >= 0; i--)
        {
            if (!originalRest[i].TrimStart().StartsWith('{')) continue;
            try { using var _ = JsonDocument.Parse(originalRest[i]); json = originalRest[i]; }
            catch (JsonException) { }
            break;
        }
        try
        {
            var start = new ProcessStartInfo(originalExecutable) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in originalRest) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is not null)
                await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(5)));
        }
        catch { }
        if (string.IsNullOrWhiteSpace(terminal)) return 0;
        json ??= originalRest.LastOrDefault();
        var report = Codex(terminal, json);
        if (report is null) return 0;
        using var client = new SessionClient(new SessionClientOptions { PipeName = pipeName, RequestTimeout = TimeSpan.FromSeconds(3) });
        await client.ReportAgentAsync(report);
        return 0;
    }

    internal static SetStateRequest? Claude(string terminal, string? eventName, string? json)
    {
        using var document = Parse(json);
        var root = document?.RootElement;
        eventName ??= Text(root, "hook_event_name");
        var agentSession = Text(root, "session_id");
        var message = Text(root, "message");
        var toolName = Text(root, "tool_name") ?? Text(root, "tool");
        var state = eventName switch
        {
            "SessionStart" => AgentStates.Idle,
            "UserPromptSubmit" => AgentStates.Working,
            // An idle reminder ("Claude is waiting for your input") is not a question: keep the finished state.
            "Notification" => Text(root, "notification_type") == "idle_prompt"
                || message?.Contains("waiting for your input", StringComparison.OrdinalIgnoreCase) == true ? "keep" : AgentStates.Blocked,
            "PermissionRequest" => AgentStates.Blocked,
            "PreToolUse" => "keep",
            "Stop" => AgentStates.Done,
            _ => null
        };
        if (state is null) return null;
        var notice = state == AgentStates.Blocked ? (message ?? toolName)
            : eventName == "PreToolUse" ? toolName : null;
        // Only a question is news: the idle reminder follows a Stop that already announced the finished task.
        return new SetStateRequest(terminal, state, "hook", state == AgentStates.Blocked ? DateTimeOffset.UtcNow : null,
            agentSession, "claude", notice);
    }

    internal static SetStateRequest? Gemini(string terminal, string? eventName, string? json)
    {
        using var document = Parse(json);
        var root = document?.RootElement;
        eventName ??= Text(root, "hook_event_name");
        var agentSession = Text(root, "session_id");
        var message = Text(root, "message");
        var toolName = Text(root, "tool_name") ?? Text(root, "tool");
        var state = eventName switch
        {
            "SessionStart" or "SessionEnd" => AgentStates.Idle,
            "BeforeAgent" or "UserPromptSubmit" => AgentStates.Working,
            "Notification" => Text(root, "notification_type") == "idle_prompt"
                || message?.Contains("waiting for your input", StringComparison.OrdinalIgnoreCase) == true ? "keep" : AgentStates.Blocked,
            "AfterAgent" or "Stop" => AgentStates.Done,
            _ => null
        };
        if (state is null) return null;
        var notice = state == AgentStates.Blocked ? (message ?? toolName) : null;
        return new SetStateRequest(terminal, state, "hook", state == AgentStates.Blocked ? DateTimeOffset.UtcNow : null,
            agentSession, "gemini", notice);
    }

    internal static SetStateRequest? Codex(string terminal, string? json)
    {
        using var document = Parse(json);
        var root = document?.RootElement;
        if (Text(root, "type") != "agent-turn-complete") return null;
        var last = Text(root, "last-assistant-message");
        var firstLine = last?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return new SetStateRequest(terminal, AgentStates.Done, "hook", null,
            Text(root, "thread-id") ?? Text(root, "session-id"), "codex", firstLine);
    }

    private static JsonDocument? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static async Task<string?> ReadStandardInputAsync()
    {
        if (!Console.IsInputRedirected) return null;
        var read = Console.In.ReadToEndAsync();
        return await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(2))) == read ? await read : null;
    }

    /// <summary>Adds or removes TermFold's entry in the agent's settings. A preview prints the file as it would become.</summary>
    public static int Install(string kind, string path, bool preview, bool uninstall)
    {
        TermFold.Data.AgentHookChange change;
        try { change = TermFold.Data.AgentHookFiles.Plan(kind, path, uninstall); }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"{path}: {ex.Message}");
            return 1;
        }
        if (preview)
        {
            Console.WriteLine($"Target: {change.Path}");
            Console.WriteLine(change.After ?? "(the file is removed)");
            return 0;
        }
        TermFold.Data.AgentHookFiles.Write(change);
        Console.WriteLine(!change.Changes ? $"Nothing to change in {change.Path}" : $"{(uninstall ? "Removed" : "Installed")} {kind} hooks in {change.Path}");
        return 0;
    }
}
