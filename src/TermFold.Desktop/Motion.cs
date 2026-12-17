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

    /// <summary>Spins the button's icon while <paramref name="spinning" /> is true.</summary>
    public static void Spin(AtomUI.Desktop.Controls.Button? button, bool spinning)
    {
        if (button?.Icon is not AtomUI.Controls.Icon icon) return;
        icon.LoadingAnimation = spinning && Enabled ? AtomUI.Controls.IconAnimation.Spin : AtomUI.Controls.IconAnimation.None;
    }

    /// <summary>Fades the control in and out while <paramref name="pulsing" /> is true.</summary>
    public static void Pulse(Control? control, bool pulsing) => control?.Classes.Set("pulsing", pulsing);
}
