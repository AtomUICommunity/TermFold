using Avalonia.Media;
using XTerm.Common;

namespace TermFold.Desktop;

/// <summary>Pure parsers and limits for terminal appearance settings.</summary>
internal static class TerminalAppearanceSettings
{
    public const int MinScrollbackLines = 1000;
    public const int MaxScrollbackLines = 50000;
    public static readonly string[] CursorStyleIds = ["bar", "block", "underline"];

    public static int ClampScrollbackLines(int lines) => Math.Clamp(lines, MinScrollbackLines, MaxScrollbackLines);

    public static CursorStyle ParseCursorStyle(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "block" => CursorStyle.Block,
        "underline" => CursorStyle.Underline,
        _ => CursorStyle.Bar
    };

    public static string NormalizeCursorStyle(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "block" => "block",
        "underline" => "underline",
        _ => "bar"
    };

    /// <summary>Empty follows the active palette; invalid values are ignored.</summary>
    public static string NormalizeCursorColor(string? value)
    {
        var trimmed = (value ?? "").Trim();
        return System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^#[0-9A-Fa-f]{6}$")
            ? trimmed.ToUpperInvariant()
            : "";
    }

    public static Color ResolveCursorColor(string? configured, string? fallback)
    {
        var normalized = NormalizeCursorColor(configured);
        if (normalized.Length > 0) return Color.Parse(normalized);
        if (!string.IsNullOrWhiteSpace(fallback) && Color.TryParse(fallback, out var parsed)) return parsed;
        return Colors.White;
    }
}
