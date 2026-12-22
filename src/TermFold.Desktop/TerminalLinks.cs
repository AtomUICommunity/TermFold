using System.Text.RegularExpressions;

namespace TermFold.Desktop;

/// <summary>What following a terminal link does.</summary>
internal enum LinkAction { Browse, OpenFolder, OpenFile, Reveal, Missing, Blocked }

/// <summary>
/// Decides what a link printed in a terminal may do. Any program output can print one, with a label that
/// says something else, so following a link must never run anything: only document types open in their
/// default app, every other file is just shown in the file manager.
/// </summary>
internal static partial class TerminalLinks
{
    // Types whose default action only displays the file. Scripts stay out even where they are plain text:
    // on Windows .js runs in Script Host, .py in Python, .jsx in Adobe apps; .xaml and project files load code.
    private static readonly HashSet<string> OpenableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".log", ".rst", ".adoc", ".csv", ".tsv", ".pdf", ".html", ".htm",
        ".json", ".jsonc", ".json5", ".jsonl", ".yaml", ".yml", ".toml", ".xml", ".ini", ".cfg", ".conf", ".properties",
        ".diff", ".patch", ".sql", ".proto", ".graphql", ".css", ".scss", ".less",
        ".cs", ".java", ".kt", ".go", ".rs", ".swift", ".dart", ".c", ".h", ".cc", ".cpp", ".hpp",
        ".ts", ".tsx", ".vue", ".razor", ".axaml",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico", ".svg", ".tif", ".tiff"
    };

    // foo.cs:12  foo.cs:12:5  foo.cs:12-20  foo.cs(12)  foo.cs#L12-L20
    [GeneratedRegex(@"(?::\d+(?:[-:]\d+)*|\(\d+\)?|#L\d+(?:-L?\d+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex PositionSuffix { get; }

    internal static LinkAction Classify(string? url, out string target)
    {
        target = url?.Trim() ?? "";
        if (MainWindow.IsSafeExternalUrl(url, out var web))
        {
            target = web!.AbsoluteUri;
            return LinkAction.Browse;
        }
        if (LocalPath(url) is not { } path) return LinkAction.Blocked;
        target = path;
        if (Existing(path) is not { } existing) return LinkAction.Missing;
        target = existing;
        var extension = Path.GetExtension(existing);
        // A macOS bundle (Foo.app) is a folder that "open" would launch.
        if (Directory.Exists(existing))
            return OperatingSystem.IsMacOS() && extension.Length > 0 ? LinkAction.Reveal : LinkAction.OpenFolder;
        return OpenableExtensions.Contains(extension) ? LinkAction.OpenFile : LinkAction.Reveal;
    }

    /// <summary>The path in a local file: URI, or null for other schemes, network shares and odd names.</summary>
    internal static string? LocalPath(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || !uri.IsFile || uri.IsUnc) return null;
        return Normalize(uri.LocalPath);
    }

    /// <summary>
    /// Turns path text found on screen into a file: URI when it names something that exists. Runs while the
    /// pointer moves, so drives that may be slow or offline are not touched.
    /// </summary>
    internal static string? ResolveText(string text, IEnumerable<string?> baseDirectories)
    {
        if (text.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return LocalPath(text) is { } declared && IsLocalDrive(declared) && Existing(declared) is { } found
                ? ToUri(found) : null;

        // A bare word is too weak a hint ("bin", "README"); a separator or a line number makes it a reference.
        if (!text.Any(char.IsLetterOrDigit)) return null;
        if (!text.Contains('/') && !text.Contains('\\') && !PositionSuffix.IsMatch(text)) return null;

        if (text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
            text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text[2..]);
        IEnumerable<string> candidates;
        if (Path.IsPathFullyQualified(text)) candidates = [text];
        // "/help" and "\x" are rooted on the current drive of this process, which means nothing here.
        else if (Path.IsPathRooted(text)) return null;
        else candidates = baseDirectories.Where(d => !string.IsNullOrWhiteSpace(d) && Path.IsPathFullyQualified(d))
            .Select(d => Path.Combine(d!, text));

        foreach (var candidate in candidates)
            if (Normalize(candidate) is { } path && IsLocalDrive(path) && Existing(path) is { } existing)
                return ToUri(existing);
        return null;
    }

    /// <summary>What the hover bar shows: the real path rather than its percent-encoded URI.</summary>
    internal static string Display(string url) => LocalPath(url) ?? url;

    // new Uri(path) leaves a "%20" that is really in the file name alone, and it would come back as a blank.
    internal static string ToUri(string path) => "file:///" + string.Join('/',
        (OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path.TrimStart('/')).Split('/')
        .Select((part, i) => i == 0 && OperatingSystem.IsWindows() ? part : Uri.EscapeDataString(part)));

    private static string? Existing(string path)
    {
        if (Path.Exists(path)) return path;
        var suffix = PositionSuffix.Match(path);
        if (!suffix.Success) return null;
        var bare = path[..suffix.Index];
        return File.Exists(bare) ? bare : null;
    }

    private static string? Normalize(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return null;
            var full = Path.GetFullPath(path);
            if (!OperatingSystem.IsWindows()) return full;
            // Shares and device paths: merely probing \\server\x sends the user's credentials to it.
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            // "a.txt:stream" names an alternate data stream. A line number has the same shape and is allowed.
            var name = PositionSuffix.Replace(full, "");
            return name.IndexOf(':', 2) >= 0 ? null : full;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static bool IsLocalDrive(string path)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try { return new DriveInfo(path[..1]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram; }
        catch (ArgumentException) { return false; }
    }
}
