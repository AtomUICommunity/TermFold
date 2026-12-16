using System.Text.RegularExpressions;
using System.Xml.Linq;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class ThemeTests
{
    private static readonly Regex Hex = new("^#[0-9A-F]{6}$", RegexOptions.IgnoreCase);

    private static string ThemesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TermFold.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "TermFold.Desktop", "Themes");
    }

    public static TheoryData<string> PaletteIds() => new(TerminalPalettes.Ids.Where(id => id != "auto"));
    public static TheoryData<string> ColorThemeIds() => new(ColorThemes.Ids);

    [Fact]
    public void Palette_ids_are_unique_and_start_with_auto()
    {
        Assert.Equal("auto", TerminalPalettes.Ids[0]);
        Assert.Equal(TerminalPalettes.Ids.Length, TerminalPalettes.Ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [MemberData(nameof(PaletteIds))]
    public void Every_palette_has_valid_colours_and_its_own_label(string id)
    {
        var p = TerminalPalettes.Resolve(id, isLightAppearance: false);
        string?[] colours =
        [
            p.Foreground, p.Background, p.Cursor, p.Black, p.Red, p.Green, p.Yellow, p.Blue, p.Magenta, p.Cyan, p.White,
            p.BrightBlack, p.BrightRed, p.BrightGreen, p.BrightYellow, p.BrightBlue, p.BrightMagenta, p.BrightCyan, p.BrightWhite
        ];
        Assert.All(colours, c => Assert.Matches(Hex, c ?? ""));
        Assert.NotEqual(TerminalPalettes.DisplayLabel("auto"), TerminalPalettes.DisplayLabel(id));
    }

    [Fact]
    public void Well_known_defaults_match_their_published_values()
    {
        Assert.Equal("#0C0C0C", TerminalPalettes.Resolve("campbell", false).Background);
        Assert.Equal("#012456", TerminalPalettes.Resolve("campbell-powershell", false).Background);
        Assert.Equal("#300A24", TerminalPalettes.Resolve("ubuntu", false).Background);
        Assert.Equal("#AA5500", TerminalPalettes.Resolve("linux-console", false).Yellow);
        Assert.Equal("#002B36", TerminalPalettes.Resolve("solarized-dark", false).Background);
    }

    [Theory]
    [MemberData(nameof(ColorThemeIds))]
    public void Auto_maps_every_ui_preset_to_known_palettes(string preset)
    {
        Assert.Contains(TerminalPalettes.AutoId(preset, isLightAppearance: false), TerminalPalettes.Ids);
        Assert.Contains(TerminalPalettes.AutoId(preset, isLightAppearance: true), TerminalPalettes.Ids);
    }

    [Fact]
    public void Auto_follows_the_ui_preset()
    {
        Assert.Equal("campbell", TerminalPalettes.AutoId("windows", false));
        Assert.Equal("ubuntu", TerminalPalettes.AutoId("ubuntu", false));
        Assert.Equal("github-light", TerminalPalettes.AutoId("github", true));
        Assert.Equal("one-half-dark", TerminalPalettes.AutoId("termfold", false));
        Assert.Equal("one-half-light", TerminalPalettes.AutoId(null, true));
    }

    [Fact]
    public void Unknown_scheme_falls_back_instead_of_throwing()
        => Assert.Equal(TerminalPalettes.Resolve("one-half-dark", false).Background, TerminalPalettes.Resolve("no-such-scheme", false).Background);

    [Theory]
    [MemberData(nameof(ColorThemeIds))]
    public void Every_ui_preset_has_a_theme_file_with_dark_and_light(string id)
    {
        var file = Path.Combine(ThemesDirectory(), id + ".theme.xml");
        Assert.True(File.Exists(file), $"missing {file}");
        var root = XDocument.Load(file).Root!;
        Assert.Equal(id, root.Attribute("Id")?.Value);
        var appearances = root.Elements().Where(e => e.Name.LocalName == "When").Select(e => e.Attribute("Appearance")?.Value).ToHashSet();
        Assert.Contains("Dark", appearances);
        Assert.Contains("Light", appearances);
        Assert.All(root.Descendants().Where(e => e.Name.LocalName == "Token"), token => Assert.Matches(Hex, token.Attribute("Value")?.Value ?? ""));
    }

    [Fact]
    public void Every_theme_file_is_listed()
    {
        var files = Directory.GetFiles(ThemesDirectory(), "*.theme.xml").Select(f => Path.GetFileName(f)[..^".theme.xml".Length]);
        Assert.Equal(files.Order(), ColorThemes.Ids.Order());
    }
}
