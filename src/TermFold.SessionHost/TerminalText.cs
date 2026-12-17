using System.Text;
using System.Text.RegularExpressions;

namespace TermFold.SessionHost;

/// <summary>
/// Turns raw terminal output into plain text lines: escape sequences removed, carriage-return overwrites and
/// backspaces applied. It is a reading aid for <c>termfold read</c> and for spotting messages in the output,
/// not a terminal emulator: full-screen programs that move the cursor around come out as their drawn lines.
/// </summary>
internal static class TerminalText
{
    private enum Mode { Text, Escape, Csi, Osc, OscEscape, String, StringEscape }

    /// <summary>The last <paramref name="lines"/> lines of <paramref name="data"/>, trailing blank lines dropped.</summary>
    public static IReadOnlyList<string> Tail(ReadOnlySpan<byte> data, int lines)
    {
        lines = Math.Clamp(lines, 1, 10_000);
        var all = ToLines(Encoding.UTF8.GetString(data));
        var end = all.Count;
        while (end > 0 && string.IsNullOrWhiteSpace(all[end - 1])) end--;
        var start = Math.Max(0, end - lines);
        return all.GetRange(start, end - start);
    }

    public static List<string> ToLines(string text)
    {
        var result = new List<string>();
        var line = new StringBuilder();
        var mode = Mode.Text;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (mode)
            {
                case Mode.Text:
                    if (c == '\x1b') mode = Mode.Escape;
                    else if (c == '\n') { result.Add(line.ToString().TrimEnd()); line.Clear(); }
                    else if (c == '\r')
                    {
                        // CR LF ends the line; a lone CR starts it over (progress bars, spinners).
                        if (i + 1 < text.Length && text[i + 1] == '\n') continue;
                        line.Clear();
                    }
                    else if (c == '\b') { if (line.Length > 0) line.Length--; }
                    else if (c == '\t') line.Append(' ', 4 - line.Length % 4);
                    else if (!char.IsControl(c)) line.Append(c);
                    break;
                case Mode.Escape:
                    mode = c switch
                    {
                        '[' => Mode.Csi,
                        ']' => Mode.Osc,
                        'P' or 'X' or '^' or '_' => Mode.String,
                        _ => Mode.Text
                    };
                    break;
                case Mode.Csi:
                    if (c is >= '@' and <= '~')
                    {
                        // Erase-line and cursor-position sequences mark a redrawn line: start it over.
                        if (c == 'K' && line.Length > 0 && text[i - 1] == '2') line.Clear();
                        else if (c is 'H' or 'f' or 'J' && line.Length > 0) { result.Add(line.ToString().TrimEnd()); line.Clear(); }
                        mode = Mode.Text;
                    }
                    break;
                case Mode.Osc:
                    if (c == '\a') mode = Mode.Text;
                    else if (c == '\x1b') mode = Mode.OscEscape;
                    break;
                case Mode.OscEscape:
                    mode = c == '\\' ? Mode.Text : Mode.Osc;
                    break;
                case Mode.String:
                    if (c == '\x1b') mode = Mode.StringEscape;
                    break;
                case Mode.StringEscape:
                    mode = c == '\\' ? Mode.Text : Mode.String;
                    break;
            }
        }
        if (line.Length > 0) result.Add(line.ToString().TrimEnd());
        return result;
    }

    /// <summary>Cheap pre-check: only output that says "limit" or "quota" is worth the regular expression.</summary>
    public static bool MayMentionLimit(ReadOnlySpan<byte> chunk) => chunk.IndexOf("imit"u8) >= 0 || chunk.IndexOf("uota"u8) >= 0;

    private static readonly Regex Escapes = new(@"\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)?|\x1b[@-Z\\-_]",
        RegexOptions.CultureInvariant);

    // Claude Code: "5-hour limit reached ∙ resets 3pm", "Claude usage limit reached. Your limit will reset at 3pm".
    // Codex: "You've hit your usage limit ... Try again in 2 hours 3 minutes." Other agents word it similarly.
    private static readonly Regex Limit = new(
        @"(?i)(?:usage limit|limit reached|hit your (?:usage )?limit|rate limit(?:ed)?|quota exceeded)[^\r\n]{0,160}?(?:resets?|reset at|try again|available again)\s*(?:at|in|on)?\s*(?<when>[^\r\n.·∙|│(\[]{1,48})",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>
    /// Finds an agent's usage-limit message in a chunk of output and returns when it lifts ("3pm",
    /// "2 hours 3 minutes"), or null. Cheap when there is no "limit" in the chunk.
    /// </summary>
    public static string? FindUsageLimit(ReadOnlySpan<byte> chunk)
    {
        if (!MayMentionLimit(chunk)) return null;
        var text = Escapes.Replace(Encoding.UTF8.GetString(chunk), "");
        try
        {
            var match = Limit.Match(text);
            if (!match.Success) return null;
            var when = match.Groups["when"].Value.Trim().TrimEnd(',', ';', ')').Trim();
            return when.Length == 0 ? null : when;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }
}
