using System.Text;
using System.Text.RegularExpressions;

namespace TermFold.SessionHost;

/// <summary>
/// Output kept from before a restart, made ready to replay above the new shell. No PTY or host state, so the unit
/// tests compile this file on its own.
/// </summary>
internal static class ReplaySeed
{
    public const string RestoreMarker = "──── ↻";
    private static readonly byte[] RestoreMarkerBytes = Encoding.UTF8.GetBytes(RestoreMarker);
    private static readonly byte[] ModeReset = Encoding.UTF8.GetBytes("\u001b[0m\u001b[?1049l");
    private static readonly Regex Escapes = new(@"\u001b(\[[0-?]*[ -/]*[@-~]|\][^\u0007\u001b]*(\u0007|\u001b\\)?|[@-Z\\-_])", RegexOptions.Compiled);

    /// <summary>
    /// The saved output, then a dated marker. The cut may fall inside a line or an escape sequence, so the saved text
    /// starts at its first full line, and modes a full-screen program left on (alternate screen, mouse reporting,
    /// hidden cursor) are reset after it. The new shell's console host assumes a blank screen with the cursor at the
    /// top left and draws there, so everything is then scrolled into the scrollback (from the bottom row, one
    /// newline per row) and the cursor goes home; otherwise the new prompt is drawn over the old lines.
    /// </summary>
    public static byte[] Build(ReadOnlySpan<byte> previous, int replayLimit, int rows, DateTime now)
    {
        var span = WithoutIdleRestore(previous);
        var marker = Encoding.UTF8.GetBytes(
            "\u001b[0m\u001b[r\u001b[?1049l\u001b[?25h\u001b[?1000l\u001b[?1002l\u001b[?1003l\u001b[?1006l\u001b[?2004l"
            // Keyboard encodings an agent asked for (Kitty flags, modifyOtherKeys): the shell that follows cannot read them.
            + "\u001b[=0;1u\u001b[<99u\u001b[>4m\r\n"
            + $"\u001b[2m{RestoreMarker} {now:yyyy-MM-dd HH:mm} ────\u001b[0m\u001b[9999;1H"
            + new string('\n', Math.Clamp(rows, 1, 500)) + "\u001b[2J\u001b[H");
        var budget = Math.Max(0, replayLimit / 2 - marker.Length);
        if (span.Length > budget) span = FromFirstFullLine(span[^budget..]);
        var seed = new byte[span.Length + marker.Length];
        span.CopyTo(seed);
        marker.CopyTo(seed.AsSpan(span.Length));
        return seed;
    }

    /// <summary>Drops the partial line a cut left at the start (it may hold half an escape sequence).</summary>
    public static ReadOnlySpan<byte> FromFirstFullLine(ReadOnlySpan<byte> data)
    {
        var newline = data.IndexOf((byte)'\n');
        return newline >= 0 && newline < data.Length - 1 ? data[(newline + 1)..] : data;
    }

    /// <summary>
    /// Drops the last restore when nothing happened after it: no command ran and at most one line (the prompt) was
    /// drawn. Each restart would otherwise stack another marker and empty prompt above the next one.
    /// </summary>
    public static ReadOnlySpan<byte> WithoutIdleRestore(ReadOnlySpan<byte> data)
    {
        while (true)
        {
            var at = data.LastIndexOf(RestoreMarkerBytes);
            if (at < 0) return data;
            var lineEnd = data[at..].IndexOf((byte)'\n');
            var after = lineEnd < 0 ? [] : data[(at + lineEnd + 1)..];
            if (after.IndexOf("\u001b]133;C"u8) >= 0) return data;
            var text = Escapes.Replace(Encoding.UTF8.GetString(after), "");
            if (text.Split('\n').Count(line => line.Trim().Length > 0) > 1) return data;
            // Back to the reset sequence that opens the marker.
            var start = data[..at].LastIndexOf(ModeReset);
            data = data[..(start >= 0 ? start : at)];
        }
    }
}
