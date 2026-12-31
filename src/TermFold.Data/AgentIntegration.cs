using System.Text.Json.Nodes;

namespace TermFold.Data;

public static class AgentIntegration
{
    public static readonly string[] ClaudeEvents = ["SessionStart", "UserPromptSubmit", "PermissionRequest", "PreToolUse", "Notification", "Stop"];
    public static readonly string[] GeminiEvents = ["SessionStart", "BeforeAgent", "Notification", "AfterAgent", "SessionEnd"];

    public const string CodexNotifyLine = "notify = [\"termfold\", \"hook\", \"codex\"]";
    public const string CodexChainPrefix = "codex-chain";

    public static string ClaudeSettingsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");

    public static string GeminiSettingsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "settings.json");

    public static string CodexConfigPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        return Path.Combine(string.IsNullOrWhiteSpace(codexHome) ? Path.Combine(home, ".codex") : codexHome, "config.toml");
    }

    public static AgentIntegrationStatus DetectClaude(string? path = null)
    {
        path ??= ClaudeSettingsPath();
        if (!File.Exists(path)) return new("claude", "Claude Code", path, "uninstalled", "");
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            var hooks = root?["hooks"]?.AsObject();
            if (hooks is null) return new("claude", "Claude Code", path, "uninstalled", "");
            var installedEvents = 0;
            var conflict = false;
            foreach (var eventName in ClaudeEvents)
            {
                var text = hooks[eventName]?.ToJsonString() ?? "";
                if (text.Contains("termfold hook claude", StringComparison.Ordinal)) installedEvents++;
                else if (!string.IsNullOrEmpty(text)) conflict = true;
            }
            if (installedEvents == ClaudeEvents.Length) return new("claude", "Claude Code", path, "installed", "");
            if (installedEvents > 0 || conflict) return new("claude", "Claude Code", path, "conflict", "partial or conflicting hooks");
            return new("claude", "Claude Code", path, "uninstalled", "");
        }
        catch (Exception ex) { return new("claude", "Claude Code", path, "conflict", ex.Message); }
    }

    public static AgentIntegrationStatus DetectCodex(string? path = null)
    {
        path ??= CodexConfigPath();
        if (!File.Exists(path)) return new("codex", "Codex", path, "uninstalled", "");
        try
        {
            var notify = AgentHookFiles.FindNotify(File.ReadAllText(path));
            if (notify is null) return new("codex", "Codex", path, "uninstalled", "");
            return AgentHookFiles.IsOurs(notify.Values)
                ? new("codex", "Codex", path, "installed", "") : new("codex", "Codex", path, "conflict", notify.Text.Trim());
        }
        catch (Exception ex) { return new("codex", "Codex", path, "conflict", ex.Message); }
    }

    public static string FormatTomlArray(IEnumerable<string> values) =>
        "notify = [" + string.Join(", ", values.Select(v => "\"" + EscapeToml(v) + "\"")) + "]";

    private static string EscapeToml(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"")
        .Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");

    public static string BuildCodexChainLine(IReadOnlyList<string> existing) =>
        FormatTomlArray(new[] { "termfold", "hook", CodexChainPrefix, "--" }.Concat(existing));

    /// <summary>The user's own program behind a chained entry; empty when ours stands alone.</summary>
    public static IReadOnlyList<string> OriginalNotify(IReadOnlyList<string> values) =>
        values.SkipWhile(value => value != "--").Skip(1).ToArray();

    public static AgentIntegrationStatus DetectGemini(string? path = null)
    {
        path ??= GeminiSettingsPath();
        if (!File.Exists(path)) return new("gemini", "Gemini CLI", path, "uninstalled", "");
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            var hooks = root?["hooks"]?.AsObject();
            if (hooks is null) return new("gemini", "Gemini CLI", path, "uninstalled", "");
            var installedEvents = 0;
            var conflict = false;
            foreach (var eventName in GeminiEvents)
            {
                var text = hooks[eventName]?.ToJsonString() ?? "";
                if (text.Contains("termfold hook gemini", StringComparison.Ordinal)) installedEvents++;
                else if (!string.IsNullOrEmpty(text)) conflict = true;
            }
            if (installedEvents == GeminiEvents.Length) return new("gemini", "Gemini CLI", path, "installed", "");
            if (installedEvents > 0 || conflict) return new("gemini", "Gemini CLI", path, "conflict", "partial or conflicting hooks");
            return new("gemini", "Gemini CLI", path, "uninstalled", "");
        }
        catch (Exception ex) { return new("gemini", "Gemini CLI", path, "conflict", ex.Message); }
    }

    public static string PathOf(string kind) => kind switch
    {
        "codex" => CodexConfigPath(),
        "gemini" => GeminiSettingsPath(),
        _ => ClaudeSettingsPath()
    };

    public static void InstallGeminiHooks(string path, bool uninstall = false) => AgentHookFiles.Write(AgentHookFiles.Plan("gemini", path, uninstall));

    public static void InstallClaudeHooks(string path, bool uninstall = false) => AgentHookFiles.Write(AgentHookFiles.Plan("claude", path, uninstall));

    public static bool IsOnPath(string executable, string? pathOverride = null)
    {
        if (string.IsNullOrWhiteSpace(executable)) return false;
        var path = pathOverride ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [""];
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                foreach (var ext in extensions)
                {
                    var candidate = Path.Combine(directory.Trim('"'), executable + ext);
                    if (File.Exists(candidate)) return true;
                }
            }
            catch { }
        }
        return false;
    }
}

public sealed record AgentIntegrationStatus(string Kind, string Name, string Path, string State, string Detail)
{
    public bool IsInstalled => State == "installed";
    public bool IsConflict => State == "conflict";
}
