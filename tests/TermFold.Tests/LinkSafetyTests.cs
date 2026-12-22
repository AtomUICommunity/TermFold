using Iciclecreek.Terminal;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class LinkSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "termfold-link-test-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    private string? Resolve(string text) =>
        TerminalLinks.ResolveText(text, [_root]) is { } uri ? TerminalLinks.LocalPath(uri) : null;

    [Theory]
    [InlineData("report.md", "OpenFile")]
    [InlineData("Program.CS", "OpenFile")]
    [InlineData("shot.png", "OpenFile")]
    [InlineData("tool.exe", "Reveal")]
    [InlineData("run.bat", "Reveal")]
    [InlineData("run.ps1", "Reveal")]
    [InlineData("a.js", "Reveal")]
    [InlineData("a.py", "Reveal")]
    [InlineData("a.lnk", "Reveal")]
    [InlineData("a.url", "Reveal")]
    [InlineData("a.hta", "Reveal")]
    [InlineData("readme.md.exe", "Reveal")]
    [InlineData("LICENSE", "Reveal")]
    public void Only_document_types_open_and_everything_else_is_shown_in_the_file_manager(string name, string expected)
    {
        var file = Touch(name);
        Assert.Equal(expected, TerminalLinks.Classify(TerminalLinks.ToUri(file), out var target).ToString());
        Assert.Equal(file, target);
    }

    [Fact]
    public void Folders_open_and_web_links_browse()
    {
        Assert.Equal(LinkAction.OpenFolder, TerminalLinks.Classify(TerminalLinks.ToUri(_root), out _));
        Assert.Equal(LinkAction.Browse, TerminalLinks.Classify("https://github.com/AtomUICommunity/TermFold", out _));
        Assert.False(MainWindow.IsSafeExternalUrl(TerminalLinks.ToUri(_root), out _));
    }

    [Theory]
    [InlineData("file://server/share/a.md")]
    [InlineData("file://localhost/C:/a.md")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:display")]
    [InlineData("vscode://file/C:/a.md")]
    [InlineData("relative/a.md")]
    [InlineData("")]
    [InlineData(null)]
    public void Shares_and_other_schemes_are_blocked(string? url) =>
        Assert.Equal(LinkAction.Blocked, TerminalLinks.Classify(url, out _));

    [Fact]
    public void Missing_files_are_reported_and_alternate_streams_are_blocked()
    {
        var file = Touch("a.md");
        Assert.Equal(LinkAction.Missing, TerminalLinks.Classify(TerminalLinks.ToUri(file) + "x", out _));
        if (OperatingSystem.IsWindows())
            Assert.Equal(LinkAction.Blocked, TerminalLinks.Classify("file:///" + file.Replace('\\', '/') + ":evil.md", out _));
    }

    [Theory]
    [InlineData("#L10-L20")]
    [InlineData("#L3")]
    [InlineData(":12")]
    public void Declared_links_may_carry_a_line(string suffix)
    {
        var file = Touch("src", "a b.cs");
        Assert.Equal(LinkAction.OpenFile, TerminalLinks.Classify(TerminalLinks.ToUri(file) + suffix, out var target));
        Assert.Equal(file, target);
    }

    [Theory]
    [InlineData("a%20b.md")]
    [InlineData("a#b.md")]
    [InlineData("协同 工作区.md")]
    public void Uris_round_trip_awkward_names(string name)
    {
        var file = Touch(name);
        Assert.Equal(file, TerminalLinks.LocalPath(TerminalLinks.ToUri(file)));
    }

    [Fact]
    public void Path_text_resolves_only_when_the_file_exists()
    {
        var file = Touch("src", "a.cs");
        foreach (var text in new[] { "src/a.cs", "./src/a.cs", "src/a.cs:12", "src/a.cs:12:5", "src/a.cs:291-329", "src/a.cs(12", "src/a.cs#L3-L9", file, file + ":7" })
            Assert.Equal(file, Resolve(text));
        foreach (var text in new[] { "src/b.cs", "and/or", "/help", "/", "..", "a.cs", "src", "//server/share", @"\\server\share\a.cs", "file://server/a.cs" })
            Assert.Null(Resolve(text));
        Assert.Null(TerminalLinks.ResolveText("src/a.cs", [null, "", "not-absolute"]));
    }

    // One string per buffer line; every character is one cell.
    private string? Scan(string[] lines, int line, int col, int cols, out int segments)
    {
        PathLinkScanner.Row? RowAt(int i) => i < 0 || i >= lines.Length ? null
            : new PathLinkScanner.Row(i, i, lines[i].PadRight(cols), Enumerable.Range(0, cols).Select(c => (i, c)).ToList());
        var found = PathLinkScanner.Find(RowAt(line)!, col, cols, RowAt, Resolve);
        segments = found?.Segments.Count ?? 0;
        return found?.Target;
    }

    [Theory]
    [InlineData("位置：src/a.cs:12、src/b.cs", 6)]
    [InlineData("(see src/a.cs).", 8)]
    [InlineData("**src/a.cs:1-2**：", 5)]
    [InlineData("read @src/a.cs, then", 9)]
    [InlineData("--file=src/a.cs", 9)]
    [InlineData("│ src/a.cs │", 4)]
    public void Scanner_picks_the_path_out_of_prose(string line, int col) =>
        Assert.Equal(Touch("src", "a.cs"), Scan([line], 0, col, 60, out _));

    [Fact]
    public void Scanner_finds_a_drive_path_right_after_text_and_ignores_the_text()
    {
        var file = Touch("a.cs");
        if (!OperatingSystem.IsWindows()) return;
        var line = "見" + file + "時";
        Assert.Null(Scan([line], 0, 0, 300, out _));
        Assert.Equal(file, Scan(["（" + file + "）時"], 0, 5, 300, out _));
    }

    [Fact]
    public void Scanner_joins_a_path_broken_over_rows_from_either_half()
    {
        var file = Touch("src", "Host", "Session.cs");
        string[] lines = ["  see   src/Host/Ses", "     sion.cs:349 and more"];
        Assert.Equal(file, Scan(lines, 0, 10, 24, out var segments));
        Assert.Equal(2, segments);
        Assert.Equal(file, Scan(lines, 1, 7, 24, out _));
        // Broken right after a folder: the whole path wins over the folder it starts with.
        Assert.Equal(file, Scan(["       src/Host/", "  Session.cs"], 0, 9, 18, out _));
    }

    [Fact]
    public void Scanner_keeps_listed_paths_apart()
    {
        var a = Touch("src", "a.cs");
        var b = Touch("src", "b.cs");
        string[] lines = ["src/a.cs", "src/b.cs"];
        Assert.Equal(a, Scan(lines, 0, 5, 8, out var segments));
        Assert.Equal(1, segments);
        Assert.Equal(b, Scan(lines, 1, 5, 8, out _));
    }
}
