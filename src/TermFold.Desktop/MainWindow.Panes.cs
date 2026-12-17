using System.Text.Json;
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
using Avalonia.Threading;
using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Desktop.Controls;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, Border> _paneBorders = [];
    private readonly Dictionary<string, Grid> _terminalHosts = [];
    private readonly Dictionary<string, LineEdit> _paneTitles = [];
    private readonly SemaphoreSlim _createLock = new(1, 1);
    private string _workspaceKey = "";
    private readonly HashSet<string> _committingTitles = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _renderLock = new(1, 1);

    private async Task ApplyTilingPresetAsync(string preset)
    {
        var ids = PaneLayout.SessionIds(_layout.Panes).ToList();
        if (ids.Count <= 1) { Notice(Localization.Strings.T("Layout.NeedTwoPanes")); return; }
        _layout.Panes = BuildTiledTree(ids, preset);
        SaveLayout();
        RenderNavigation();
        await RenderWorkspaceAsync();
        FocusActiveTerminal();
    }

    private static PaneNode BuildTiledTree(IReadOnlyList<string> ids, string preset)
    {
        if (ids.Count == 1) return PaneLayout.Single(ids[0]);
        if (preset == "tall")
        {
            return new PaneNode { Orientation = "vertical", Ratio = 0.6, First = PaneLayout.Single(ids[0]), Second = ChainStack(ids.Skip(1).ToList(), "horizontal") };
        }
        if (preset == "fat")
        {
            return new PaneNode { Orientation = "horizontal", Ratio = 0.6, First = PaneLayout.Single(ids[0]), Second = ChainStack(ids.Skip(1).ToList(), "vertical") };
        }
        return BuildGridTree(ids, vertical: true);
    }

    private static PaneNode ChainStack(IReadOnlyList<string> ids, string orientation)
    {
        if (ids.Count == 1) return PaneLayout.Single(ids[0]);
        var ratio = Math.Clamp(1.0 / ids.Count, 0.1, 0.9);
        return new PaneNode { Orientation = orientation, Ratio = ratio, First = PaneLayout.Single(ids[0]), Second = ChainStack(ids.Skip(1).ToList(), orientation) };
    }

    private static PaneNode BuildGridTree(IReadOnlyList<string> ids, bool vertical)
    {
        if (ids.Count == 1) return PaneLayout.Single(ids[0]);
        var mid = ids.Count / 2;
        return new PaneNode
        {
            Orientation = vertical ? "vertical" : "horizontal",
            Ratio = 0.5,
            First = BuildGridTree(ids.Take(mid).ToList(), !vertical),
            Second = BuildGridTree(ids.Skip(mid).ToList(), !vertical)
        };
    }

    internal async Task SaveLayoutTemplateDialogAsync()
    {
        var count = Math.Max(1, PaneLayout.SessionIds(_layout.Panes).Count());
        var d = new FormDialog(Localization.Strings.T("Layout.SaveTitle"), 480);
        var name = d.Text(Localization.Strings.T("Layout.NameLabel"), Localization.Strings.F("Layout.DefaultName", count));
        var preset = d.Select(Localization.Strings.T("Layout.PresetLabel"), new[] { "grid", "tall", "fat" }, 0);
        d.Actions(() =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException(Localization.Strings.T("Layout.NameRequired"));
            var presetName = preset.SelectedIndex switch { 1 => "tall", 2 => "fat", _ => "grid" };
            _settings.LayoutTemplates.Add(new LayoutTemplate { Name = name.Text.Trim(), Preset = presetName, PaneCount = Math.Clamp(count, 1, 8) });
            _store.SaveSettings(_settings);
            Notice(Localization.Strings.F("Layout.SavedNotice", name.Text.Trim()));
            return Task.CompletedTask;
        });
        await d.ShowDialog<bool>(this);
    }

    internal async Task ApplyLayoutTemplateDialogAsync()
    {
        if (Project is null) { Notice(Localization.Strings.T("Notice.SelectProjectFirst")); return; }
        if (_settings.LayoutTemplates.Count == 0) { Notice(Localization.Strings.T("Layout.NoneNotice")); return; }
        var d = new FormDialog(Localization.Strings.T("Layout.ApplyTitle"), 480);
        var picker = d.Select(Localization.Strings.T("Layout.SelectLabel"), _settings.LayoutTemplates.Select(t => Localization.Strings.F("Layout.ItemFmt", t.Name, t.PaneCount, t.Preset)), 0);
        var delete = new Button { Content = Localization.Strings.T("Layout.DeleteBtn"), IsDanger = true, HorizontalAlignment = HorizontalAlignment.Left };
        delete.Click += (_, _) =>
        {
            if (_settings.LayoutTemplates.Count == 0) return;
            var idx = Math.Clamp(picker.SelectedIndex, 0, _settings.LayoutTemplates.Count - 1);
            var removed = _settings.LayoutTemplates[idx];
            _settings.LayoutTemplates.RemoveAt(idx);
            _store.SaveSettings(_settings);
            Notice(Localization.Strings.F("Layout.DeletedNotice", removed.Name));
            d.Close(false);
        };
        d.Add(delete);
        d.Actions(async () =>
        {
            var tpl = _settings.LayoutTemplates[Math.Clamp(picker.SelectedIndex, 0, _settings.LayoutTemplates.Count - 1)];
            await CreateShellAsync(newWorkspace: true);
            for (var i = 1; i < tpl.PaneCount; i++)
            {
                await CreateShellAsync("vertical");
            }
            if (tpl.PaneCount > 1) await ApplyTilingPresetAsync(tpl.Preset);
        }, Localization.Strings.T("Layout.ApplyBtn"));
        await d.ShowDialog<bool>(this);
    }
    private void NormalizePanes()
    {
        var valid = _sessions.Where(s => s.ProjectId == _layout.SelectedProjectId).Select(s => s.Id).ToHashSet();
        // Older layouts stored a primary and an optional secondary terminal.
        if (_layout.Panes is null && _layout.SelectedSessionId is {} selected && valid.Contains(selected))
        {
            _layout.Panes = PaneLayout.Single(selected);
            if (_layout.SecondarySessionId is {} secondary && secondary != selected && valid.Contains(secondary))
                _layout.Panes = PaneLayout.Split(_layout.Panes, selected, secondary, _layout.SplitOrientation);
        }
        _layout.Panes = PaneLayout.Normalize(_layout.Panes, valid);
        var visible = PaneLayout.SessionIds(_layout.Panes).ToList();
        if (!visible.Contains(_layout.SelectedSessionId!)) _layout.SelectedSessionId = visible.FirstOrDefault();
        _layout.SecondarySessionId = visible.FirstOrDefault(id => id != _layout.SelectedSessionId);
    }

    private async Task SelectSessionAsync(SessionInfo session)
    {
        if (session.ProjectId is not { } projectId) return;
        var owner = _layout.WorkspaceTabs.FirstOrDefault(w => w.ProjectId == projectId && PaneLayout.SessionIds(w.Panes).Contains(session.Id));
        if (owner is null) BeginWorkspace(projectId, session.Id, session.Name);
        else if (owner.Id != _layout.SelectedWorkspaceId)
        {
            SaveWorkspaceSnapshot(); WorkspaceLayout.Select(_layout, owner, projectId);
        }
        _layout.SelectedSessionId = session.Id;
        _unreadSessions.Remove(session.Id);
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
        await RefreshGitStatusAsync(force: true);
    }

    private void ActivatePane(string id)
    {
        var cleared = _unreadSessions.Remove(id);
        if (_layout.SelectedSessionId == id)
        {
            RememberPane(id);
            if (cleared) RenderNavigation();
            return;
        }
        _layout.SelectedSessionId = id;
        RememberPane(id);
        SaveLayout(); RenderNavigation(); UpdatePaneHighlights();
        _ = RefreshGitStatusAsync(force: true);
    }

    private readonly HashSet<string> _shownPanes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _shownExits = new(StringComparer.Ordinal);

    private void UpdatePaneHighlights()
    {
        // Classes keep the border brush on DynamicResource, so switching themes cannot leave stale colors.
        UpdateCursorBlink();
        foreach (var (id, border) in _paneBorders)
        {
            if (id == _layout.SelectedSessionId) border.Classes.Add("active");
            else border.Classes.Remove("active");
        }
    }

    private void UpdatePaneHeaders()
    {
        foreach (var (id, border) in _paneBorders)
        {
            if (border is not Controls.TerminalPaneView paneView) continue;
            if (_sessions.FirstOrDefault(s => s.Id == id) is not { } session) continue;
            var (_, statusTip) = PaneStatusAppearance(session);
            paneView.UpdateHeader(session, DisplayPaneTitle(session), PaneMarkerColor(id), statusTip);
        }
    }

    private void CloseExitedPane(string id)
    {
        WorkspaceLayout.RemoveSession(_layout, id);
        ReleaseTerminal(id);
        _workspaceKey = ""; SaveLayout();
        _ = RefreshGitStatusAsync(force: true);
    }
    /// <summary>The pane title is itself the inline editor, so editing never jumps or resizes.</summary>
    internal void BeginPaneTitleEdit(string? sessionId)
    {
        if (sessionId is null || !_paneTitles.TryGetValue(sessionId, out var editor)) return;
        editor.Focus(); editor.SelectAll();
    }
    private static string DisplayPaneTitle(SessionInfo session)
    {
        if (session.TitleSource == "manual" || string.IsNullOrWhiteSpace(session.OscTitle))
            return session.Name;
        var osc = session.OscTitle.Trim();
        var exe = session.Launch.Executable;
        // ConPTY/shells emit their full executable path as the initial OSC title; keep the friendly session name instead.
        if (!string.IsNullOrWhiteSpace(exe)
            && (string.Equals(osc, exe, StringComparison.OrdinalIgnoreCase)
                || (Path.IsPathFullyQualified(osc) && string.Equals(Path.GetFileName(osc), Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase))))
        {
            return session.Name;
        }
        return osc;
    }

    private static (Color Color, string Tip) PaneStatusAppearance(SessionInfo session)
    {
        if (session.State == SessionStates.Exited)
        {
            return session.ExitCode is 0 or null
                ? (Color.Parse("#6B7280"), Localization.Strings.T("Pane.Status.ExitedOk"))
                : (Color.Parse("#EF4444"), Localization.Strings.F("Pane.Status.ExitedErr", session.ExitCode ?? -1));
        }
        if (session.AgentState == AgentStates.Working)
            return (Color.Parse("#3B82F6"), Localization.Strings.T("Pane.Status.Working"));
        if (session.AgentState == AgentStates.Blocked)
            return (Color.Parse("#F59E0B"), Localization.Strings.T("Pane.Status.Blocked"));
        if (session.LastCommandExitCode is { } code and not 0)
            return (Color.Parse("#EF4444"), Localization.Strings.F("Pane.Status.FailedCmd", code));
        if (session.AgentState == AgentStates.Idle)
            return (Color.Parse("#22C55E"), Localization.Strings.T("Pane.Status.Idle"));
        return (Color.Parse("#6B7280"), Localization.Strings.T("Pane.Status.Unknown"));
    }

    private void CancelPaneTitleEdit(string sessionId)
    {
        if (!_paneTitles.TryGetValue(sessionId, out var editor)) return;
        if (_sessions.FirstOrDefault(session => session.Id == sessionId) is { } session)
            editor.Text = DisplayPaneTitle(session);
        FocusActiveTerminal();
    }
    internal async Task CommitPaneTitleAsync(string sessionId, TextBox editor)
    {
        if (!_committingTitles.Add(sessionId)) return;
        try
        {
            var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
            if (session is null) return;
            var name = editor.Text?.Trim();
            var shown = DisplayPaneTitle(session);
            if (name is { Length: > DisplayNames.MaxLength })
            {
                Notice(Localization.Strings.F("Name.TooLongErr", DisplayNames.MaxLength), true);
                editor.Text = shown;
                return;
            }
            if (string.IsNullOrWhiteSpace(name) || name == shown)
            {
                editor.Text = shown;
                return;
            }
            await Guard(async () => { await _client.RenameAsync(sessionId, name, "manual"); await RefreshAsync(); });
        }
        finally { _committingTitles.Remove(sessionId); }
    }    private void FocusActiveTerminal()
    {
        if (_layout.SelectedSessionId is not {} id) return;
        if (_terminals.TryGetValue(id, out var terminal)) terminal.Focus();
        else if (_paneBorders.TryGetValue(id, out var border)) border.Focus();
    }

    private async Task RenderWorkspaceAsync()
    {
        await _renderLock.WaitAsync();
        try { await RenderWorkspaceCoreAsync(); }
        catch { _workspaceKey = ""; throw; }
        finally { _renderLock.Release(); }
    }

    private string? _zoomedSessionId;

    internal void TogglePaneZoom()
    {
        if (_zoomedSessionId is not null)
        {
            _zoomedSessionId = null;
        }
        else if (_layout.SelectedSessionId is { } id && PaneLayout.SessionIds(_layout.Panes).Count() > 1)
        {
            _zoomedSessionId = id;
        }
        else
        {
            return;
        }
        _ = RenderWorkspaceAsync();
    }

    private async Task RenderWorkspaceCoreAsync()
    {
        NormalizePanes();
        C<StackPanel>("Welcome").IsVisible = _layout.Panes is null;
        var visibleIds = PaneLayout.SessionIds(_layout.Panes).ToHashSet();
        if (_zoomedSessionId is { } z && (!visibleIds.Contains(z) || visibleIds.Count <= 1))
            _zoomedSessionId = null;
        var key = JsonSerializer.Serialize(_layout.Panes, DesktopJsonContext.Instance.PaneNode) + $"|z:{_zoomedSessionId}|h:{_settings.ShowPaneHeaderActions}|hs:{_settings.HideSinglePaneHeader}|" + string.Join('|', visibleIds
            .Select(id => { var s = _sessions.First(s => s.Id == id); return $"{id}:{s.Pid == 0}:{(s.State == SessionStates.Exited ? SessionStates.Exited : "live")}:{s.RestoredFromState}"; }));
        if (_workspaceKey == key) { UpdatePaneHighlights(); UpdatePaneHeaders(); return; }
        _workspaceKey = key;
        var area = C<Grid>("TerminalArea");
        foreach (var id in _terminals.Keys.Where(id => !visibleIds.Contains(id)).ToList()) ReleaseTerminal(id);
        _paneBorders.Clear();
        _paneTitles.Clear();
        area.Children.Clear(); area.ColumnDefinitions = new ColumnDefinitions("*"); area.RowDefinitions = new RowDefinitions("*");
        if (_layout.Panes is null) return;
        var rootNode = _zoomedSessionId is { } zoomed ? new PaneNode { SessionId = zoomed } : _layout.Panes;
        area.Children.Add(await BuildPaneAsync(rootNode));
        UpdatePaneHighlights();
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var id in visibleIds)
            {
                if (_terminals.TryGetValue(id, out var term))
                {
                    term.InvalidateVisual();
                    if (term.Terminal is { Cols: > 1, Rows: > 0 } xt
                        && _connections.TryGetValue(id, out var conn)
                        && _sessions.FirstOrDefault(s => s.Id == id) is { } s
                        && (s.Columns != xt.Cols || s.Rows != xt.Rows))
                    {
                        conn.Resize(xt.Cols, xt.Rows);
                    }
                }
            }
            FocusActiveTerminal();
        }, DispatcherPriority.Loaded);
    }

    private async Task<Control> BuildPaneAsync(PaneNode node)
    {
        if (node.SessionId is {} id)
        {
            var session = _sessions.First(s => s.Id == id);
            var (_, statusTip) = PaneStatusAppearance(session);
            Control content = session.Pid == 0
                ? new TextBlock { Text = Localization.Strings.T("Pane.HistoryPlaceholder"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Classes = { "secondary" }, LineHeight = 26 }
                : await GetTerminalAsync(session);
            // Keep the terminal control and PTY attachment alive across layout redraws.
            if (_terminalHosts.TryGetValue(id, out var previousHost)) previousHost.Children.Remove(content);

            var multiPane = PaneLayout.SessionIds(_layout.Panes).Count() > 1;
            var paneView = new TerminalPaneView(
                session,
                DisplayPaneTitle(session),
                PaneMarkerColor(id),
                statusTip,
                id == _layout.SelectedSessionId,
                id == _zoomedSessionId,
                multiPane,
                showHeader: !(_settings.HideSinglePaneHeader && !multiPane),
                _settings.ShowPaneHeaderActions,
                cmdId => _shortcuts.TryGetValue(cmdId, out var g) ? ShortcutMap.Format(g.Key, g.Modifiers) : "",
                content,
                new TerminalPaneActions(
                    Activate: () => ActivatePane(id),
                    CycleMarker: () => CyclePaneMarker(id),
                    SetMarker: hex => SetPaneMarker(id, hex),
                    CommitTitleAsync: _ => Guard(() => _paneTitles.TryGetValue(id, out var ed) ? CommitPaneTitleAsync(id, ed) : Task.CompletedTask),
                    CancelTitleEdit: () => CancelPaneTitleEdit(id),
                    BeginTitleEdit: () => BeginPaneTitleEdit(id),
                    RestoreTitleAsync: () => Guard(async () => { await _client.RenameAsync(id, session.Name, "osc"); await RefreshAsync(); }),
                    SplitAsync: orientation => Guard(() => CreateShellAsync(orientation)),
                    CopyAsync: () => Guard(async () => { if (_terminals.TryGetValue(id, out var t)) await t.CopyAsync(); }),
                    PasteAsync: () => Guard(() => PasteIntoSessionAsync(id)),
                    DuplicateAsync: () => Guard(DuplicateSessionAsync),
                    Find: OpenTerminalFind,
                    ToggleZoom: TogglePaneZoom,
                    ExportOutputAsync: () => Guard(() => ExportTerminalOutputAsync(id)),
                    RestartAsync: resume => Guard(() => RestartSessionAsync(id, resume)),
                    CloseAsync: () => Guard(() => CloseSessionAsync(id))));

            // A pane fades in the first time it appears (new, split, or a workspace switch), and its exit
            // banner the first time the session is seen exited; layout redraws rebuild views without replaying.
            if (_shownPanes.Add(id)) _ = new AtomUI.Animations.FadeInMotion().PlayAsync(paneView);
            if (paneView.ExitFooter is { } footer && _shownExits.Add(id))
                _ = new AtomUI.Animations.MoveDownInMotion().PlayAsync(footer);
            if (session.State != SessionStates.Exited) _shownExits.Remove(id);
            _paneBorders[id] = paneView;
            _paneTitles[id] = paneView.TitleEditor;
            if (content is TerminalControl) _terminalHosts[id] = paneView.HostGrid;
            return paneView;
        }
        var vertical = node.Orientation == "vertical";
        var grid = new Grid();
        var firstLength = new GridLength(node.Ratio, GridUnitType.Star);
        var secondLength = new GridLength(1 - node.Ratio, GridUnitType.Star);
        if (vertical)
            grid.ColumnDefinitions = new ColumnDefinitions { new(firstLength), new(new GridLength(6)), new(secondLength) };
        else
            grid.RowDefinitions = new RowDefinitions { new(firstLength), new(new GridLength(6)), new(secondLength) };

        var first = await BuildPaneAsync(node.First!);
        var second = await BuildPaneAsync(node.Second!);
        if (vertical) Grid.SetColumn(second, 2); else Grid.SetRow(second, 2);
        grid.Children.Add(first); grid.Children.Add(second);
        var splitter = new GridSplitter {
            ResizeDirection = vertical ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        if (vertical) Grid.SetColumn(splitter, 1); else Grid.SetRow(splitter, 1);
        // GridSplitter handles pointer events itself; observe release after its drag handler.
        splitter.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            var a = vertical ? grid.ColumnDefinitions[0].ActualWidth : grid.RowDefinitions[0].ActualHeight;
            var b = vertical ? grid.ColumnDefinitions[2].ActualWidth : grid.RowDefinitions[2].ActualHeight;
            if (a + b > 0) { node.Ratio = Math.Clamp(a / (a + b), 0.1, 0.9); SaveLayout(); }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        grid.Children.Add(splitter);
        return grid;
    }

    private async Task SinglePaneAsync()
    {
        _layout.Panes = Session is {} session ? PaneLayout.Single(session.Id) : null;
        _layout.SecondarySessionId = null;
        SaveLayout(); await RenderWorkspaceAsync();
    }

    private void AdjustActiveSplit(Key direction)
    {
        if (_layout.Panes is null || _layout.SelectedSessionId is not { } active) return;
        var orientation = direction is Key.Left or Key.Right ? "vertical" : "horizontal";
        PaneNode? Find(PaneNode? node)
        {
            if (node is null || node.SessionId is not null || !PaneLayout.SessionIds(node).Contains(active)) return null;
            return Find(node.First) ?? Find(node.Second) ?? (node.Orientation == orientation ? node : null);
        }
        var split = Find(_layout.Panes);
        if (split is null) return;
        split.Ratio = Math.Clamp(split.Ratio + (direction is Key.Right or Key.Down ? 0.05 : -0.05), 0.1, 0.9);
        _workspaceKey = ""; SaveLayout(); _ = RenderWorkspaceAsync();
    }

    private void MovePaneFocus(Key direction)
    {
        if (_layout.SelectedSessionId is not {} id || !_paneBorders.TryGetValue(id, out var current)) return;
        Point Center(Border b) => b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), this) ?? default;
        var origin = Center(current);
        var target = _paneBorders.Where(p => p.Key != id).Select(p => (p.Key, Center: Center(p.Value)))
            .Where(p => direction switch
            {
                Key.Left => p.Center.X < origin.X - 1, Key.Right => p.Center.X > origin.X + 1,
                Key.Up => p.Center.Y < origin.Y - 1, _ => p.Center.Y > origin.Y + 1
            })
            .OrderBy(p => Math.Pow(p.Center.X - origin.X, 2) + Math.Pow(p.Center.Y - origin.Y, 2)).FirstOrDefault();
        if (target.Key is not null) { ActivatePane(target.Key); FocusActiveTerminal(); }
    }
}
