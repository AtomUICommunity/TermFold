using XTerm.Options;

namespace TermFold.Desktop;

/// <summary>
/// Curated ANSI 16-colour terminal palettes, values as their authors publish them: Windows Terminal's
/// Campbell, the Ubuntu and GNOME (Tango) defaults, the Linux virtual console, and popular editor schemes.
/// "auto" picks the palette that belongs with the UI colour preset (see <see cref="ColorThemes"/>), in its
/// dark or light variant, and falls back to One Half for presets without a matching scheme.
/// </summary>
internal static class TerminalPalettes
{
    private sealed record Palette(string Label, string Foreground, string Background, string Cursor, string[] Ansi);

    private static readonly (string Id, Palette Palette)[] All =
    [
        ("one-half-dark", new("One Half Dark", "#E4E6EB", "#1E1E1E", "#E4E6EB", ["#282C34", "#E06C75", "#98C379", "#E5C07B", "#61AFEF", "#C678DD", "#56B6C2", "#DCDFE4", "#5A6374", "#E06C75", "#98C379", "#E5C07B", "#61AFEF", "#C678DD", "#56B6C2", "#FFFFFF"])),
        ("one-half-light", new("One Half Light", "#383A42", "#FAFAFA", "#383A42", ["#383A42", "#E45649", "#50A14F", "#C18401", "#0184BC", "#A626A4", "#0997B3", "#FAFAFA", "#4F525E", "#D13F33", "#3A873A", "#986801", "#006494", "#8E1E8C", "#00758F", "#383A42"])),
        ("campbell", new("Campbell (Windows Terminal)", "#CCCCCC", "#0C0C0C", "#FFFFFF", ["#0C0C0C", "#C50F1F", "#13A10E", "#C19C00", "#0037DA", "#881798", "#3A96DD", "#CCCCCC", "#767676", "#E74856", "#16C60C", "#F9F1A5", "#3B78FF", "#B4009E", "#61D6D6", "#F2F2F2"])),
        ("campbell-powershell", new("Campbell PowerShell", "#CCCCCC", "#012456", "#FFFFFF", ["#0C0C0C", "#C50F1F", "#13A10E", "#C19C00", "#0037DA", "#881798", "#3A96DD", "#CCCCCC", "#767676", "#E74856", "#16C60C", "#F9F1A5", "#3B78FF", "#B4009E", "#61D6D6", "#F2F2F2"])),
        ("ubuntu", new("Ubuntu", "#FFFFFF", "#300A24", "#FFFFFF", ["#2E3436", "#CC0000", "#4E9A06", "#C4A000", "#3465A4", "#75507B", "#06989A", "#D3D7CF", "#555753", "#EF2929", "#8AE234", "#FCE94F", "#729FCF", "#AD7FA8", "#34E2E2", "#EEEEEC"])),
        ("tango-dark", new("Tango Dark (GNOME)", "#D3D7CF", "#2E3436", "#D3D7CF", ["#2E3436", "#CC0000", "#4E9A06", "#C4A000", "#3465A4", "#75507B", "#06989A", "#D3D7CF", "#555753", "#EF2929", "#8AE234", "#FCE94F", "#729FCF", "#AD7FA8", "#34E2E2", "#EEEEEC"])),
        ("tango-light", new("Tango Light (GNOME)", "#2E3436", "#EEEEEC", "#2E3436", ["#2E3436", "#CC0000", "#4E9A06", "#C4A000", "#3465A4", "#75507B", "#06989A", "#D3D7CF", "#555753", "#EF2929", "#8AE234", "#FCE94F", "#729FCF", "#AD7FA8", "#34E2E2", "#EEEEEC"])),
        ("linux-console", new("Linux Console", "#AAAAAA", "#000000", "#AAAAAA", ["#000000", "#AA0000", "#00AA00", "#AA5500", "#0000AA", "#AA00AA", "#00AAAA", "#AAAAAA", "#555555", "#FF5555", "#55FF55", "#FFFF55", "#5555FF", "#FF55FF", "#55FFFF", "#FFFFFF"])),
        ("github-dark", new("GitHub Dark", "#E6EDF3", "#0D1117", "#E6EDF3", ["#484F58", "#FF7B72", "#3FB950", "#D29922", "#58A6FF", "#BC8CFF", "#39C5CF", "#B1BAC4", "#6E7681", "#FFA198", "#56D364", "#E3B341", "#79C0FF", "#D2A8FF", "#56D4DD", "#FFFFFF"])),
        ("github-light", new("GitHub Light", "#1F2328", "#FFFFFF", "#1F2328", ["#24292F", "#CF222E", "#116329", "#4D2D00", "#0969DA", "#8250DF", "#1B7C83", "#6E7781", "#57606A", "#A40E26", "#1A7F37", "#633C01", "#218BFF", "#A475F9", "#3192AA", "#8C959F"])),
        ("solarized-dark", new("Solarized Dark", "#839496", "#002B36", "#93A1A1", ["#073642", "#DC322F", "#859900", "#B58900", "#268BD2", "#D33682", "#2AA198", "#EEE8D5", "#002B36", "#CB4B16", "#586E75", "#657B83", "#839496", "#6C71C4", "#93A1A1", "#FDF6E3"])),
        ("solarized-light", new("Solarized Light", "#657B83", "#FDF6E3", "#586E75", ["#073642", "#DC322F", "#859900", "#B58900", "#268BD2", "#D33682", "#2AA198", "#EEE8D5", "#002B36", "#CB4B16", "#586E75", "#657B83", "#839496", "#6C71C4", "#93A1A1", "#FDF6E3"])),
        ("nord", new("Nord", "#D8DEE9", "#2E3440", "#D8DEE9", ["#3B4252", "#BF616A", "#A3BE8C", "#EBCB8B", "#81A1C1", "#B48EAD", "#88C0D0", "#E5E9F0", "#4C566A", "#BF616A", "#A3BE8C", "#EBCB8B", "#81A1C1", "#B48EAD", "#8FBCBB", "#ECEFF4"])),
        ("gruvbox-dark", new("Gruvbox Dark", "#EBDBB2", "#282828", "#EBDBB2", ["#282828", "#CC241D", "#98971A", "#D79921", "#458588", "#B16286", "#689D6A", "#A89984", "#928374", "#FB4934", "#B8BB26", "#FABD2F", "#83A598", "#D3869B", "#8EC07C", "#EBDBB2"])),
        ("gruvbox-light", new("Gruvbox Light", "#3C3836", "#FBF1C7", "#3C3836", ["#FBF1C7", "#CC241D", "#98971A", "#D79921", "#458588", "#B16286", "#689D6A", "#7C6F64", "#928374", "#9D0006", "#79740E", "#B57614", "#076678", "#8F3F71", "#427B58", "#3C3836"])),
        ("dracula", new("Dracula", "#F8F8F2", "#282A36", "#F8F8F2", ["#21222C", "#FF5555", "#50FA7B", "#F1FA8C", "#BD93F9", "#FF79C6", "#8BE9FD", "#F8F8F2", "#6272A4", "#FF6E6E", "#69FF94", "#FFFFA5", "#D6ACFF", "#FF92DF", "#A4FFFF", "#FFFFFF"])),
        ("tokyo-night", new("Tokyo Night", "#C0CAF5", "#1A1B26", "#C0CAF5", ["#15161E", "#F7768E", "#9ECE6A", "#E0AF68", "#7AA2F7", "#BB9AF7", "#7DCFFF", "#A9B1D6", "#414868", "#F7768E", "#9ECE6A", "#E0AF68", "#7AA2F7", "#BB9AF7", "#7DCFFF", "#C0CAF5"])),
        ("catppuccin-mocha", new("Catppuccin Mocha", "#CDD6F4", "#1E1E2E", "#F5E0DC", ["#45475A", "#F38BA8", "#A6E3A1", "#F9E2AF", "#89B4FA", "#F5C2E7", "#94E2D5", "#BAC2DE", "#585B70", "#F38BA8", "#A6E3A1", "#F9E2AF", "#89B4FA", "#F5C2E7", "#94E2D5", "#A6ADC8"])),
        ("catppuccin-latte", new("Catppuccin Latte", "#4C4F69", "#EFF1F5", "#DC8A78", ["#5C5F77", "#D20F39", "#40A02B", "#DF8E1D", "#1E66F5", "#EA76CB", "#179299", "#ACB0BE", "#6C6F85", "#D20F39", "#40A02B", "#DF8E1D", "#1E66F5", "#EA76CB", "#179299", "#BCC0CC"])),
    ];

