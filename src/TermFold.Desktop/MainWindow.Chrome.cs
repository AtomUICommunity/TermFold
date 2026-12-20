using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Layout;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private void ToggleSidebarClick(object? sender, RoutedEventArgs e) => ToggleSidebar();

    /// <summary>Zed-style dock toggle: keeps the terminal area as the primary surface.</summary>
    internal void ToggleSidebar()
    {
        _settings.SidebarCollapsed = !_settings.SidebarCollapsed;
        _store.SaveSettings(_settings);
        ApplySidebarState();
    }

    internal const double DefaultSidebarWidth = 248;
    private bool _resizingSidebar;

    internal double ClampedSidebarWidth => Math.Clamp(double.IsFinite(_settings.SidebarWidth) ? _settings.SidebarWidth : DefaultSidebarWidth, 160, 480);

    internal void ApplySidebarState()
    {
        if (this.FindControl<Grid>("BodyGrid") is not { } body) return;
        var collapsed = _settings.SidebarCollapsed;
        body.ColumnDefinitions = collapsed
            ? new ColumnDefinitions("0,0,*,Auto")
            : new ColumnDefinitions($"{ClampedSidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)},6,*,Auto");
        if (TryFind<Border>("SidebarPane") is { } sidebar) sidebar.IsVisible = !collapsed;
        if (this.FindControl<Grid>("SidebarSplitter") is { } splitter) splitter.IsVisible = !collapsed;
        if (this.FindControl<Button>("SidebarToggleButton") is { } toggle)
        {
            ToolTip.SetTip(toggle, Localization.Strings.T(collapsed ? "Sidebar.ToggleExpandTip" : "Sidebar.ToggleCollapseTip"));
            toggle.Icon = ThemeTokens.Icon(collapsed ? AntDesignIconKind.MenuUnfoldOutlined : AntDesignIconKind.MenuFoldOutlined);
        }
        // "auto" shows the workspace chips exactly while the sidebar, which lists the same, is hidden.
        RenderWorkspaceStrip();
    }

    internal void UseSidebarWidth(double width, bool persist = true)
    {
        _settings.SidebarWidth = Math.Clamp(width, 160, 480);
        if (_settings.SidebarCollapsed) _settings.SidebarCollapsed = false;
        ApplySidebarState();
        // Dragging updates the column on every pointer move; only the release writes SQLite.
        if (persist) _store.SaveSettings(_settings);
    }

    private void PersistSidebarWidth() => _store.SaveSettings(_settings);

    private void SidebarSplitterPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) { UseSidebarWidth(DefaultSidebarWidth); return; }
        _resizingSidebar = true;
        e.Pointer.Capture((IInputElement)sender!);
        e.Handled = true;
    }

    private void SidebarSplitterMoved(object? sender, PointerEventArgs e)
    {
        if (!_resizingSidebar) return;
        var position = e.GetPosition(this);
        UseSidebarWidth(position.X, persist: false);
    }

    private void SidebarSplitterReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_resizingSidebar) return;
        _resizingSidebar = false;
        e.Pointer.Capture(null);
        PersistSidebarWidth();
    }

    private void FilterToggleClick(object? sender, RoutedEventArgs e) => ToggleProjectFilter();

    internal void ToggleProjectFilter()
    {
        ShowProjectFilter(TryFind<TextBox>("ProjectFilter") is not { IsVisible: true });
    }

    private void CloseFilterClick(object? sender, RoutedEventArgs e) => ShowProjectFilter(false);

    /// <summary>The search field takes over the header row, then the row returns to its normal icons.</summary>
    internal void ShowProjectFilter(bool show)
    {
        if (TryFind<TextBox>("ProjectFilter") is not { } filter) return;
        if (_settings.SidebarCollapsed && show) { _settings.SidebarCollapsed = false; ApplySidebarState(); }
        if (TryFind<Grid>("SidebarHeader") is { } header) header.IsVisible = !show;
        filter.IsVisible = show;
        if (show)
        {
            // Let layout finish and the terminal's queued input focus settle first.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!filter.IsEffectivelyVisible) return;
                filter.Focus(); filter.SelectAll();
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
        else
        {
            if (!string.IsNullOrEmpty(filter.Text)) filter.Text = "";
            else RenderNavigation();
            FocusActiveTerminal();
        }
    }

    private void FilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ShowProjectFilter(false);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            RenderNavigation();
            if (TryFind<ItemsControl>("ProjectList") is { } list)
            {
                // Rows are created on the next layout pass; run it so the first one can take focus now.
                list.UpdateLayout();
                var first = list.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible);
                first?.Focus();
            }
        }
    }
}
