using Avalonia.Input;
using Avalonia.Threading;
using TermFold.Data;
using TermFold.Desktop.Controls;

namespace TermFold.Desktop;

/// <summary>
/// Switching workspaces the way Alt+Tab switches windows. The first press of next/previous workspace picks a
/// target; while its modifier stays down, further presses move the pick, and releasing the modifier switches once.
/// A quick tap switches without the panel ever appearing. Only the chosen workspace is rendered, so stepping past
/// three workspaces no longer mounts and replays the two in between.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>A press shorter than this switches without drawing the panel, as a tap of Alt+Tab does.</summary>
    private static readonly TimeSpan SwitcherRevealDelay = TimeSpan.FromMilliseconds(140);
    private const int WorkspaceMruLimit = 64;

    /// <summary>Workspace ids, most recently used first.</summary>
    private readonly List<string> _workspaceMru = new();
    private DispatcherTimer? _switcherRevealTimer;
    /// <summary>The modifiers that hold the switcher open; None while it is closed.</summary>
    private KeyModifiers _switcherHold;
    /// <summary>True while the switcher lists projects rather than workspaces.</summary>
    private bool _switcherListsProjects;
    /// <summary>The project whose workspaces the switcher lists (one project at a time, unless across projects).</summary>
    private string? _switcherProjectId;

    private WorkspaceSwitcher Switcher => C<WorkspaceSwitcher>("WorkspaceSwitcherControl");

    private bool SwitcherActive => _switcherHold != KeyModifiers.None;

    private void InitializeSwitcher()
    {
        Switcher.ItemClicked += index =>
        {
            Switcher.Choose(index);
            _ = Guard(CommitSwitcherAsync);
        };
        AddHandler(KeyUpEvent, OnSwitcherKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        // The modifier can be released while another window has the keyboard: that release never arrives here.
        Deactivated += (_, _) =>
        {
            if (SwitcherActive)
            {
                _ = Guard(CommitSwitcherAsync);
            }
        };
    }

    private void NoteWorkspaceUsed(string? id)
    {
        if (id is null)
        {
            return;
        }
        _workspaceMru.Remove(id);
        _workspaceMru.Insert(0, id);
        if (_workspaceMru.Count > WorkspaceMruLimit)
        {
            _workspaceMru.RemoveRange(WorkspaceMruLimit, _workspaceMru.Count - WorkspaceMruLimit);
        }
    }

    /// <summary>
    /// The workspaces next/previous step through, in sidebar order: the current project's, or with the
    /// across-projects setting every project's, project by project.
    /// </summary>
    private IEnumerable<WorkspacePaneState> SwitchableWorkspaces(string? projectId = null)
    {
        if (!_settings.WorkspaceSwitcherAcrossProjects)
        {
            projectId ??= _layout.SelectedProjectId;
            return _layout.WorkspaceTabs.Where(w => w.ProjectId == projectId);
        }
        var projectOrder = _catalog.Ordered().Select((p, i) => (p.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        return _layout.WorkspaceTabs
            .Where(w => projectOrder.ContainsKey(w.ProjectId))
            .OrderBy(w => projectOrder[w.ProjectId]);
    }

    /// <summary>The switchable workspaces in switching order: most recent first, or as the sidebar lists them.</summary>
    private List<WorkspacePaneState> SwitcherOrder(string? projectId = null)
    {
        var workspaces = SwitchableWorkspaces(projectId).ToList();
        if (_settings.WorkspaceSwitcher != WorkspaceSwitcherModes.Mru)
        {
            return workspaces;
        }
        NoteWorkspaceUsed(_layout.SelectedWorkspaceId);
        // OrderBy is stable: workspaces never visited keep their sidebar order after the visited ones.
        return workspaces.OrderBy(w => _workspaceMru.IndexOf(w.Id) is var i and >= 0 ? i : int.MaxValue).ToList();
    }

    /// <summary>
    /// Next/previous workspace from a key. With a modifier to hold (Ctrl of Ctrl+Tab; Shift only turns the
    /// direction) the switcher runs; a binding without one, the palette and the "off" setting switch at once.
    /// </summary>
    private async Task CycleWorkspaceFromKeyAsync(bool forward, KeyModifiers pressed)
    {
        var hold = pressed & ~KeyModifiers.Shift;
        if (_settings.WorkspaceSwitcher == WorkspaceSwitcherModes.Off || hold == KeyModifiers.None)
        {
            await CycleSessionAsync(forward);
            return;
        }
        if (SwitcherActive)
        {
            Switcher.Move(forward ? 1 : -1);
            RevealSwitcher();
            return;
        }
        var order = SwitcherOrder();
        // A single workspace still opens the panel when other projects can be reached from it with Up/Down.
        if (order.Count < 2 && (_settings.WorkspaceSwitcherAcrossProjects || ProjectsWithWorkspaces().Count < 2))
        {
            return;
        }
        _switcherHold = hold;
        _switcherListsProjects = false;
        LoadWorkspaceSwitcher(_layout.SelectedProjectId, order, Math.Max(0, order.FindIndex(w => w.Id == _layout.SelectedWorkspaceId)));
        if (order.Count > 1)
        {
            Switcher.Move(forward ? 1 : -1);
        }
        StartSwitcherReveal();
    }

    private void LoadWorkspaceSwitcher(string? projectId, List<WorkspacePaneState> order, int selected)
    {
        _switcherProjectId = projectId;
        var across = _settings.WorkspaceSwitcherAcrossProjects;
        var project = _projects.FirstOrDefault(p => p.Id == projectId)?.Name ?? "";
        Switcher.Load(
            across ? Localization.Strings.T("Switcher.HeadingAll") : Localization.Strings.F("Switcher.Heading", project),
            Localization.Strings.F(across ? "Switcher.Hint" : "Switcher.HintProjects", ModifierLabel(_switcherHold)),
            order.Select(BuildSwitcherItem).ToList(),
            selected);
    }

    /// <summary>Projects that have a workspace, in sidebar order.</summary>
    private List<ProjectProfile> ProjectsWithWorkspaces() =>
        _catalog.Ordered().Where(p => _layout.WorkspaceTabs.Any(w => w.ProjectId == p.Id)).ToList();

    /// <summary>Up/Down in the workspace panel: the workspaces of the previous or next project, its latest first.</summary>
    private void ShiftSwitcherProject(int delta)
    {
        var projects = ProjectsWithWorkspaces();
        if (projects.Count < 2)
        {
            return;
        }
        var index = projects.FindIndex(p => p.Id == _switcherProjectId);
        var target = projects[((index < 0 ? 0 : index + delta) % projects.Count + projects.Count) % projects.Count];
        var order = SwitcherOrder(target.Id);
        var active = _layout.ActiveWorkspaceIds.GetValueOrDefault(target.Id);
        var selected = target.Id == _layout.SelectedProjectId
            ? order.FindIndex(w => w.Id == _layout.SelectedWorkspaceId)
            : order.FindIndex(w => w.Id == active);
        LoadWorkspaceSwitcher(target.Id, order, Math.Max(0, selected));
        RevealSwitcher();
    }

    /// <summary>Next/previous project from a key: held, the panel lists the projects; otherwise it switches at once.</summary>
    private async Task CycleProjectFromKeyAsync(bool forward, KeyModifiers pressed)
    {
        var hold = pressed & ~KeyModifiers.Shift;
        if (_settings.WorkspaceSwitcher == WorkspaceSwitcherModes.Off || hold == KeyModifiers.None)
        {
            await CycleProjectAsync(forward ? 1 : -1);
            return;
        }
        if (SwitcherActive)
        {
            if (_switcherListsProjects || _settings.WorkspaceSwitcherAcrossProjects)
            {
                Switcher.Move(forward ? 1 : -1);
                RevealSwitcher();
            }
            else
            {
                ShiftSwitcherProject(forward ? 1 : -1);
            }
            return;
        }
        var projects = _catalog.Ordered().ToList();
        if (projects.Count < 2)
        {
            return;
        }
        _switcherHold = hold;
        _switcherListsProjects = true;
        _switcherProjectId = null;
        Switcher.Load(
            Localization.Strings.T("Switcher.HeadingProjects"),
            Localization.Strings.F("Switcher.Hint", ModifierLabel(hold)),
            projects.Select(BuildProjectSwitcherItem).ToList(),
            Math.Max(0, projects.FindIndex(p => p.Id == _layout.SelectedProjectId)));
        Switcher.Move(forward ? 1 : -1);
        StartSwitcherReveal();
    }

    private void StartSwitcherReveal()
    {
        _switcherRevealTimer ??= CreateSwitcherRevealTimer();
        _switcherRevealTimer.Stop();
        _switcherRevealTimer.Start();
    }

    private DispatcherTimer CreateSwitcherRevealTimer()
    {
        var timer = new DispatcherTimer { Interval = SwitcherRevealDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (SwitcherActive)
            {
                RevealSwitcher();
            }
        };
        return timer;
    }

    private void RevealSwitcher()
    {
        _switcherRevealTimer?.Stop();
        Switcher.Reveal();
    }

    private void CloseSwitcher()
    {
        _switcherRevealTimer?.Stop();
        _switcherHold = KeyModifiers.None;
        _switcherListsProjects = false;
        _switcherProjectId = null;
        Switcher.Close();
    }

    private async Task CommitSwitcherAsync()
    {
        if (!SwitcherActive)
        {
            return;
        }
        var targetId = Switcher.Selected?.Id;
        var listsProjects = _switcherListsProjects;
        CloseSwitcher();
        if (listsProjects)
        {
            if (_projects.FirstOrDefault(p => p.Id == targetId) is { } project && project.Id != _layout.SelectedProjectId)
            {
                await SelectProjectAsync(project);
            }
            else
            {
                FocusActiveTerminal();
            }
            return;
        }
        if (_layout.WorkspaceTabs.FirstOrDefault(w => w.Id == targetId) is { } target && target.Id != _layout.SelectedWorkspaceId)
        {
            // A workspace of another project opens its project in the sidebar too.
            _collapsedProjectIds.Remove(target.ProjectId);
            await SelectWorkspaceAsync(target);
        }
        else
        {
            FocusActiveTerminal();
        }
    }

    /// <summary>
    /// Keys while the switcher is held open. Returns true when the key was the switcher's. The arrows, Enter and
    /// Esc steer the open panel the way they steer any list; next/previous workspace go on to their command.
    /// </summary>
    private bool HandleSwitcherKey(KeyEventArgs e)
    {
        if (!SwitcherActive)
        {
            return false;
        }
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                CloseSwitcher();
                FocusActiveTerminal();
                return true;
            case Key.Enter:
                e.Handled = true;
                _ = Guard(CommitSwitcherAsync);
                return true;
            case Key.Up or Key.Down when !_switcherListsProjects && !_settings.WorkspaceSwitcherAcrossProjects:
                e.Handled = true;
                ShiftSwitcherProject(e.Key == Key.Down ? 1 : -1);
                return true;
            case Key.Left or Key.Up:
                e.Handled = true;
                Switcher.Move(-1);
                RevealSwitcher();
                return true;
            case Key.Right or Key.Down:
                e.Handled = true;
                Switcher.Move(1);
                RevealSwitcher();
                return true;
            case Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin:
                e.Handled = true;
                return true;
        }
        if (ShortcutMap.ActionFor(_shortcuts, e.Key, e.KeyModifiers) is "workspace.next" or "workspace.previous" or "project.next" or "project.previous")
        {
            return false;
        }
        if ((e.KeyModifiers & _switcherHold) != _switcherHold)
        {
            // The release was missed (it went to another window): switch, then let the key do its own work.
            _ = Guard(CommitSwitcherAsync);
            return false;
        }
        e.Handled = true;
        return true;
    }

    private async void OnSwitcherKeyUp(object? sender, KeyEventArgs e)
    {
        if (!SwitcherActive)
        {
            return;
        }
        var released = e.Key switch
        {
            Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
            Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
            Key.LWin or Key.RWin => KeyModifiers.Meta,
            _ => KeyModifiers.None
        };
        if ((released & _switcherHold) == KeyModifiers.None)
        {
            return;
        }
        e.Handled = true;
        await Guard(CommitSwitcherAsync);
    }

    private SwitcherItem BuildSwitcherItem(WorkspacePaneState workspace)
    {
        var isCurrent = workspace.Id == _layout.SelectedWorkspaceId;
        // The shown workspace keeps its live layout on the window layout until the next snapshot.
        var root = isCurrent ? _layout.Panes ?? workspace.Panes : workspace.Panes;
        var activeId = isCurrent ? _layout.SelectedSessionId : workspace.SelectedSessionId;
        var panes = new Dictionary<string, SwitcherPane>(StringComparer.Ordinal);
        foreach (var id in PaneLayout.SessionIds(root))
        {
            if (_sessions.FirstOrDefault(s => s.Id == id) is not { } session)
            {
                continue;
            }
            var (status, _) = PaneStatusAppearance(session);
            panes[id] = new SwitcherPane(DisplayPaneTitle(session), session.WorkingDirectory, status,
                PaneMarkerColor(id), id == activeId, _unreadSessions.ContainsKey(id));
        }
        var order = panes.Keys.OrderBy(id => id == activeId ? 0 : 1).ToList();
        var project = _settings.WorkspaceSwitcherAcrossProjects
            ? _projects.FirstOrDefault(p => p.Id == workspace.ProjectId)?.Name
            : null;
        return new SwitcherItem(workspace.Id, workspace.Name, root, panes, order, isCurrent, project);
    }

    /// <summary>A project card: its active workspace drawn as the workspace card draws it, and how many it has.</summary>
    private SwitcherItem BuildProjectSwitcherItem(ProjectProfile project)
    {
        var workspaces = _layout.WorkspaceTabs.Where(w => w.ProjectId == project.Id).ToList();
        var activeId = project.Id == _layout.SelectedProjectId ? _layout.SelectedWorkspaceId : _layout.ActiveWorkspaceIds.GetValueOrDefault(project.Id);
        var detail = Localization.Strings.F("Switcher.ProjectDetail", workspaces.Count, PathDisplay.Compact(project.Directory, 26));
        if ((workspaces.FirstOrDefault(w => w.Id == activeId) ?? workspaces.FirstOrDefault()) is not { } workspace)
        {
            return new SwitcherItem(project.Id, project.Name, null, new Dictionary<string, SwitcherPane>(), [], project.Id == _layout.SelectedProjectId, detail);
        }
        var card = BuildSwitcherItem(workspace);
        return card with { Id = project.Id, Title = project.Name, IsCurrent = project.Id == _layout.SelectedProjectId, Project = detail };
    }

    private static string ModifierLabel(KeyModifiers modifiers)
    {
        var mac = OperatingSystem.IsMacOS();
        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add(mac ? "⌃" : "Ctrl");
        }
        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add(mac ? "⌥" : "Alt");
        }
        if (modifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add(mac ? "⌘" : "Win");
        }
        return string.Join(mac ? "" : "+", parts);
    }
}
