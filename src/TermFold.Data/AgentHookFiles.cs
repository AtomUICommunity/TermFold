using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TermFold.Data;

/// <summary>A change to an agent's own settings file. Null text means that the file does not exist.</summary>
public sealed record AgentHookChange(string Path, string? Before, string? After)
{
    public bool Changes => Before != After;
}

/// <summary>
/// Adds and removes TermFold's entry in the settings of Claude Code, Codex and Gemini CLI, for the desktop and the CLI.
/// The files belong to the user: only TermFold's own entry is touched, a file that cannot be read safely is left
/// alone, and uninstalling right after installing gives back the same bytes.
/// </summary>
public static partial class AgentHookFiles
{
    private const string BackupSuffix = ".termfold-backup";

    /// <summary>Works out the new content without writing it; this is also what a preview shows.</summary>
    public static AgentHookChange Plan(string kind, string path, bool uninstall)
    {
        path = Target(path);
        var before = File.Exists(path) ? ReadExact(path) : null;
        if (!uninstall)
        {
            return new(path, before, Install(kind, before));
        }
        if (before is null)
        {
            return new(path, null, null);
        }
        // Nobody edited the file since the installation: give back exactly what was there.
        var original = File.Exists(path + BackupSuffix) ? ReadExact(path + BackupSuffix) : null;
        return new(path, before, Install(kind, original) == before ? original : Remove(kind, before));
    }

    public static void Write(AgentHookChange change)
    {
        if (!change.Changes)
        {
            return;
        }
        var backup = change.Path + BackupSuffix;
        if (change.After is null)
        {
            File.Delete(change.Path);
            File.Delete(backup);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(change.Path)!);
        var installed = change.Before is not null && Contains(change.Before);
        if (change.Before is not null && !installed)
        {
            Replace(backup, change.Before);
        }
        Replace(change.Path, change.After);
        if (!Contains(change.After))
        {
            File.Delete(backup);
        }
    }

    private static bool Contains(string text) => text.Contains("termfold hook ", StringComparison.Ordinal)
        || FindNotify(text, strict: false) is { } notify && IsOurs(notify.Values);

    /// <summary>A linked settings file (dotfiles) is edited where it really is, so the link stays.</summary>
    private static string Target(string path)
    {
        path = Path.GetFullPath(path);
        return File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target ? target.FullName : path;
    }

