namespace TermFold.Desktop;

/// <summary>
/// Shortens a directory for a narrow label while keeping its last folder whole: the last folder says which
/// directory it is, the middle of the path rarely does. A text trimmer cuts the end, exactly the part to keep.
/// </summary>
internal static class PathDisplay
{
    private const string Ellipsis = "…";

    public static string Compact(string? path, int maxWidth) =>
        Compact(path, maxWidth, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <param name="maxWidth">In columns: a CJK character counts two, as it is drawn about twice as wide.</param>
    internal static string Compact(string? path, int maxWidth, string? home)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }
        var text = path.Trim();
        var separator = text.Contains('\\') ? '\\' : '/';
        // A root ("D:\", "/") stays as it is; any other trailing separator is noise.
        if (text.Length > 1 && !(text.Length == 3 && text[1] == ':'))
        {
            text = text.TrimEnd('\\', '/');
        }
        if (text.Length == 0)
        {
            return path.Trim();
        }
        text = ReplaceHome(text, home, separator);
        if (Width(text) <= maxWidth)
        {
            return text;
        }

        var parts = text.Split(separator);
        // The head is the drive ("D:"), "~", "" for a Unix root, or \\server\share for a UNC path.
        var headCount = parts.Length > 4 && parts[0].Length == 0 && parts[1].Length == 0 ? 4 : 1;
        var head = string.Join(separator, parts[..headCount]);
        var last = parts[^1];
        if (parts.Length - headCount >= 2)
        {
            var withParent = head + separator + Ellipsis + separator + parts[^2] + separator + last;
            if (parts.Length - headCount == 2)
            {
                withParent = head + separator + parts[^2] + separator + last;
            }
            if (Width(withParent) <= maxWidth)
            {
                return withParent;
            }
        }
        if (parts.Length > headCount)
        {
            var withHead = head + separator + Ellipsis + separator + last;
            if (parts.Length - headCount == 1)
            {
                withHead = head + separator + last;
            }
            if (Width(withHead) <= maxWidth)
            {
                return withHead;
            }
        }
        // The last folder alone is too wide: keep its end, which is where names usually differ.
        return Ellipsis + TakeEnd(last, Math.Max(1, maxWidth - 1));
    }

    private static string ReplaceHome(string text, string? home, char separator)
    {
        if (string.IsNullOrEmpty(home) || separator != Path.DirectorySeparatorChar)
        {
            return text;
        }
        // The home folder itself keeps its name: "~" alone would hide the folder this is.
        home = home.TrimEnd('\\', '/');
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return text.StartsWith(home + separator, comparison) ? "~" + text[home.Length..] : text;
    }

    internal static int Width(string text)
    {
        var width = 0;
        foreach (var c in text)
        {
            width += IsWide(c) ? 2 : 1;
        }
        return width;
    }

    private static string TakeEnd(string text, int maxWidth)
    {
        var width = 0;
        var start = text.Length;
        while (start > 0)
        {
            var next = width + (IsWide(text[start - 1]) ? 2 : 1);
            if (next > maxWidth)
            {
                break;
            }
            width = next;
            start--;
        }
        return text[start..];
    }

    private static bool IsWide(char c) =>
        c is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\uA4CF' or >= '\uAC00' and <= '\uD7A3'
            or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE4F' or >= '\uFF00' and <= '\uFF60' or >= '\uFFE0' and <= '\uFFE6';
}
