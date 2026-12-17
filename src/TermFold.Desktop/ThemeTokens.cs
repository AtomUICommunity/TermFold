using AtomUI.Icons.AntDesign;
using AtomUI.Theme.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TermFold.Desktop;

/// <summary>
/// Reads design tokens and creates icons from code, for the few places that compute a colour (window translucency,
/// terminal colours, DWM tint) or build controls at runtime. AXAML uses <c>{atom:SharedTokenResource}</c> instead.
/// </summary>
internal static class ThemeTokens
{
    /// <summary>
    /// The current value of a shared colour token as seen from <paramref name="scope" />. Token resources are keyed by
    /// <see cref="SharedTokenKind" />; colour tokens are published as colours or as solid brushes.
    /// </summary>
    public static Color Color(IResourceHost scope, SharedTokenKind kind, Color fallback)
    {
        if (!scope.TryFindResource(kind, out var value))
        {
            return fallback;
        }
        return value switch
        {
            Color color => color,
            ISolidColorBrush brush => brush.Color,
            _ => fallback
        };
    }

    /// <summary>A solid brush of the token colour, for properties set from code.</summary>
    public static IBrush Brush(IResourceHost scope, SharedTokenKind kind, Color fallback) =>
        new SolidColorBrush(Color(scope, kind, fallback));

    /// <summary>An Ant Design icon for a control built in code, the code form of <c>{antdicons:AntDesignIconProvider}</c>.</summary>
    /// <summary>An Ant Design icon. Its Tag records the kind, so a sidebar fingerprint can tell icons apart.</summary>
    public static PathIcon Icon(AntDesignIconKind kind)
    {
        var icon = (PathIcon)new AntDesignIconProvider(kind).ProvideValue(null!);
        icon.Tag ??= kind;
        return icon;
    }
}
