using System.Reflection;
using System.Text.RegularExpressions;

namespace TermFold.Desktop;

internal sealed record ChangelogEntry(string Version, string? Date, IReadOnlyList<string> Items);

/// <summary>
/// Release notes shipped inside the app (CHANGELOG*.md at the repository root, embedded as resources), so the
/// About page works offline and where GitHub is unreachable.
/// </summary>
internal static partial class Changelog
{
    [GeneratedRegex(@"^##\s+\[?v?(?<version>[0-9][^\]\s]*)\]?(\s+-\s+(?<date>\S+))?\s*$")]
    private static partial Regex Heading();

    public static IReadOnlyList<ChangelogEntry> Parse(string markdown)
    {
        var entries = new List<ChangelogEntry>();
        string? version = null, date = null;
        var items = new List<string>();
        void Flush() { if (version is not null) entries.Add(new(version, date, items.ToArray())); items.Clear(); }
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (Heading().Match(line) is { Success: true } m)
            {
                Flush();
                version = m.Groups["version"].Value;
                date = m.Groups["date"].Success ? m.Groups["date"].Value : null;
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal)) { Flush(); version = null; }
            else if (version is not null && line.TrimStart().StartsWith("- ", StringComparison.Ordinal))
                items.Add(line.TrimStart()[2..].Trim());
            else if (version is not null && items.Count > 0 && line.StartsWith("  ", StringComparison.Ordinal) && line.Trim().Length > 0)
                items[^1] += " " + line.Trim();
        }
        Flush();
        return entries;
    }

    /// <summary>The notes in <paramref name="language"/> (zh-CN, zh-TW, en-US), falling back to English.</summary>
    public static IReadOnlyList<ChangelogEntry> Load(string language)
    {
        var name = language switch { "zh-CN" => "CHANGELOG.zh-CN.md", "zh-TW" => "CHANGELOG.zh-TW.md", _ => "CHANGELOG.md" };
        return Read(name) is { } text ? Parse(text) : Read("CHANGELOG.md") is { } en ? Parse(en) : [];
    }

    private static string? Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("TermFold." + name);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