    /// <summary>UI preset id to the (dark, light) palettes "auto" uses with it.</summary>
    private static readonly Dictionary<string, (string Dark, string Light)> AutoByColorTheme = new(StringComparer.OrdinalIgnoreCase)
    {
        ["windows"] = ("campbell", "one-half-light"),
        ["ubuntu"] = ("ubuntu", "tango-light"),
        ["gnome"] = ("tango-dark", "tango-light"),
        ["github"] = ("github-dark", "github-light"),
        ["nord"] = ("nord", "one-half-light"),
        ["solarized"] = ("solarized-dark", "solarized-light"),
        ["dracula"] = ("dracula", "one-half-light"),
        ["catppuccin"] = ("catppuccin-mocha", "catppuccin-latte"),
        ["gruvbox"] = ("gruvbox-dark", "gruvbox-light"),
    };

    public static readonly string[] Ids = ["auto", .. All.Select(p => p.Id)];

    public static string DisplayLabel(string id) =>
        All.FirstOrDefault(p => p.Id == id).Palette?.Label ?? Localization.Strings.T("Settings.ColorSchemeAuto");

    public static int IndexOf(string? id)
    {
        var index = Array.FindIndex(Ids, x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? 0 : index;
    }

    /// <summary>The palette id "auto" stands for with this UI preset and appearance.</summary>
    public static string AutoId(string? colorTheme, bool isLightAppearance) =>
        colorTheme is not null && AutoByColorTheme.TryGetValue(colorTheme, out var pair)
            ? (isLightAppearance ? pair.Light : pair.Dark)
            : (isLightAppearance ? "one-half-light" : "one-half-dark");

    public static ThemeOptions Resolve(string? schemeId, bool isLightAppearance, string? colorTheme = null)
    {
        var effective = string.IsNullOrWhiteSpace(schemeId) || string.Equals(schemeId, "auto", StringComparison.OrdinalIgnoreCase)
            ? AutoId(colorTheme, isLightAppearance)
            : schemeId.ToLowerInvariant();
        var p = All.FirstOrDefault(x => x.Id == effective).Palette ?? All.First(x => x.Id == "one-half-dark").Palette;
        var a = p.Ansi;
        return new ThemeOptions
        {
            Foreground = p.Foreground, Background = p.Background, Cursor = p.Cursor,
            Black = a[0], Red = a[1], Green = a[2], Yellow = a[3], 
            Blue = a[4], Magenta = a[5], Cyan = a[6], White = a[7], 
            BrightBlack = a[8], BrightRed = a[9], BrightGreen = a[10], BrightYellow = a[11], 
            BrightBlue = a[12], BrightMagenta = a[13], BrightCyan = a[14], BrightWhite = a[15]
        };
    }
}
