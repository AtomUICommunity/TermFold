using System.Text;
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
    public static readonly string[] ClaudeEvents = ["SessionStart", "UserPromptSubmit", "Notification", "Stop"];

    /// <summary>The top-level line in ~/.codex/config.toml that makes Codex call TermFold after each turn.</summary>
    public const string CodexNotifyLine = "notify = [\"termfold\", \"hook\", \"codex\"]";

    public static async Task<int> RunAsync(string pipeName, string[] args)
    {
        try
        {
            var terminal = Environment.GetEnvironmentVariable("TERMFOLD_SESSION_ID");
            if (string.IsNullOrWhiteSpace(terminal) || args.Length == 0) return 0;
            var report = args[0].ToLowerInvariant() switch
            {
                // Claude Code passes the event as JSON on standard input.
                "claude" => Claude(terminal, args.Length > 1 ? args[1] : null, await ReadStandardInputAsync()),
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

    internal static SetStateRequest? Claude(string terminal, string? eventName, string? json)
    {
        using var document = Parse(json);
        var root = document?.RootElement;
        eventName ??= Text(root, "hook_event_name");
        var agentSession = Text(root, "session_id");
        var message = Text(root, "message");
        var state = eventName switch
        {
            "SessionStart" => AgentStates.Idle,
            "UserPromptSubmit" => AgentStates.Working,
            // An idle reminder ("Claude is waiting for your input") is not a question: keep the finished state.
            "Notification" => Text(root, "notification_type") == "idle_prompt"
                || message?.Contains("waiting for your input", StringComparison.OrdinalIgnoreCase) == true ? "keep" : AgentStates.Blocked,
            "Stop" => AgentStates.Done,
            _ => null
        };
        if (state is null) return null;
        // Only a question is news: the idle reminder follows a Stop that already announced the finished task.
        return new SetStateRequest(terminal, state, "hook", state == AgentStates.Blocked ? DateTimeOffset.UtcNow : null,
            agentSession, "claude", state == AgentStates.Blocked ? message : null);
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

    /// <summary>
    /// Adds (or removes) <see cref="CodexNotifyLine"/> in Codex's config.toml. A top-level key has to come before
    /// the first [table]. An existing notify program that is not TermFold's is left alone: Codex takes one.
    /// </summary>
    public static int InstallCodexNotify(string path, bool preview, bool uninstall)
    {
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        var newline = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = existing.Length == 0 ? new List<string>() : existing.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var firstTable = lines.FindIndex(l => l.TrimStart().StartsWith('['));
        var topLevel = firstTable < 0 ? lines.Count : firstTable;
        var notifyAt = lines.Take(topLevel).ToList().FindIndex(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*notify\s*="));
        var ours = notifyAt >= 0 && lines[notifyAt].Contains("termfold", StringComparison.OrdinalIgnoreCase);

        if (uninstall)
        {
            if (!ours) { Console.WriteLine($"No TermFold notify entry found in {path}."); return 0; }
            lines.RemoveAt(notifyAt);
        }
        else if (notifyAt >= 0 && !ours)
        {
            Console.Error.WriteLine($"{path} already sets notify to another program:\n  {lines[notifyAt].Trim()}\n" +
                "Codex runs one notify program, so TermFold left it unchanged. Call \"termfold hook codex \\\"$1\\\"\" from that program to keep both.");
            return 1;
        }
        else if (ours) lines[notifyAt] = CodexNotifyLine;
        else lines.Insert(topLevel, CodexNotifyLine);

        var updated = string.Join(newline, lines) + newline;
        if (preview)
        {
            Console.WriteLine($"Target: {path}");
            Console.WriteLine(uninstall ? "(uninstall preview)" : CodexNotifyLine);
            return 0;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, updated, new UTF8Encoding(false));
        Console.WriteLine($"{(uninstall ? "Removed" : "Installed")} Codex notify in {path}");
        return 0;
    }
}