    // Decoded without dropping the byte order mark, so it is written back with the rest.
    private static string ReadExact(string path) => new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(path));

    private static void Replace(string path, string text)
    {
        var temporary = path + ".termfold-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, new UTF8Encoding(false).GetBytes(text));
            if (!OperatingSystem.IsWindows() && File.Exists(path))
            {
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static string Install(string kind, string? text) => kind == "codex" ? InstallCodex(text ?? "") : EditJson(kind, text, uninstall: false);
    private static string Remove(string kind, string text) => kind == "codex" ? RemoveCodex(text) : EditJson(kind, text, uninstall: true);

    private static string EditJson(string kind, string? text, bool uninstall)
    {
        var mark = text?.StartsWith('\uFEFF') == true ? "\uFEFF" : "";
        var body = text?[mark.Length..] ?? "";
        JsonObject root;
        try { root = string.IsNullOrWhiteSpace(body) ? new JsonObject() : JsonNode.Parse(body) as JsonObject ?? throw new JsonException("not an object"); }
        catch (JsonException ex) { throw new InvalidDataException("The settings file is not valid JSON; it was left as it is.", ex); }
        if (root["hooks"] is not (null or JsonObject))
        {
            throw new InvalidDataException("\"hooks\" in the settings file has an unknown form; it was left as it is.");
        }
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        var changed = false;
        foreach (var eventName in kind == "gemini" ? AgentIntegration.GeminiEvents : AgentIntegration.ClaudeEvents)
        {
            if (hooks[eventName] is not (null or JsonArray))
            {
                throw new InvalidDataException($"The hooks of {eventName} have an unknown form; the file was left as it is.");
            }
            var groups = hooks[eventName] as JsonArray;
            var command = $"termfold hook {kind} {eventName}";
            if (!uninstall && groups?.Any(group => Commands(group).Any(hook => CommandOf(hook) == command)) == true)
            {
                continue;
            }
            foreach (var group in groups?.ToArray() ?? [])
            {
                // Remove single entries: the user may have put a hook of their own into the same group.
                var ours = Commands(group).Where(hook => IsOurs(CommandOf(hook), kind)).ToArray();
                foreach (var hook in ours)
                {
                    ((JsonArray)group!["hooks"]!).Remove(hook);
                    changed = true;
                }
                if (ours.Length > 0 && ((JsonArray)group!["hooks"]!).Count == 0)
                {
                    groups!.Remove(group);
                }
            }
            if (!uninstall)
            {
                if (groups is null)
                {
                    hooks[eventName] = groups = new JsonArray();
                }
                groups.Add((JsonNode)new JsonObject { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command }) });
                changed = true;
            }
            else if (groups is { Count: 0 })
            {
                hooks.Remove(eventName);
            }
        }
        if (!changed)
        {
            return text ?? "";
        }
        if (uninstall && hooks.Count == 0)
        {
            root.Remove("hooks");
        }
        else if (root["hooks"] is null)
        {
            root["hooks"] = hooks;
        }
        // Text in other languages stays readable instead of turning into \u escapes.
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json = json.Replace("\r\n", "\n") + "\n";
        return mark + (body.Contains("\r\n", StringComparison.Ordinal) ? json.Replace("\n", "\r\n") : json);
    }

    private static IEnumerable<JsonNode?> Commands(JsonNode? group) => group is JsonObject entry && entry["hooks"] is JsonArray hooks ? hooks : [];

    private static string? CommandOf(JsonNode? hook) =>
        hook is JsonObject entry && entry["command"] is JsonValue value && value.TryGetValue<string>(out var command) ? command : null;

    // "termfold state ..." is what older versions installed.
    private static bool IsOurs(string? command, string kind) => command is not null
        && (command.StartsWith($"termfold hook {kind}", StringComparison.Ordinal) || command.StartsWith("termfold state ", StringComparison.Ordinal));

    /// <summary>The top-level <c>notify</c> entry of a Codex config: where it stands, over how many lines, and its values.</summary>
    internal sealed record Notify(int Start, int Length, string Text, IReadOnlyList<string> Values);

    internal static bool IsOurs(IReadOnlyList<string> values) => values.Count >= 2 && values[1] == "hook"
        && Path.GetFileNameWithoutExtension(values[0]).Equals("termfold", StringComparison.OrdinalIgnoreCase);

    private static string InstallCodex(string text)
    {
        if (FindNotify(text) is { } notify)
        {
            if (IsOurs(notify.Values))
            {
                return text;
            }
            // Codex takes one program. Ours runs the user's as well.
            return Splice(text, notify, AgentIntegration.BuildCodexChainLine(notify.Values));
        }
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var table = FirstTable(text);
        var before = text[..table];
        var separator = before.Length == 0 || before.EndsWith('\n') || before == "\uFEFF" ? "" : newline;
        return before + separator + AgentIntegration.CodexNotifyLine + newline + text[table..];
    }

    private static string RemoveCodex(string text)
    {
        if (FindNotify(text) is not { } notify || !IsOurs(notify.Values))
        {
            return text;
        }
        if (AgentIntegration.OriginalNotify(notify.Values) is { Count: > 0 } original)
        {
            return Splice(text, notify, AgentIntegration.FormatTomlArray(original));
        }
        var end = notify.Start + notify.Length;
        var lineEnd = text.IndexOf('\n', end);
        // A comment the user wrote behind the entry stays.
        return string.IsNullOrWhiteSpace(lineEnd < 0 ? text[end..] : text[end..lineEnd])
            ? text[..notify.Start] + (lineEnd < 0 ? "" : text[(lineEnd + 1)..]) : text[..notify.Start] + text[end..].TrimStart(' ', '\t');
    }

    private static string Splice(string text, Notify notify, string replacement) =>
        text[..notify.Start] + replacement + text[(notify.Start + notify.Length)..];

    private static int FirstTable(string text) => TableHeader().Match(text) is { Success: true } table ? table.Index : text.Length;

    /// <summary>Finds the entry before the first [table], also one written over several lines.</summary>
    internal static Notify? FindNotify(string text, bool strict = true)
    {
        var key = NotifyKey().Match(text);
        if (!key.Success)
        {
            return null;
        }
        var start = key.Groups["entry"].Index;
        // A line that only looks like a table inside the array does not count, so compare with what comes before the key.
        if (TableHeader().Match(text) is { Success: true } table && table.Index < start)
        {
            return null;
        }
        var values = new List<string>();
        var at = key.Index + key.Length;
        if (at < text.Length && text[at] == '[' && ReadArray(text, ref at, values))
        {
            return new(start, at - start, text[start..at], values);
        }
        return strict ? throw new InvalidDataException("The notify entry in the Codex config could not be read; the file was left as it is.") : null;
    }

    private static bool ReadArray(string text, ref int at, List<string> values)
    {
        var separated = true;
        for (at++; at < text.Length;)
        {
            var c = text[at];
            if (char.IsWhiteSpace(c))
            {
                at++;
            }
            else if (c == '#')
            {
                at = text.IndexOf('\n', at) is var end and >= 0 ? end : text.Length;
            }
            else if (c == ',' && !separated)
            {
                separated = true;
                at++;
            }
            else if (c == ']')
            {
                at++;
                return true;
            }
            else if (c is '"' or '\'' && separated && ReadString(text, ref at) is { } value)
            {
                values.Add(value);
                separated = false;
            }
            else
            {
                return false;
            }
        }
        return false;
    }

    private static string? ReadString(string text, ref int at)
    {
        var quote = text[at++];
        var value = new StringBuilder();
        while (at < text.Length && text[at] is not ('\n' or '\r'))
        {
            var c = text[at++];
            if (c == quote)
            {
                // Three quotes in a row start a multi-line string, which a program name never needs.
                return value.Length == 0 && at < text.Length && text[at] == quote ? null : value.ToString();
            }
            if (c != '\\' || quote == '\'')
            {
                value.Append(c);
                continue;
            }
            if (at >= text.Length)
            {
                return null;
            }
            c = text[at++];
            if (c is 'u' or 'U')
            {
                var digits = c == 'u' ? 4 : 8;
                if (at + digits > text.Length || !int.TryParse(text.AsSpan(at, digits), System.Globalization.NumberStyles.HexNumber, null, out var code)
                    || !Rune.IsValid(code))
                {
                    return null;
                }
                value.Append(new Rune(code).ToString());
                at += digits;
                continue;
            }
            var plain = c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', '"' => '"', '\\' => '\\', _ => '\0' };
            if (plain == '\0')
            {
                return null;
            }
            value.Append(plain);
        }
        return null;
    }

    [GeneratedRegex(@"^\uFEFF?[ \t]*(?<entry>notify[ \t]*=[ \t]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NotifyKey();

    [GeneratedRegex(@"^[ \t]*\[", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex TableHeader();
}
