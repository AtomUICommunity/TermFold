using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace TermFold.Desktop.Controls;

/// <summary>
/// Standalone AtomUI sidebar control hosting the project filter header, project/workspace tree,
/// and recoverable empty state.
/// </summary>
public sealed partial class SidebarPanel : UserControl
{
    public event EventHandler<RoutedEventArgs>? FilterToggleRequested;
    public event EventHandler<RoutedEventArgs>? AddProjectRequested;
    public event EventHandler<RoutedEventArgs>? ClearFilterRequested;
    public event EventHandler<TextChangedEventArgs>? FilterTextChanged;
    public event EventHandler<KeyEventArgs>? FilterKeyDownRequested;

    public SidebarPanel()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public T? FindChild<T>(string name) where T : Control => this.FindControl<T>(name);

    private void OnFilterToggleClick(object? sender, RoutedEventArgs e) => FilterToggleRequested?.Invoke(sender, e);
    private void OnAddProjectClick(object? sender, RoutedEventArgs e) => AddProjectRequested?.Invoke(sender, e);
    private void OnClearFilterClick(object? sender, RoutedEventArgs e) => ClearFilterRequested?.Invoke(sender, e);
    private void OnFilterTextChanged(object? sender, TextChangedEventArgs e) => FilterTextChanged?.Invoke(sender, e);
    private void OnFilterKeyDown(object? sender, KeyEventArgs e) => FilterKeyDownRequested?.Invoke(sender, e);
}
