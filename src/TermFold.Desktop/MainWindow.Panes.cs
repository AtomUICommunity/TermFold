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
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Desktop.Controls;
using TermFold.Protocol;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, Border> _paneBorders = [];
    private readonly Dictionary<PaneNode, Grid> _splitGrids = new(ReferenceEqualityComparer.Instance);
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
        if (Project is not { } project || _layout.Panes is null) { Notice(Localization.Strings.T("Notice.SelectProjectFirst")); return; }
        // The template keeps the whole tree: where each split is, how big, and what each pane runs where.
        var tree = LayoutTemplates.Capture(_layout.Panes, project.Directory, DescribePaneLaunch);
        var count = LayoutTemplates.Panes(tree).Count();
        if (tree is null || count == 0) { Notice(Localization.Strings.T("Layout.NothingToSave")); return; }
        var d = new FormDialog(Localization.Strings.T("Layout.SaveTitle"), 520);
        var name = d.Text(Localization.Strings.T("Layout.NameLabel"), WorkspaceLayout.Current(_layout)?.Name ?? Localization.Strings.F("Layout.DefaultName", count));
        d.Note(Localization.Strings.T("Layout.SaveNote") + "\n" + DescribeTemplate(tree));
        d.Actions(() =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException(Localization.Strings.T("Layout.NameRequired"));
            var template = new LayoutTemplate { Name = name.Text.Trim(), Tree = tree, PaneCount = count };
            // Saving under an existing name replaces that template, so re-saving after a change does not duplicate it.
            _settings.LayoutTemplates.RemoveAll(t => string.Equals(t.Name, template.Name, StringComparison.CurrentCultureIgnoreCase));
            _settings.LayoutTemplates.Add(template);
            SaveSettings();
            Notice(Localization.Strings.F("Layout.SavedNotice", template.Name));
            return Task.CompletedTask;
        });
        await d.ShowDialog<bool>(this);
    }

    private LayoutPaneLaunch? DescribePaneLaunch(string sessionId)
    {
        if (_sessions.FirstOrDefault(s => s.Id == sessionId) is not { } session) return null;
        var launch = session.Launch;
        var tool = _tools.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Executable)
            && (string.Equals(t.Executable, launch.Executable, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(t.Executable), Path.GetFileNameWithoutExtension(launch.Executable), StringComparison.OrdinalIgnoreCase)));
        return new LayoutPaneLaunch(tool?.Id, launch.Executable, launch.Arguments, session.WorkingDirectory, session.TitleSource == "manual" ? session.Name : null);
    }

    private string DescribeTemplate(LayoutTemplateNode? tree) => string.Join("\n", LayoutTemplates.Panes(tree).Select(pane =>
    {
        var program = _tools.FirstOrDefault(t => t.Id == pane.ToolId)?.Name ?? Path.GetFileName(pane.Executable ?? "?");
        var command = string.Join(' ', new[] { program }.Concat(pane.Arguments));
        return $"• {command}" + (pane.RelativeDirectory.Length > 0 ? $"  ({pane.RelativeDirectory})" : "");
    }));

    internal async Task ApplyLayoutTemplateDialogAsync()
    {
        if (Project is not { } project) { Notice(Localization.Strings.T("Notice.SelectProjectFirst")); return; }
        var d = new FormDialog(Localization.Strings.T("Layout.ApplyTitle"), 560);
        var templates = _settings.LayoutTemplates.ToList();
        ChoiceField? picker = null;
        TextBlock? preview = null;
        if (templates.Count > 0)
        {
            picker = d.Select(Localization.Strings.T("Layout.SelectLabel"), templates.Select(t => Localization.Strings.F("Layout.ItemFmt", t.Name, t.PaneCount)), 0);
            // An imported template starts programs: the list shows which before anything runs.
            preview = d.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "secondary" } });
            void ShowPreview()
            {
                var t = templates[Math.Clamp(picker.SelectedIndex, 0, templates.Count - 1)];
                preview.Text = Localization.Strings.T("Layout.WillStart") + "\n" + (t.Tree is null
                    ? Localization.Strings.F("Layout.LegacyPreview", t.PaneCount, t.Preset)
                    : DescribeTemplate(t.Tree));
            }
            picker.SelectionChanged += (_, _) => ShowPreview();
            ShowPreview();
        }
        else d.Note(Localization.Strings.T("Layout.NoneNotice"));

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (templates.Count > 0)
        {
            var delete = new Button { Content = Localization.Strings.T("Layout.DeleteBtn"), IsDanger = true };
            delete.Click += (_, _) =>
            {
                var idx = Math.Clamp(picker!.SelectedIndex, 0, templates.Count - 1);
                var removed = templates[idx];
                _settings.LayoutTemplates.RemoveAll(t => t.Id == removed.Id);
                SaveSettings();
                Notice(Localization.Strings.F("Layout.DeletedNotice", removed.Name));
                d.Close(false);
            };
            var export = new Button { Content = Localization.Strings.T("Layout.ExportBtn") };
            export.Click += async (_, _) => await Guard(async () =>
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = Localization.Strings.T("Layout.ExportBtn"), SuggestedFileName = "termfold-layouts.json", DefaultExtension = "json",
                    FileTypeChoices = [new FilePickerFileType(Localization.Strings.T("Transfer.FilterJson")) { Patterns = ["*.json"] }]
                });
                if (file?.TryGetLocalPath() is not { } path) return;
                await LayoutTemplates.ExportAsync(path, templates);
                Notice(Localization.Strings.F("Layout.ExportedNotice", templates.Count));
            });
            tools.Children.Add(delete);
            tools.Children.Add(export);
        }
        var import = new Button { Content = Localization.Strings.T("Layout.ImportBtn") };
        import.Click += async (_, _) => await Guard(async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Localization.Strings.T("Layout.ImportBtn"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Localization.Strings.T("Transfer.FilterJson")) { Patterns = ["*.json"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            IReadOnlyList<LayoutTemplate> imported;
            try { imported = await LayoutTemplates.ImportAsync(path); }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
            {
                Notice(() => Localization.Strings.F("Layout.ImportFailed", ex.Message), true);
                return;
            }
            _settings.LayoutTemplates.AddRange(imported);
            SaveSettings();
            Notice(Localization.Strings.F("Layout.ImportedNotice", imported.Count));
            d.Close(false);
        });
        tools.Children.Add(import);
        d.Add(tools);

        if (templates.Count > 0)
            d.Actions(async () =>
            {
                var tpl = templates[Math.Clamp(picker!.SelectedIndex, 0, templates.Count - 1)];
                await ApplyLayoutTemplateAsync(tpl, project);
            }, Localization.Strings.T("Layout.ApplyBtn"));
        else d.Actions(() => Task.CompletedTask, Localization.Strings.T("Dialog.Close"));
        await d.ShowDialog<bool>(this);
    }

    /// <summary>Opens a new workspace laid out as <paramref name="template"/>, starting every pane's program.</summary>
    private async Task ApplyLayoutTemplateAsync(LayoutTemplate template, ProjectProfile project)
    {
        LayoutTemplates.Validate(template);
        var panes = LayoutTemplates.Panes(template.Tree).ToList();
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            NormalizePanes();
            SaveWorkspaceSnapshot();
            var ids = await LayoutTemplates.StartAllAsync(template.PaneCount,
                index => StartAsync(template.Tree is null ? null : panes[index]), RemoveAsync);
            var next = 0;
            PaneNode Place(LayoutTemplateNode node) => node.IsSplit
                ? new PaneNode { First = Place(node.First!), Second = Place(node.Second!), Orientation = node.Orientation ?? "vertical", Ratio = node.Ratio }
                : PaneLayout.Single(ids[next++]);
            var root = template.Tree is null ? BuildTiledTree(ids, template.Preset) : Place(template.Tree);
            var first = PaneLayout.SessionIds(root).First();
            BeginWorkspace(project.Id, first, template.Name);
            _layout.Panes = root;
            _layout.SelectedProjectId = project.Id; _layout.SelectedSessionId = first;
            _sessions = await ListWindowSessionsAsync(); NormalizePanes();
            SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
        }
        finally { _refreshGate.Release(); _createLock.Release(); }

        async Task RemoveAsync(string id)
        {
            try { await _client.StopAsync(id); await _client.DeleteAsync(id); }
            catch (Exception ex) { Log.Debug(ex, "Cleaning up template pane {SessionId} failed", id); }
        }

        // A template from before the tree was stored has no pane descriptions: every pane is the default shell.
        async Task<string> StartAsync(LayoutTemplateNode? pane)
        {
            if (pane is null)
            {
                return (await _client.CreateAsync(await BuildLaunchSpecAsync(ResolveDefaultToolProfile(), project))).Id;
            }
            var directory = LayoutTemplates.ResolveDirectory(project.Directory, pane.RelativeDirectory);
            var tool = _tools.FirstOrDefault(t => t.Id == pane.ToolId)
                ?? new ToolProfile { Id = "template", Name = pane.Name ?? Path.GetFileNameWithoutExtension(pane.Executable ?? "terminal"), Executable = pane.Executable ?? "" };
            return (await _client.CreateAsync(await BuildLaunchSpecAsync(tool, project, directory, pane.Arguments, pane.Name))).Id;
        }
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
        if (TryActivateOtherOwner([session.Id])) return;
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
            if (_broadcastInput && _broadcastTargets.Contains(id)) border.Classes.Add("broadcast");
            else border.Classes.Remove("broadcast");
        }
    }

    private void UpdateZoomBroadcastBadges()
    {
        if (this.FindControl<AtomUI.Desktop.Controls.Button>("ZoomBadge") is { } zoom)
            zoom.IsVisible = _zoomedSessionId is not null;
        if (this.FindControl<AtomUI.Desktop.Controls.Button>("BroadcastBadge") is { } broadcast)
        {
            broadcast.IsVisible = _broadcastInput;
            broadcast.Content = $"{Localization.Strings.T("Status.Badge.Broadcast")} · {_broadcastTargets.Count}";
        }
    }

    private void ZoomBadgeClick(object? sender, RoutedEventArgs e) => TogglePaneZoom();
    private void BroadcastBadgeClick(object? sender, RoutedEventArgs e) => ToggleBroadcastInput();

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
        SessionWindowClaimTable.Release(id, this);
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
        var (color, tip) = PaneAgentAppearance(session);
        // The agent's last message and a usage limit are worth a glance from the header.
        if (session.UsageLimit is { } limit) tip += "\n" + Localization.Strings.F("Pane.Status.UsageLimit", limit);
        if (session.Notice is { Length: > 0 } notice) tip += "\n" + notice;
        return (color, tip);
    }

    private static (Color Color, string Tip) PaneAgentAppearance(SessionInfo session)
    {
        if (session.AgentState == AgentStates.Working)
            return (Color.Parse("#3B82F6"), Localization.Strings.T("Pane.Status.Working"));
        if (session.AgentState == AgentStates.Blocked)
            return (Color.Parse("#F59E0B"), Localization.Strings.T("Pane.Status.Blocked"));
        if (session.UsageLimit is not null)
            return (Color.Parse("#A855F7"), Localization.Strings.T("Pane.Status.Limited"));
        if (session.AgentState == AgentStates.Done)
            return (Color.Parse("#22C55E"), Localization.Strings.T("Pane.Status.Done"));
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
                Notice(() => Localization.Strings.F("Name.TooLongErr", DisplayNames.MaxLength), true);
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
    }

    private async Task FocusPaneAsync(string id)
    {
        ActivatePane(id);
        if (_zoomedSessionId is { } zoomed && zoomed != id)
        {
            await RenderWorkspaceAsync();
        }
        if (_layout.SelectedSessionId == id)
        {
            FocusActiveTerminal();
        }
    }

    private void FocusActiveTerminal()
    {
        if (_layout.SelectedSessionId is not {} id) return;
        if (_terminals.TryGetValue(id, out var terminal)) terminal.Focus();
        else if (_paneBorders.TryGetValue(id, out var border)) border.Focus();
    }

    private async Task RenderWorkspaceAsync()
    {
        ValidateBroadcast();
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
        UpdateZoomBroadcastBadges();
        _ = RenderWorkspaceAsync();
    }

    private async Task RenderWorkspaceCoreAsync()
    {
        NormalizePanes();
        C<StackPanel>("Welcome").IsVisible = _layout.Panes is null;
        var visibleIds = PaneLayout.SessionIds(_layout.Panes).ToHashSet();
        if (_zoomedSessionId is { } z && (z != _layout.SelectedSessionId || !visibleIds.Contains(z) || visibleIds.Count <= 1))
        {
            _zoomedSessionId = null;
            UpdateZoomBroadcastBadges();
        }
        var key = JsonSerializer.Serialize(_layout.Panes, DesktopJsonContext.Instance.PaneNode) + $"|z:{_zoomedSessionId}|h:{_settings.ShowPaneHeaderActions}|hs:{_settings.HideSinglePaneHeader}|" + string.Join('|', visibleIds
            .Select(id => { var s = _sessions.First(s => s.Id == id); return $"{id}:{s.Pid == 0}:{(s.State == SessionStates.Exited ? SessionStates.Exited : "live")}:{s.RestoredFromState}"; }));
        if (_workspaceKey == key) { UpdatePaneHighlights(); UpdatePaneHeaders(); return; }
        _workspaceKey = key;
        var area = C<Grid>("TerminalArea");
        NoteWorkspaceUsed(_layout.SelectedWorkspaceId);
        TrimHiddenTerminals(visibleIds);
        _paneBorders.Clear();
        _paneTitles.Clear();
        _splitGrids.Clear();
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
                cmdId => ShortcutMap.Hint(_shortcuts, cmdId),
                (key, modifiers) => ShortcutMap.ActionFor(_shortcuts, key, modifiers, ShortcutScope.ExitedPane),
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
                    MoveTargets: () => _layout.WorkspaceTabs
                        .Where(w => w.Id != _layout.SelectedWorkspaceId && w.ProjectId == session.ProjectId)
                        .Select(w => (w.Id, w.Name)).ToList(),
                    MoveToWorkspaceAsync: targetId => Guard(() => MovePaneToWorkspaceAsync(id, targetId)),
                    CopyAsync: () => Guard(async () => { if (_terminals.TryGetValue(id, out var t)) await CopyFromTerminalAsync(t); }),
                    PasteAsync: () => Guard(() => PasteIntoSessionAsync(id)),
                    ClearScreen: () => { if (_terminals.TryGetValue(id, out var t)) t.ClearScreen(); },
                    CopyLastOutputAsync: () => Guard(() => CopyLastCommandOutputAsync(id)),
                    RerunLastCommandAsync: () => Guard(() => RerunLastCommandAsync(id)),
                    CopyBlockOutputAsync: block => Guard(() => CopyLastCommandOutputAsync(id, block)),
                    CopyBlockCommandAndOutputAsync: block => Guard(() => CopyCommandAndOutputAsync(id, block)),
                    RerunBlockCommandAsync: block => Guard(() => RerunLastCommandAsync(id, block)),
                    ViewBlockOutputAsync: block => Guard(() => ShowCommandBlockViewerAsync(id, block)),
                    ExplainErrorAsync: () => Guard(() => ExplainLastErrorAsync(id)),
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
            if (multiPane) AttachPaneDrag(paneView, id);
            if (content is TerminalControl) _terminalHosts[id] = paneView.HostGrid;
            return paneView;
        }
        var vertical = node.Orientation == "vertical";
        var grid = new Grid();
        _splitGrids[node] = grid;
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
        if (_splitGrids.TryGetValue(split, out var grid))
        {
            var first = new GridLength(split.Ratio, GridUnitType.Star);
            var second = new GridLength(1 - split.Ratio, GridUnitType.Star);
            if (orientation == "vertical" && grid.ColumnDefinitions.Count >= 3)
            {
                grid.ColumnDefinitions[0].Width = first;
                grid.ColumnDefinitions[2].Width = second;
            }
            else if (orientation == "horizontal" && grid.RowDefinitions.Count >= 3)
            {
                grid.RowDefinitions[0].Height = first;
                grid.RowDefinitions[2].Height = second;
            }
        }
        SaveLayout();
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
        if (target.Key is not null) { _ = Guard(() => FocusPaneAsync(target.Key)); }
    }
}
