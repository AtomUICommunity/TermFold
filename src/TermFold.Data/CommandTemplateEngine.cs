using System.Text.RegularExpressions;

namespace TermFold.Data;

public sealed record TemplateInputPlaceholder(string Token, string Prompt, string DefaultValue);

public static class CommandTemplateEngine
{
    private static readonly Regex InputPattern = new(@"\{\{input:([^}|]*)(?:\|([^}]*))?\}\}", RegexOptions.CultureInvariant);

    private static readonly Regex SensitivePattern = new(
        @"(?i)(?:password|passwd|token|secret|api[_-]?key|access[_-]?key|authorization|bearer\s+[a-z0-9])",
        RegexOptions.CultureInvariant);

    public static string Expand(string? raw, string projectDirectory, string cwd, string sessionId, string sessionName,
        string branch, string clipboard, string selection) => (raw ?? "")
        .Replace("{project_dir}", projectDirectory, StringComparison.Ordinal)
        .Replace("{cwd}", cwd, StringComparison.Ordinal)
        .Replace("{session_id}", sessionId, StringComparison.Ordinal)
        .Replace("{session_name}", sessionName, StringComparison.Ordinal)
        .Replace("{branch}", branch, StringComparison.Ordinal)
        .Replace("{clipboard}", clipboard, StringComparison.Ordinal)
        .Replace("{selection}", selection, StringComparison.Ordinal);

    public static IReadOnlyList<TemplateInputPlaceholder> FindInputs(string? raw)
    {
        var result = new List<TemplateInputPlaceholder>();
        if (string.IsNullOrEmpty(raw)) return result;
        foreach (Match match in InputPattern.Matches(raw))
            result.Add(new TemplateInputPlaceholder(match.Value, match.Groups[1].Value.Trim(), match.Groups[2].Value));
        return result;
    }

    public static string SubstituteInputs(string raw, IReadOnlyList<string> values)
    {
        var index = 0;
        return InputPattern.Replace(raw, match => index < values.Count ? values[index++] : match.Value);
    }

    public static bool IsSensitiveCommand(string? command) =>
        !string.IsNullOrWhiteSpace(command) && SensitivePattern.IsMatch(command);

    public static string HistoryId(string command)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(command.Trim()));
        return Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }
}
