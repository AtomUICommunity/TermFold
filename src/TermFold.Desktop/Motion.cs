using Avalonia.Controls;

namespace TermFold.Desktop;

/// <summary>
/// Small status animations: an icon that spins while work runs and a control that pulses while it waits.
/// Both follow the "enable animations" setting; App.axaml holds the looks (the <c>pulsing</c> and
/// <c>attention-flash</c> classes), which the main window's <c>no-motion</c> class turns off.
/// </summary>
internal static class Motion
{
    /// <summary>Mirrors the animations setting; MainWindow sets it whenever the theme is applied.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Spins the button's <paramref name="kind" /> icon while <paramref name="spinning" /> is true.</summary>
    public static void Spin(AtomUI.Desktop.Controls.Button? button, AtomUI.Icons.AntDesign.AntDesignIconKind kind, bool spinning)
    {
        if (button?.Icon is not AtomUI.Controls.Icon icon) return;
        if (spinning && Enabled)
        {
            icon.LoadingAnimation = AtomUI.Controls.IconAnimation.Spin;
            return;
        }
        if (icon.LoadingAnimation == AtomUI.Controls.IconAnimation.None) return;
        // A stopped spin leaves the icon at whatever angle the turn had reached, so the button gets a fresh,
        // upright icon of the same kind instead.
        icon.LoadingAnimation = AtomUI.Controls.IconAnimation.None;
        button.Icon = ThemeTokens.Icon(kind);
    }

    /// <summary>Fades the control a few times when a lasting state begins; an endless fade would never let the window rest.</summary>
    public static void PulseBriefly(Control? control, bool pulsing) => control?.Classes.Set("pulsing-briefly", pulsing);

    /// <summary>Fades the control in and out while <paramref name="pulsing" /> is true. For operations that end soon.</summary>
    public static void Pulse(Control? control, bool pulsing) => control?.Classes.Set("pulsing", pulsing);
}
