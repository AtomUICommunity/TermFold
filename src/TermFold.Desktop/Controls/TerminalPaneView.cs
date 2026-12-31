using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop.Controls;

internal sealed record TerminalPaneActions(
    Action Activate,
    Func<Color> CycleMarker,
    Func<string, Color> SetMarker,
    Func<string, Task> CommitTitleAsync,
    Action CancelTitleEdit,
    Action BeginTitleEdit,
    Func<Task> RestoreTitleAsync,
    Func<string, Task> SplitAsync,
    Func<IReadOnlyList<(string Id, string Name)>> MoveTargets,
    Func<string?, Task> MoveToWorkspaceAsync,
    Func<Task> CopyAsync,
    Func<Task> PasteAsync,
    Action ClearScreen,
    Func<Task> CopyLastOutputAsync,
    Func<Task> RerunLastCommandAsync,
    Func<TerminalCommandBlock?, Task> CopyBlockOutputAsync,
    Func<TerminalCommandBlock?, Task> CopyBlockCommandAndOutputAsync,
    Func<TerminalCommandBlock?, Task> RerunBlockCommandAsync,
    Func<TerminalCommandBlock?, Task> ViewBlockOutputAsync,
    Func<Task> ExplainErrorAsync,
    Func<Task> DuplicateAsync,
    Action Find,
    Action ToggleZoom,
    Func<Task> ExportOutputAsync,
    Func<bool, Task> RestartAsync,
    Func<Task> CloseAsync);

/// <summary>
/// Standalone AtomUI pane container encapsulating the status marker, inline title editor,
/// context menu, terminal/placeholder host, and exited-pane keyboard shortcuts.
/// </summary>
internal sealed class TerminalPaneView : Border
{
    private readonly AtomUI.Desktop.Controls.TextBlock _activity = new()
    {
        VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(4, 0),
        MaxWidth = 128, TextTrimming = TextTrimming.CharacterEllipsis
    };

    internal void UpdateActivity(SessionInfo session)
    {
        _activity.Text = session.State == SessionStates.Exited
            ? Localization.Strings.F("Status.ExitCode", session.ExitCode ?? -1)
            : session.AgentState switch
            {
                AgentStates.Blocked when session.AttentionAt is { } at && DateTimeOffset.UtcNow - at >= TimeSpan.FromMinutes(1)
                    => Localization.Strings.F("Pane.WaitDuration", (int)(DateTimeOffset.UtcNow - at).TotalMinutes),
                AgentStates.Blocked => Localization.Strings.T("Palette.Blocked"),
                AgentStates.Working => Localization.Strings.T("Strip.Activity.Working"),
                _ => ""
            };
        _activity.IsVisible = !string.IsNullOrEmpty(_activity.Text) && (Bounds.Width == 0 || Bounds.Width >= 380);
        ToolTip.SetTip(_activity, session.Notice ?? _activity.Text);
    }

    private readonly Border _marker;
    private readonly Border _markerHit;
    private readonly Border _progressTrack;
    private readonly Border _progressFill;
    private int _progressState;
    private int _progressValue;
    private readonly MenuItem _restoreTitleItem;
    private readonly Button _diagnoseButton;
    public LineEdit TitleEditor { get; }
    public Control ContentControl { get; }
    private Point? _lastPressed;
    /// <summary>The header bar: dragging it moves the pane (see MainWindow.PaneDrag).</summary>
    public Border HeaderChrome { get; }

    private void UpdateProgress(int state, int value)
    {
        _progressState = state;
        _progressValue = Math.Clamp(value, 0, 100);
        if (state is <= ProgressStates.None or > ProgressStates.Paused)
        {
            _progressTrack.IsVisible = false;
            Motion.PulseBriefly(_progressFill, false);
            return;
        }
        _progressTrack.IsVisible = true;
        var color = state switch
        {
            ProgressStates.Error => Color.Parse("#EF4444"),
            ProgressStates.Paused => Color.Parse("#F59E0B"),
            _ => Color.Parse("#3B82F6")
        };
        _progressFill.Background = new SolidColorBrush(color);
        Motion.PulseBriefly(_progressFill, state == ProgressStates.Indeterminate);
        UpdateProgressWidth();
    }

    private void UpdateProgressWidth()
    {
        if (!_progressTrack.IsVisible) return;
        var width = HeaderChrome.Bounds.Width;
        if (width <= 0) width = Bounds.Width;
        if (width <= 0) return;
        _progressFill.Width = _progressState == ProgressStates.Indeterminate
            ? width
            : Math.Max(0, width * (_progressValue / 100.0));
    }

