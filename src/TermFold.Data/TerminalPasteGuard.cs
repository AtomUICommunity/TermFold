using System.Text.RegularExpressions;

namespace TermFold.Data;

/// <summary>Decides when a paste deserves a confirmation and builds its short preview.</summary>
public static class TerminalPasteGuard
{
    private static readonly Regex DangerousPrefix = new(
        @"(?im)^\s*(?:rm\s+-[a-z]*r[a-z]*f|rm\s+-[a-z]*f[a-z]*r|sudo\b|git\s+push\b[^\r\n]*(?:--force(?:-with-lease)?\b|\s-f(?:\s|$))|git\s+reset\s+--hard\b|drop\s+(?:table|database)\b|truncate\s+table\b|remove-item\b[^\r\n]*-recurse|del\s+/[sqf]|format\s+[a-z]:|format-volume\b|clear-disk\b|dd\s+if=|shutdown\b|mkfs\b|:\(\)\s*\{)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsDangerous(string? text) =>
        !string.IsNullOrEmpty(text) && DangerousPrefix.IsMatch(text);

    public static bool NeedsConfirmation(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        if (text.Contains('\n') || text.Contains('\r')) return true;
        return IsDangerous(text);
    }

    /// <summary>
    /// Text that can be typed into a shell without running: line breaks and other control characters become spaces,
    /// because some of them (Ctrl+O in bash, for one) accept the line just like Enter.
    /// </summary>
    public static string ToSingleLine(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return string.Concat(text.Replace("\r\n", "\n").Select(c => char.IsControl(c) ? ' ' : c)).Trim();
    }

    public static IReadOnlyList<string> PreviewLines(string? text, int maxLines = 10)
    {
        if (string.IsNullOrEmpty(text) || maxLines <= 0) return [];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return lines.Take(maxLines).ToArray();
    }

    public static int LineCount(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var count = 1;
        foreach (var c in normalized) if (c == '\n') count++;
        return count;
    }
}
