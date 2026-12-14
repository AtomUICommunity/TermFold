using XTerm.Options;

namespace TermFold.Desktop;

/// <summary>
/// Curated ANSI 16-color terminal palettes. "auto" follows the app's Light/Dark appearance
/// with One Half Light / One Half Dark; explicit schemes let users pick classic palettes.
/// </summary>
internal static class TerminalPalettes
{
    public static readonly string[] Ids =
    [
        "auto",
        "one-half-dark",
        "one-half-light",
        "dracula",
        "tokyo-night",
        "catppuccin-mocha"
    ];

    public static string DisplayLabel(string id) => id switch
    {
        "one-half-dark" => "One Half Dark",
        "one-half-light" => "One Half Light",
        "dracula" => "Dracula",
        "tokyo-night" => "Tokyo Night",
        "catppuccin-mocha" => "Catppuccin Mocha",
        _ => Localization.Strings.T("Settings.ColorSchemeAuto")
    };

    public static int IndexOf(string? id)
    {
        var index = Array.FindIndex(Ids, x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? 0 : index;
    }

    public static ThemeOptions Resolve(string? schemeId, bool isLightAppearance)
    {
        var effective = string.IsNullOrWhiteSpace(schemeId) || string.Equals(schemeId, "auto", StringComparison.OrdinalIgnoreCase)
            ? (isLightAppearance ? "one-half-light" : "one-half-dark")
            : schemeId.ToLowerInvariant();

        return effective switch
        {
            "one-half-light" => new ThemeOptions
            {
                Foreground = "#383A42", Background = "#FAFAFA", Cursor = "#383A42",
                Black = "#383A42", Red = "#E45649", Green = "#50A14F", Yellow = "#C18401",
                Blue = "#0184BC", Magenta = "#A626A4", Cyan = "#0997B3", White = "#FAFAFA",
                BrightBlack = "#4F525E", BrightRed = "#D13F33", BrightGreen = "#3A873A", BrightYellow = "#986801",
                BrightBlue = "#006494", BrightMagenta = "#8E1E8C", BrightCyan = "#00758F", BrightWhite = "#383A42"
            },
            "dracula" => new ThemeOptions
            {
                Foreground = "#F8F8F2", Background = "#282A36", Cursor = "#F8F8F2",
                Black = "#21222C", Red = "#FF5555", Green = "#50FA7B", Yellow = "#F1FA8C",
                Blue = "#BD93F9", Magenta = "#FF79C6", Cyan = "#8BE9FD", White = "#F8F8F2",
                BrightBlack = "#6272A4", BrightRed = "#FF6E6E", BrightGreen = "#69FF94", BrightYellow = "#FFFFA5",
                BrightBlue = "#D6ACFF", BrightMagenta = "#FF92DF", BrightCyan = "#A4FFFF", BrightWhite = "#FFFFFF"
            },
            "tokyo-night" => new ThemeOptions
            {
                Foreground = "#C0CAF5", Background = "#1A1B26", Cursor = "#C0CAF5",
                Black = "#15161E", Red = "#F7768E", Green = "#9ECE6A", Yellow = "#E0AF68",
                Blue = "#7AA2F7", Magenta = "#BB9AF7", Cyan = "#7DCFFF", White = "#A9B1D6",
                BrightBlack = "#414868", BrightRed = "#F7768E", BrightGreen = "#9ECE6A", BrightYellow = "#E0AF68",
                BrightBlue = "#7AA2F7", BrightMagenta = "#BB9AF7", BrightCyan = "#7DCFFF", BrightWhite = "#C0CAF5"
            },
            "catppuccin-mocha" => new ThemeOptions
            {
                Foreground = "#CDD6F4", Background = "#1E1E2E", Cursor = "#F5E0DC",
                Black = "#45475A", Red = "#F38BA8", Green = "#A6E3A1", Yellow = "#F9E2AF",
                Blue = "#89B4FA", Magenta = "#F5C2E7", Cyan = "#94E2D5", White = "#BAC2DE",
                BrightBlack = "#585B70", BrightRed = "#F38BA8", BrightGreen = "#A6E3A1", BrightYellow = "#F9E2AF",
                BrightBlue = "#89B4FA", BrightMagenta = "#F5C2E7", BrightCyan = "#94E2D5", BrightWhite = "#A6ADC8"
            },
            _ => new ThemeOptions
            {
                Foreground = "#E4E6EB", Background = "#1E1E1E", Cursor = "#E4E6EB",
                Black = "#282C34", Red = "#E06C75", Green = "#98C379", Yellow = "#E5C07B",
                Blue = "#61AFEF", Magenta = "#C678DD", Cyan = "#56B6C2", White = "#DCDFE4",
                BrightBlack = "#5A6374", BrightRed = "#E06C75", BrightGreen = "#98C379", BrightYellow = "#E5C07B",
                BrightBlue = "#61AFEF", BrightMagenta = "#C678DD", BrightCyan = "#56B6C2", BrightWhite = "#FFFFFF"
            }
        };
    }
}