    public void UpdateHeader(SessionInfo session, string displayTitle, Color markerColor, string statusTip)
    {
        if (!TitleEditor.IsFocused && !string.Equals(TitleEditor.Text, displayTitle, StringComparison.Ordinal))
            TitleEditor.Text = displayTitle;
        ToolTip.SetTip(TitleEditor, session.TitleSource == "manual"
            ? Localization.Strings.T("Pane.EditorTipManual")
            : Localization.Strings.T("Pane.EditorTipAuto"));
        UpdateActivity(session);
        UpdateProgress(session.ProgressState, session.ProgressValue);
        _restoreTitleItem.IsVisible = session.TitleSource == "manual";
        _diagnoseButton.IsVisible = session.LastCommandExitCode is not null and not 0;
        if (_diagnoseButton.IsVisible)
            ToolTip.SetTip(_diagnoseButton, Localization.Strings.F("Pane.Header.ExplainErrorCode", session.LastCommandExitCode ?? 0));
        _marker.Background = new SolidColorBrush(markerColor);
        ToolTip.SetTip(_markerHit, $"{statusTip}\n{Localization.Strings.T("Pane.MarkerTip")}");
        // The pane's dot breathes while a command runs in it, so a busy pane stands out among several.
        Motion.PulseBriefly(_marker, session.AgentState == AgentStates.Working);
    }

