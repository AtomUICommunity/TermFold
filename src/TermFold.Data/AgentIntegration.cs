using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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
            var line = FindNotifyLine(File.ReadAllLines(path));
            if (line is null) return new("codex", "Codex", path, "uninstalled", "");
            if (line.Contains("termfold", StringComparison.OrdinalIgnoreCase))
                return new("codex", "Codex", path, "installed", "");
            return new("codex", "Codex", path, "conflict", line.Trim());
        }
        catch (Exception ex) { return new("codex", "Codex", path, "conflict", ex.Message); }
    }

    public static string? FindNotifyLine(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith('[')) break;
            if (Regex.IsMatch(line, @"^\s*notify\s*=")) return line;
        }
        return null;
    }

    public static int FindNotifyLineIndex(IReadOnlyList<string> lines, int topLevel)
    {
        for (var i = 0; i < topLevel && i < lines.Count; i++)
            if (Regex.IsMatch(lines[i], @"^\s*notify\s*=")) return i;
        return -1;
    }

    public static string EscapeToml(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    public static string FormatTomlArray(IEnumerable<string> values) =>
        "notify = [" + string.Join(", ", values.Select(v => "\"" + EscapeToml(v) + "\"")) + "]";

    public static IReadOnlyList<string> ParseTomlStringArray(string line)
    {
        var result = new List<string>();
        foreach (Match match in Regex.Matches(line, @"""((?:\\.|[^""\\])*)"""))
        {
            var raw = match.Groups[1].Value;
            var text = new StringBuilder(raw.Length);
            for (var i = 0; i < raw.Length; i++)
            {
                if (raw[i] == '\\' && i + 1 < raw.Length)
                {
                    i++;
                    text.Append(raw[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => raw[i] });
                }
                else text.Append(raw[i]);
            }
            result.Add(text.ToString());
        }
        return result;
    }

    public static string BuildCodexChainLine(IReadOnlyList<string> existing) =>
        FormatTomlArray(new[] { "termfold", "hook", CodexChainPrefix, "--" }.Concat(existing));

    public static IReadOnlyList<string>? UnwrapCodexChain(string line)
    {
        var values = ParseTomlStringArray(line);
        var marker = values.ToList().IndexOf("--");
        if (marker < 0 || marker + 1 >= values.Count) return null;
        if (!values.Take(marker).Any(v => v.Contains("termfold", StringComparison.OrdinalIgnoreCase))) return null;
        return values.Skip(marker + 1).ToArray();
    }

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

    public static void InstallGeminiHooks(string path, bool uninstall = false) =>
        InstallJsonHooks(path, GeminiEvents, "gemini", uninstall);

    public static void InstallClaudeHooks(string path, bool uninstall = false) =>
        InstallJsonHooks(path, ClaudeEvents, "claude", uninstall);

    private static void InstallJsonHooks(string path, IReadOnlyList<string> events, string agentKind, bool uninstall)
    {
        var root = File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? new JsonObject()
            : new JsonObject();
        var hooks = root["hooks"]?.AsObject() ?? new JsonObject();
        if (!uninstall) root["hooks"] = hooks;
        var marker = $"termfold hook {agentKind}";
        foreach (var eventName in events)
        {
            var arr = hooks[eventName]?.AsArray() ?? new JsonArray();
            for (var i = arr.Count - 1; i >= 0; i--)
            {
                var text = arr[i]?.ToJsonString() ?? "";
                if (text.Contains(marker, StringComparison.Ordinal) || text.Contains("termfold state", StringComparison.Ordinal))
                    arr.RemoveAt(i);
            }
            if (!uninstall)
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "command", ["command"] = $"{marker} {eventName}"
                    })
                });
                hooks[eventName] = arr;
            }
            else if (arr.Count == 0) hooks.Remove(eventName);
        }
        if (uninstall && hooks.Count == 0) root.Remove("hooks");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
    }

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
