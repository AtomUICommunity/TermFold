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
        SaveSettings();
        ApplySidebarState();
    }

    internal const double DefaultSidebarWidth = 248;
    private bool _resizingSidebar;
    private string? _sidebarColumns;

    internal const double MinimumTerminalWidth = 400;
    private const double SidePanelWidth = 300;
    private const double SplitterWidth = 6;

    /// <summary>The widest sidebar that leaves the terminal its minimum. The stored width is kept for wider windows.</summary>
    internal static double SidebarLimit(double window) =>
        double.IsFinite(window) && window > 0 ? Math.Clamp(window - SplitterWidth - MinimumTerminalWidth, 160, 480) : 480;

    /// <summary>A details or file panel lies over the terminal when a column of its own would leave too little.</summary>
    internal static bool SidePanelOverlays(double window, double sidebar) => window - sidebar - SidePanelWidth < MinimumTerminalWidth;

    internal double ClampedSidebarWidth => Math.Clamp(double.IsFinite(_settings.SidebarWidth) ? _settings.SidebarWidth : DefaultSidebarWidth,
        160, SidebarLimit(ClientSize.Width));

    private void PlaceSidePanels()
    {
        var sidebar = _settings.SidebarCollapsed ? 0 : ClampedSidebarWidth + SplitterWidth;
        var overlay = ClientSize.Width > 0 && SidePanelOverlays(ClientSize.Width, sidebar);
        foreach (var panel in new Control?[] { TryFind<Border>("Inspector"), TryFind<Controls.SftpSidebarPanel>("SftpPanelControl") })
        {
            if (panel is not null)
            {
                Grid.SetColumn(panel, overlay ? 2 : 3);
                panel.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
            }
        }
    }

    /// <summary>In a narrow window the side panels lie over the terminal, and with it over the bar that is about to open.</summary>
    private void CloseCoveringSidePanels()
    {
        if (TryFind<Controls.SftpSidebarPanel>("SftpPanelControl") is { IsVisible: true } sftp && Grid.GetColumn(sftp) == 2)
        {
            _sftpDismissedSessionId = Session?.Id;
            sftp.HidePanel();
        }
        if (TryFind<Border>("Inspector") is { IsVisible: true } inspector && Grid.GetColumn(inspector) == 2)
        {
            inspector.IsVisible = false;
        }
    }

    internal void ApplySidebarState()
    {
        if (this.FindControl<Grid>("BodyGrid") is not { } body) return;
        var collapsed = _settings.SidebarCollapsed;
        var columns = collapsed ? "0,0,*,Auto"
            : $"{ClampedSidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)},6,*,Auto";
        // Called for every step of a window resize: replacing equal columns would only cost a layout pass.
        if (_sidebarColumns != columns)
        {
            _sidebarColumns = columns;
            body.ColumnDefinitions = new ColumnDefinitions(columns);
        }
        if (TryFind<Border>("SidebarPane") is { } sidebar) sidebar.IsVisible = !collapsed;
        if (this.FindControl<Grid>("SidebarSplitter") is { } splitter) splitter.IsVisible = !collapsed;
        if (this.FindControl<Button>("SidebarToggleButton") is { } toggle)
        {
            ToolTip.SetTip(toggle, Localization.Strings.T(collapsed ? "Sidebar.ToggleExpandTip" : "Sidebar.ToggleCollapseTip"));
            toggle.Icon = ThemeTokens.Icon(collapsed ? AntDesignIconKind.MenuUnfoldOutlined : AntDesignIconKind.MenuFoldOutlined);
        }
        // "auto" shows the workspace chips exactly while the sidebar, which lists the same, is hidden.
        RenderWorkspaceStrip();
        PlaceSidePanels();
    }

    internal void UseSidebarWidth(double width, bool persist = true)
    {
        _settings.SidebarWidth = Math.Clamp(width, 160, SidebarLimit(ClientSize.Width));
        if (_settings.SidebarCollapsed) _settings.SidebarCollapsed = false;
        ApplySidebarState();
        // Dragging updates the column on every pointer move; only the release writes SQLite.
        if (persist) SaveSettings();
    }

    private void PersistSidebarWidth() => SaveSettings();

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