    public TerminalPaneView(
        SessionInfo session,
        string displayTitle,
        Color markerColor,
        string statusTip,
        bool isActive,
        bool isZoomed,
        bool canZoom,
        bool showHeader,
        bool showHeaderActions,
        Func<string, string> shortcutHint,
        Func<Key, KeyModifiers, string?> exitedPaneAction,
        Control content,
        TerminalPaneActions actions)
    {
        ContentControl = content;
        BorderThickness = new Thickness(1);
        Classes.Add("pane-frame");
        if (isActive) Classes.Add("active");

        var pane = new Grid { RowDefinitions = new RowDefinitions(showHeader ? "32,*,Auto" : "0,*,Auto"), Background = Brushes.Transparent };
        Child = pane;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(6, 1, 4, 1) };
        _progressFill = new Border { Height = 2, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(Color.Parse("#3B82F6")) };
        _progressTrack = new Border
        {
            Height = 2,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
            IsVisible = false,
            Child = _progressFill
        };
        var headerRoot = new Grid { Children = { header, _progressTrack } };
        var headerChrome = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsVisible = showHeader,
            Child = headerRoot
        };
        HeaderChrome = headerChrome;
        headerChrome.Classes.Add("pane-heading");

        headerChrome[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceLine");
        _marker = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(markerColor), Cursor = new Cursor(StandardCursorType.Hand) };
        _markerHit = new Border { Padding = new Thickness(2, 4, 6, 4), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center, Child = _marker, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(_markerHit, $"{statusTip}\n{Localization.Strings.T("Pane.MarkerTip")}");
        _markerHit.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            actions.Activate();
            _marker.Background = new SolidColorBrush(actions.CycleMarker());
        };
        header.Children.Add(_markerHit);

        // A single always-present inline editor: clicking puts the caret in place, F2 selects all,
        // Enter commits, Escape restores. No control swap means no layout jump.
        TitleEditor = new LineEdit
        {
            Text = displayTitle,
            StyleVariant = InputControlStyleVariant.Borderless,
            SizeType = CustomizableSizeType.Small,
            MinWidth = 60,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(TitleEditor, session.TitleSource == "manual"
            ? Localization.Strings.T("Pane.EditorTipManual")
            : Localization.Strings.T("Pane.EditorTipAuto"));
        Avalonia.Automation.AutomationProperties.SetName(TitleEditor, Localization.Strings.T("A11y.TerminalTitle"));
        TitleEditor.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await actions.CommitTitleAsync(TitleEditor.Text ?? ""); }
            else if (e.Key == Key.Escape) { e.Handled = true; actions.CancelTitleEdit(); }
        };
        TitleEditor.LostFocus += async (_, _) => await actions.CommitTitleAsync(TitleEditor.Text ?? "");
        Grid.SetColumn(TitleEditor, 1);
        header.Children.Add(TitleEditor);

        static string WithShortcut(string label, string gesture) => string.IsNullOrWhiteSpace(gesture) ? label : $"{label} · {gesture}";
        static void SetHeaderTip(Control target, string tip, PlacementMode placement = PlacementMode.BottomEdgeAlignedRight)
        {
            ToolTip.SetTip(target, tip);
            Avalonia.Automation.AutomationProperties.SetName(target, tip);
            ToolTip.SetPlacement(target, placement);
            ToolTip.SetIsPointAtCenter(target, true);
        }

        ToolTip.SetPlacement(_markerHit, PlacementMode.BottomEdgeAlignedLeft);
        ToolTip.SetIsPointAtCenter(_markerHit, true);
        ToolTip.SetPlacement(TitleEditor, PlacementMode.BottomEdgeAlignedLeft);
        ToolTip.SetIsPointAtCenter(TitleEditor, true);
        ToolTip.SetPlacement(_activity, PlacementMode.BottomEdgeAlignedRight);
        ToolTip.SetIsPointAtCenter(_activity, true);

        _diagnoseButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.MedicineBoxOutlined),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = session.LastCommandExitCode is not null and not 0
        };
        SetHeaderTip(_diagnoseButton, Localization.Strings.T("Pane.Header.ExplainError"));
        _diagnoseButton.Click += async (_, _) => { actions.Activate(); await actions.ExplainErrorAsync(); };

        var findButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.SearchOutlined),
            VerticalAlignment = VerticalAlignment.Center
        };
        SetHeaderTip(findButton, WithShortcut(Localization.Strings.T("TerminalFind.Placeholder"), shortcutHint("terminal.search")));
        findButton.Click += (_, _) => { actions.Activate(); actions.Find(); };

        var splitRightButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.BorderHorizontalOutlined),
            VerticalAlignment = VerticalAlignment.Center
        };
        SetHeaderTip(splitRightButton, WithShortcut(Localization.Strings.T("Pane.Menu.SplitRight"), shortcutHint("pane.split-vertical")));
        splitRightButton.Click += async (_, _) => { actions.Activate(); await actions.SplitAsync("vertical"); };

        var splitDownButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.BorderVerticleOutlined),
            VerticalAlignment = VerticalAlignment.Center
        };
        SetHeaderTip(splitDownButton, WithShortcut(Localization.Strings.T("Pane.Menu.SplitDown"), shortcutHint("pane.split-horizontal")));
        splitDownButton.Click += async (_, _) => { actions.Activate(); await actions.SplitAsync("horizontal"); };

        var zoomButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(isZoomed ? AntDesignIconKind.FullscreenExitOutlined : AntDesignIconKind.FullscreenOutlined),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = canZoom || isZoomed
        };
        SetHeaderTip(zoomButton, Localization.Strings.T(isZoomed ? "Pane.Menu.Unzoom" : "Pane.Menu.Zoom"));
        zoomButton.Click += (_, _) => { actions.Activate(); actions.ToggleZoom(); };

        var menuButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.EllipsisOutlined),
            VerticalAlignment = VerticalAlignment.Center
        };
        SetHeaderTip(menuButton, Localization.Strings.T("Pane.MenuTip"));

        var closeButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.CloseOutlined),
            VerticalAlignment = VerticalAlignment.Center
        };
        SetHeaderTip(closeButton, WithShortcut(Localization.Strings.T("Pane.Menu.Close"), shortcutHint("session.close")));
        closeButton.Click += async (_, _) => await actions.CloseAsync();

        var quickButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = showHeaderActions,
            Children = { findButton, splitRightButton, splitDownButton, zoomButton, closeButton }
        };

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _diagnoseButton, quickButtons, menuButton }
        };
        foreach (var button in new[] { findButton, splitRightButton, splitDownButton, zoomButton, closeButton, menuButton })
        {
            button.Classes.Add("pane-action");
        }

        Grid.SetColumn(_activity, 2);
        header.Children.Add(_activity);
        UpdateActivity(session);
        UpdateProgress(session.ProgressState, session.ProgressValue);
        SizeChanged += (_, e) =>
        {
            _activity.IsVisible = e.NewSize.Width >= 380 && !string.IsNullOrEmpty(_activity.Text);
            UpdateProgressWidth();
        };
        Grid.SetColumn(headerActions, 3);
        header.Children.Add(headerActions);
        pane.Children.Add(headerChrome);

        Grid.SetRow(content, 1);
        pane.Children.Add(content);

        if (session.State == SessionStates.Exited)
        {
            var canResume = AgentResume.CanResume(session);
            // Built from the keys as they are bound now, and a key the user removed is not offered.
            var hintParts = new List<string>();
            void HintFor(string commandId, string labelKey)
            {
                var key = shortcutHint(commandId);
                if (key.Length > 0) hintParts.Add($"{key} {Localization.Strings.T(labelKey)}");
            }
            HintFor("pane.exited-restart", canResume ? "Pane.ExitKey.Rerun" : "Pane.ExitKey.Restart");
            if (canResume) HintFor("pane.exited-resume", "Pane.ExitKey.Resume");
            HintFor("pane.exited-close", "Pane.ExitKey.Close");
            var exitHint = string.Join(" · ", hintParts);
            // Says WHY the pane is still here -- a non-zero exit is kept on purpose by the default
            // "close on graceful exit" setting, which otherwise reads as "exit did nothing" -- and
            // offers the two ways out as buttons, not only as keys.
            var failed = session.ExitCode is not (0 or null);
            var banner = new TextBlock
            {
                Text = Localization.Strings.F("Pane.ExitedBanner", session.ExitCode?.ToString() ?? Localization.Strings.T("Pane.Menu.UnknownExit"), exitHint)
                    + (failed ? "\n" + Localization.Strings.T("Pane.KeptOnError") : ""),
                Classes = { failed ? "error" : "secondary" },
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            var restartButton = new Button { Content = Localization.Strings.T("Pane.Restart"), SizeType = CustomizableSizeType.Small };
            restartButton.Click += async (_, _) => await actions.RestartAsync(false);
            var closeExitedButton = new Button { Content = Localization.Strings.T("Pane.Close"), SizeType = CustomizableSizeType.Small, ButtonType = ButtonType.Text };
            closeExitedButton.Click += async (_, _) => await actions.CloseAsync();
            var bannerActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            if (canResume)
            {
                // Resuming continues the agent's conversation; it is what an agent pane wants most of the time.
                var resumeButton = new Button { Content = Localization.Strings.T("Pane.Resume"), SizeType = CustomizableSizeType.Small, ButtonType = ButtonType.Primary };
                resumeButton.Click += async (_, _) => await actions.RestartAsync(true);
                bannerActions.Children.Add(resumeButton);
            }
            bannerActions.Children.Add(restartButton);
            bannerActions.Children.Add(closeExitedButton);
            var footer = new DockPanel { Margin = new Thickness(8, 5), LastChildFill = true };
            DockPanel.SetDock(bannerActions, Dock.Right);
            footer.Children.Add(bannerActions);
            footer.Children.Add(banner);
            Grid.SetRow(footer, 2);
            pane.Children.Add(footer);
            ExitFooter = footer;
            Focusable = true;
            AddHandler(KeyDownEvent, async (_, e) =>
            {
                // The inline title editor owns Enter/Escape while it is open. Tunneling reaches this
                // pane handler first, so without the guard Enter restarts the exited session (and
                // Escape closes it) instead of committing or cancelling the rename.
                if (TitleEditor.IsFocused) return;
                switch (exitedPaneAction(e.Key, e.KeyModifiers))
                {
                    case "pane.exited-resume": e.Handled = true; await actions.RestartAsync(true); break;
                    case "pane.exited-restart": e.Handled = true; await actions.RestartAsync(false); break;
                    case "pane.exited-close": e.Handled = true; await actions.CloseAsync(); break;
                }
            }, RoutingStrategies.Tunnel);
        }

        var menu = new ContextMenu();
        var copyItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Copy"), Icon = ThemeTokens.Icon(AntDesignIconKind.CopyOutlined) };
        copyItem.Click += async (_, _) => { actions.Activate(); await actions.CopyAsync(); };
        var pasteItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Paste"), Icon = ThemeTokens.Icon(AntDesignIconKind.SnippetsOutlined) };
        pasteItem.Click += async (_, _) => { actions.Activate(); await actions.PasteAsync(); };
        var clearItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.ClearScreen"), Icon = ThemeTokens.Icon(AntDesignIconKind.ClearOutlined) };
        clearItem.Click += (_, _) => { actions.Activate(); actions.ClearScreen(); };
        TerminalCommandBlock? ResolveBlock()
        {
            if (ContentControl is TerminalControl control && control.Terminal is { } terminal && _lastPressed is { } pressed
                && this.TranslatePoint(pressed, control) is { } local)
                return TerminalCommandBlocks.BlockAt(terminal, control.BufferRowAtY(local.Y));
            if (ContentControl is TerminalControl fallback && fallback.Terminal is { } xt)
                return TerminalCommandBlocks.BlockAt(xt);
            return null;
        }
        var copyLastOutputItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.CopyLastOutput"), Icon = ThemeTokens.Icon(AntDesignIconKind.CopyOutlined) };
        copyLastOutputItem.Click += async (_, _) => { actions.Activate(); await actions.CopyBlockOutputAsync(ResolveBlock()); };
        var copyCommandAndOutputItem = new MenuItem { Header = Localization.Strings.T("Block.CopyCommandAndOutput"), Icon = ThemeTokens.Icon(AntDesignIconKind.CopyOutlined) };
        copyCommandAndOutputItem.Click += async (_, _) => { actions.Activate(); await actions.CopyBlockCommandAndOutputAsync(ResolveBlock()); };
        var rerunLastItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.RerunLastCommand"), Icon = ThemeTokens.Icon(AntDesignIconKind.ReloadOutlined) };
        rerunLastItem.Click += async (_, _) => { actions.Activate(); await actions.RerunBlockCommandAsync(ResolveBlock()); };
        var viewBlockItem = new MenuItem { Header = Localization.Strings.T("Block.OpenInViewer"), Icon = ThemeTokens.Icon(AntDesignIconKind.EyeOutlined) };
        viewBlockItem.Click += async (_, _) => { actions.Activate(); await actions.ViewBlockOutputAsync(ResolveBlock()); };
        var explainErrorItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.ExplainError"), Icon = ThemeTokens.Icon(AntDesignIconKind.MedicineBoxOutlined) };
        explainErrorItem.Click += async (_, _) => { actions.Activate(); await actions.ExplainErrorAsync(); };
        var findItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Find"), Icon = ThemeTokens.Icon(AntDesignIconKind.SearchOutlined) };
        findItem.Click += (_, _) => { actions.Activate(); actions.Find(); };
        var renameItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Rename"), Icon = ThemeTokens.Icon(AntDesignIconKind.EditOutlined) };
        renameItem.Click += (_, _) => actions.BeginTitleEdit();
        var splitRight = new MenuItem { Header = Localization.Strings.T("Pane.Menu.SplitRight"), Icon = ThemeTokens.Icon(AntDesignIconKind.BorderHorizontalOutlined) };
        splitRight.Click += async (_, _) => { actions.Activate(); await actions.SplitAsync("vertical"); };
        var splitDown = new MenuItem { Header = Localization.Strings.T("Pane.Menu.SplitDown"), Icon = ThemeTokens.Icon(AntDesignIconKind.BorderVerticleOutlined) };
        splitDown.Click += async (_, _) => { actions.Activate(); await actions.SplitAsync("horizontal"); };
        var duplicateItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Duplicate"), Icon = ThemeTokens.Icon(AntDesignIconKind.SwitcherOutlined) };
        duplicateItem.Click += async (_, _) => { actions.Activate(); await actions.DuplicateAsync(); };
        var moveMenu = new MenuItem { Header = Localization.Strings.T("Pane.Menu.MoveToWorkspace"), Icon = ThemeTokens.Icon(AntDesignIconKind.ExportOutlined) };
        foreach (var (workspaceId, workspaceName) in actions.MoveTargets())
        {
            var target = new MenuItem { Header = workspaceName };
            target.Click += async (_, _) => { actions.Activate(); await actions.MoveToWorkspaceAsync(workspaceId); };
            moveMenu.Items.Add(target);
        }
        if (moveMenu.Items.Count > 0) moveMenu.Items.Add(new AtomUI.Desktop.Controls.MenuSeparator());
        var newWorkspaceItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.SplitToNewWorkspace") };
        newWorkspaceItem.Click += async (_, _) => { actions.Activate(); await actions.MoveToWorkspaceAsync(null); };
        moveMenu.Items.Add(newWorkspaceItem);
        var zoomItem = new MenuItem
        {
            Header = Localization.Strings.T(isZoomed ? "Pane.Menu.Unzoom" : "Pane.Menu.Zoom"),
            Icon = ThemeTokens.Icon(isZoomed ? AntDesignIconKind.FullscreenExitOutlined : AntDesignIconKind.FullscreenOutlined)
        };
        zoomItem.Click += (_, _) => { actions.Activate(); actions.ToggleZoom(); };
        var exportItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.ExportOutput"), Icon = ThemeTokens.Icon(AntDesignIconKind.SaveOutlined) };
        exportItem.Click += async (_, _) => { actions.Activate(); await actions.ExportOutputAsync(); };
        var restartItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Restart"), Icon = ThemeTokens.Icon(AntDesignIconKind.ReloadOutlined) };
        restartItem.Click += async (_, _) => await actions.RestartAsync(false);
        var closeItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Close"), IsDanger = true, Icon = ThemeTokens.Icon(AntDesignIconKind.CloseOutlined) };
        closeItem.Click += async (_, _) => await actions.CloseAsync();

        var markerMenu = new MenuItem { Header = Localization.Strings.T("Pane.Menu.MarkerColor"), Icon = ThemeTokens.Icon(AntDesignIconKind.BgColorsOutlined) };
        var markerChoices = new (string Hex, string ColorHex)[]
        {
            ("", "#888888"), ("#7C8CFF", "#7C8CFF"), ("#45C97A", "#45C97A"), ("#E5C07B", "#E5C07B"),
            ("#E06C75", "#E06C75"), ("#C678DD", "#C678DD"), ("#56B6C2", "#56B6C2"), ("#4FB3D9", "#4FB3D9")
        };
        var dotGeometry = Geometry.Parse("M 5,0 A 5,5 0 1 1 4.99,0 Z");
        foreach (var (hex, preview) in markerChoices)
        {
            var item = new MenuItem
            {
                Header = string.IsNullOrEmpty(hex) ? Localization.Strings.T("Settings.CjkFontDefault") : hex,
                Icon = new PathIcon { Data = dotGeometry, Width = 10, Height = 10, Foreground = new SolidColorBrush(Color.Parse(preview)) }
            };
            item.Click += (_, _) => _marker.Background = new SolidColorBrush(actions.SetMarker(hex));
            markerMenu.Items.Add(item);
        }

        menu.Opening += (_, _) =>
        {
            var block = ResolveBlock();
            copyLastOutputItem.IsVisible = block is { OutputText.Length: > 0 };
            copyCommandAndOutputItem.IsVisible = block is not null;
            rerunLastItem.IsVisible = !string.IsNullOrWhiteSpace(block?.CommandText);
            viewBlockItem.IsVisible = block is not null;
        };
        var menuItems = new List<object> { copyItem, pasteItem, clearItem, copyLastOutputItem, copyCommandAndOutputItem, rerunLastItem, viewBlockItem, explainErrorItem, findItem, new AtomUI.Desktop.Controls.MenuSeparator(), renameItem };
        _restoreTitleItem = new MenuItem
        {
            Header = Localization.Strings.T("Pane.Menu.RestoreTitle"),
            Icon = ThemeTokens.Icon(AntDesignIconKind.UndoOutlined),
            IsVisible = session.TitleSource == "manual"
        };
        _restoreTitleItem.Click += async (_, _) => await actions.RestoreTitleAsync();
        menuItems.Add(_restoreTitleItem);
        menuItems.AddRange(new object[] { markerMenu, splitRight, splitDown, duplicateItem, moveMenu, zoomItem, exportItem, new AtomUI.Desktop.Controls.MenuSeparator(), restartItem });
        if (AgentResume.CanResume(session))
        {
            var resumeItem = new MenuItem { Header = Localization.Strings.T("Pane.Menu.Resume"), Icon = ThemeTokens.Icon(AntDesignIconKind.HistoryOutlined) };
            resumeItem.Click += async (_, _) => await actions.RestartAsync(true);
            menuItems.Add(resumeItem);
        }
        menuItems.Add(closeItem);
        menu.ItemsSource = menuItems;
        ContextMenu = menu;
        menuButton.Click += (_, _) => { actions.Activate(); menu.Open(this); };
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _lastPressed = e.GetPosition(this);
            actions.Activate();
            if (session.State == SessionStates.Exited && e.Source is Visual source
                && source != TitleEditor && !TitleEditor.IsVisualAncestorOf(source)
                && source != headerActions && !headerActions.IsVisualAncestorOf(source))
            {
                Focus();
            }
        }, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, _) => actions.Activate(), RoutingStrategies.Bubble);
    }

    public Grid HostGrid => (Grid)Child!;
    /// <summary>The exit banner and its actions, when the session has exited.</summary>
    public Control? ExitFooter { get; private set; }
}
