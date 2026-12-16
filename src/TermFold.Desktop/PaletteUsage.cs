namespace TermFold.Desktop;

/// <summary>
/// How often and how recently each command palette entry was run, so the palette can list what the user
/// actually reaches for first. Keyed by a stable id (a localization key, a shortcut id, a session id), never
/// by the visible title, so switching the UI language keeps the history.
/// </summary>
/// <remarks>
/// A plain tab-separated file rather than JSON: three columns need no serializer, and a damaged line is
/// skipped instead of losing the whole history.
/// </remarks>
internal sealed class PaletteUsage
{
    private const int MaxEntries = 500;
    private static readonly TimeSpan HalfLife = TimeSpan.FromDays(7);
    private readonly string _path;
    private readonly Dictionary<string, (int Count, DateTimeOffset LastUsed)> _entries = new(StringComparer.Ordinal);

    public PaletteUsage(string path)
    {
        _path = path;
        try
        {
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path))
            {
                var parts = line.Split('\t');
                if (parts.Length == 3 && int.TryParse(parts[1], out var count) && long.TryParse(parts[2], out var ticks))
                    _entries[parts[0]] = (count, new DateTimeOffset(ticks, TimeSpan.Zero));
            }
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "palette usage could not be read"); }
    }

    /// <summary>
    /// Frecency: each use counts for less as it ages, halving every week, so a command used daily
    /// last month gives way to one used a few times this week.
    /// </summary>
    public double Score(string key, DateTimeOffset now)
    {
        if (!_entries.TryGetValue(key, out var entry)) return 0;
        var age = Math.Max(0, (now - entry.LastUsed).TotalDays);
        return entry.Count * Math.Pow(0.5, age / HalfLife.TotalDays);
    }

    public void Record(string key)
    {
        var now = DateTimeOffset.UtcNow;
        _entries[key] = (_entries.TryGetValue(key, out var e) ? e.Count + 1 : 1, now);
        if (_entries.Count > MaxEntries)
            foreach (var stale in _entries.OrderBy(x => Score(x.Key, now)).Take(_entries.Count - MaxEntries).Select(x => x.Key).ToList())
                _entries.Remove(stale);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllLines(temp, _entries.Select(x => $"{x.Key.Replace('\t', ' ')}\t{x.Value.Count}\t{x.Value.LastUsed.UtcTicks}"));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "palette usage could not be saved"); }
    }

    /// <summary>
    /// How well <paramref name="title"/> matches <paramref name="query"/>: 4 prefix, 3 word start,
    /// 2 substring, 1 fuzzy (every query character in order), 0 no match.
    /// </summary>
    public static int Match(string title, string query)
    {
        if (query.Length == 0) return 1;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 4;
        var index = title.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index > 0 && !char.IsLetterOrDigit(title[index - 1])) return 3;
        if (index > 0) return 2;
        var at = 0;
        foreach (var c in query)
        {
            if (char.IsWhiteSpace(c)) continue;
            at = title.IndexOf(c.ToString(), at, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            at++;
        }
        return 1;
    }
}
