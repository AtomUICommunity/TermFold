using System.Globalization;
using System.Windows.Input;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace TermFold.Desktop.ViewModels;

/// <summary>An Ant Design icon kind (or null) from a view model, as the icon a button shows.</summary>
internal sealed class IconKindConverter : IValueConverter
{
    public static readonly IconKindConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is AntDesignIconKind kind ? ThemeTokens.Icon(kind) : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>A chevron: right when collapsed, down when expanded.</summary>
internal sealed class ChevronConverter : IValueConverter
{
    public static readonly ChevronConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ThemeTokens.Icon(value is true ? AntDesignIconKind.RightOutlined : AntDesignIconKind.DownOutlined);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>The expand or collapse tooltip of a chevron, from whether it is collapsed.</summary>
internal sealed class ChevronTipConverter : IValueConverter
{
    public static readonly ChevronTipConverter Project = new("Sidebar.ExpandProject", "Sidebar.CollapseProject");
    public static readonly ChevronTipConverter Workspace = new("Sidebar.ExpandWorkspace", "Sidebar.CollapseWorkspace");
    private readonly string _expand, _collapse;
    private ChevronTipConverter(string expand, string collapse) => (_expand, _collapse) = (expand, collapse);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Localization.Strings.T(value is true ? _expand : _collapse);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Runs a command on a double click. The second press is marked handled before the control sees it, so
/// a double click on a row does its own thing instead of a second plain click.
/// </summary>
internal static class NavGestures
{
    public static readonly AttachedProperty<ICommand?> DoubleClickCommandProperty =
        AvaloniaProperty.RegisterAttached<Control, ICommand?>("DoubleClickCommand", typeof(NavGestures));

    public static ICommand? GetDoubleClickCommand(Control control) => control.GetValue(DoubleClickCommandProperty);
    public static void SetDoubleClickCommand(Control control, ICommand? value) => control.SetValue(DoubleClickCommandProperty, value);

    static NavGestures()
    {
        DoubleClickCommandProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            control.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
            if (e.NewValue is not null)
                control.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        });
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not Control control || GetDoubleClickCommand(control) is not { } command) return;
        e.Handled = true;
        if (command.CanExecute(null)) command.Execute(null);
    }
}
