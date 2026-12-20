using System.Collections.ObjectModel;
using AtomUI.Icons.AntDesign;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop.ViewModels;

/// <summary>What the sidebar does when a row is used. The window implements it; tests can fake it.</summary>
internal interface ISidebarActions
{
    Task SelectProjectAsync(string projectId);
    void ToggleProjectCollapsed(string projectId);
    Task NewWorkspaceAsync(string projectId, ToolProfile? tool = null);
    Task NewWorktreeAsync(string projectId);
    void OpenProjectFolder(string projectId);
    void OpenProjectSettings(string projectId);
    Task RenameProjectAsync(string projectId);
    Task RelocateProjectAsync(string projectId);
    Task RemoveProjectAsync(string projectId);
    Task ToggleFavoriteProjectAsync(string projectId);
    Task SelectWorkspaceAsync(string workspaceId);
    void ToggleWorkspaceCollapsed(string workspaceId);
    Task RenameWorkspaceAsync(string workspaceId);
    Task OpenWorkspaceInNewWindowAsync(string workspaceId) => Task.CompletedTask;
    void MoveWorkspace(string workspaceId, int delta);
    /// <summary>Puts a workspace where another of the same project is (dragged onto it in the sidebar).</summary>
    void MoveWorkspaceTo(string workspaceId, string targetWorkspaceId);
    Task RestartWorkspaceAsync(string workspaceId);
    Task CloseWorkspaceAsync(string workspaceId);
    Task SelectSessionAsync(string sessionId);
    void BeginSessionRename(string sessionId);
    Task OpenAttentionAsync(string sessionId);
}

/// <summary>Everything the sidebar shows, gathered by the window for one update.</summary>
internal sealed record SidebarInput
{
    /// <summary>Projects in display order.</summary>
    public required IReadOnlyList<ProjectProfile> Projects { get; init; }
    public required IReadOnlyList<SessionInfo> Sessions { get; init; }
    public required IReadOnlyList<WorkspacePaneState> Workspaces { get; init; }
    public required IReadOnlyList<SessionInfo> Attention { get; init; }
    public string Filter { get; init; } = "";
    public string? SelectedProjectId { get; init; }
    public string? SelectedWorkspaceId { get; init; }
    public string? SelectedSessionId { get; init; }
    public bool ShowTerminals { get; init; }
    public IReadOnlySet<string> CollapsedProjects { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> CollapsedWorkspaces { get; init; } = new HashSet<string>();
    /// <summary>Session id to the agent state that left it unread.</summary>
    public IReadOnlyDictionary<string, string> Unread { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<(string Label, ToolProfile Preset)> Tools { get; init; } = [];
    public Func<string, bool> DirectoryExists { get; init; } = _ => true;
    /// <summary>The project's Git line for its tooltip, or null.</summary>
    public Func<string, string?> GitSummary { get; init; } = _ => null;
    public Func<SessionInfo, string> PaneTitle { get; init; } = s => s.Name;
}

/// <summary>One sidebar row. <see cref="Key"/> names what it stands for; a row with the same key is updated in place.</summary>
internal abstract partial class SidebarRow : ObservableObject
{
    protected SidebarRow(string key) => Key = key;
    public string Key { get; }
    [ObservableProperty] private bool _isActive;
}

internal sealed partial class AttentionHeaderRow(string key) : SidebarRow(key)
{
    [ObservableProperty] private string _text = "";
}

internal sealed class SeparatorRow(string key) : SidebarRow(key);

internal sealed partial class AttentionRow : SidebarRow
{
    public AttentionRow(string key, string sessionId, ISidebarActions actions) : base(key) =>
        OpenCommand = new AsyncRelayCommand(() => actions.OpenAttentionAsync(sessionId));
    [ObservableProperty] private string _reason = "";
    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _tip = "";
    [ObservableProperty] private AntDesignIconKind _icon;
    public IAsyncRelayCommand OpenCommand { get; }
}

/// <summary>A "new workspace with this tool" entry of a project's menu.</summary>
internal sealed record ToolChoice(string Label, IAsyncRelayCommand Command);

internal sealed partial class ProjectRow : SidebarRow
{
    private readonly ISidebarActions _actions;

    public ProjectRow(string key, string projectId, ISidebarActions actions) : base(key)
    {
        ProjectId = projectId;
        _actions = actions;
        SelectCommand = new AsyncRelayCommand(() => actions.SelectProjectAsync(projectId));
        ToggleCommand = new RelayCommand(() => actions.ToggleProjectCollapsed(projectId));
        NewWorkspaceCommand = new AsyncRelayCommand(() => actions.NewWorkspaceAsync(projectId));
        NewWorktreeCommand = new AsyncRelayCommand(() => actions.NewWorktreeAsync(projectId));
        OpenFolderCommand = new RelayCommand(() => actions.OpenProjectFolder(projectId));
        SettingsCommand = new RelayCommand(() => actions.OpenProjectSettings(projectId));
        RenameCommand = new AsyncRelayCommand(() => actions.RenameProjectAsync(projectId));
        RelocateCommand = new AsyncRelayCommand(() => actions.RelocateProjectAsync(projectId));
        RemoveCommand = new AsyncRelayCommand(() => actions.RemoveProjectAsync(projectId));
        ToggleFavoriteCommand = new AsyncRelayCommand(() => actions.ToggleFavoriteProjectAsync(projectId));
    }

    public string ProjectId { get; }
    [ObservableProperty] private bool _isFavorite;
    public string FavoriteMenuLabel => Localization.Strings.T(IsFavorite ? "Project.Menu.Unfavorite" : "Project.Menu.Favorite");
    partial void OnIsFavoriteChanged(bool value) => OnPropertyChanged(nameof(FavoriteMenuLabel));
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _tip = "";
    /// <summary>Warning for a missing folder, a star for a favourite, otherwise none.</summary>
    [ObservableProperty] private AntDesignIconKind? _icon;
    [ObservableProperty] private bool _hasChildren;
    [ObservableProperty] private bool _isCollapsed;
    /// <summary>Every project row after the first gets a gap above it.</summary>
    [ObservableProperty] private bool _isFirst;
    /// <summary>Terminals of the project that wait for an answer: a badge that stays visible when the project is collapsed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWaiting), nameof(WaitingText), nameof(WaitingTip))]
    private int _waiting;
    public bool HasWaiting => Waiting > 0;
    public string WaitingText => Waiting.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public string WaitingTip => Localization.Strings.F("Sidebar.ProjectWaitingTip", Waiting);
    public ObservableCollection<ToolChoice> ToolChoices { get; } = [];

    public IAsyncRelayCommand SelectCommand { get; }
    public IRelayCommand ToggleCommand { get; }
    public IAsyncRelayCommand NewWorkspaceCommand { get; }
    public IAsyncRelayCommand NewWorktreeCommand { get; }
    public IRelayCommand OpenFolderCommand { get; }
    public IRelayCommand SettingsCommand { get; }
    public IAsyncRelayCommand RenameCommand { get; }
    public IAsyncRelayCommand RelocateCommand { get; }
    public IAsyncRelayCommand RemoveCommand { get; }
    public IAsyncRelayCommand ToggleFavoriteCommand { get; }

    internal void SetTools(IReadOnlyList<(string Label, ToolProfile Preset)> tools)
    {
        if (ToolChoices.Select(c => c.Label).SequenceEqual(tools.Select(t => t.Label))) return;
        ToolChoices.Clear();
        foreach (var (label, preset) in tools)
            ToolChoices.Add(new ToolChoice(label, new AsyncRelayCommand(() => _actions.NewWorkspaceAsync(ProjectId, preset))));
    }
}

internal sealed partial class WorkspaceRow : SidebarRow
{
    public WorkspaceRow(string key, string workspaceId, ISidebarActions actions) : base(key)
    {
        WorkspaceId = workspaceId;
        SelectCommand = new AsyncRelayCommand(() => actions.SelectWorkspaceAsync(workspaceId));
        ToggleCommand = new RelayCommand(() => actions.ToggleWorkspaceCollapsed(workspaceId));
        RenameCommand = new AsyncRelayCommand(() => actions.RenameWorkspaceAsync(workspaceId));
        OpenInNewWindowCommand = new AsyncRelayCommand(() => actions.OpenWorkspaceInNewWindowAsync(workspaceId));
        MoveUpCommand = new RelayCommand(() => actions.MoveWorkspace(workspaceId, -1));
        MoveDownCommand = new RelayCommand(() => actions.MoveWorkspace(workspaceId, 1));
        _actions = actions;
        RestartCommand = new AsyncRelayCommand(() => actions.RestartWorkspaceAsync(workspaceId));
        CloseCommand = new AsyncRelayCommand(() => actions.CloseWorkspaceAsync(workspaceId));
    }

    private readonly ISidebarActions _actions;
    public string WorkspaceId { get; }
    public string ProjectId { get; set; } = "";
    /// <summary>A workspace row is being dragged over this one.</summary>
    [ObservableProperty] private bool _isDropTarget;
    public void MoveOnto(WorkspaceRow target) => _actions.MoveWorkspaceTo(WorkspaceId, target.WorkspaceId);
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _tip = "";
    [ObservableProperty] private int _paneCount;
    /// <summary>The agent state of the first unread terminal, blocked ones first; null when all are read.</summary>
    [ObservableProperty] private string? _unread;
    [ObservableProperty] private bool _showToggle;
    [ObservableProperty] private bool _isCollapsed;

    public bool HasManyPanes => PaneCount > 1;
    public bool HasUnread => Unread is not null;
    public bool UnreadIsBlocked => Unread == AgentStates.Blocked;
    public AntDesignIconKind Icon => PaneCount > 1 ? AntDesignIconKind.AppstoreOutlined : AntDesignIconKind.CodeOutlined;
    public string UnreadTip => Localization.Strings.T(Unread switch
    {
        AgentStates.Blocked => "Sidebar.UnreadBlockedTip",
        "message" => "Strip.Activity.Message",
        "failed" => "Strip.Activity.Failed",
        _ => "Sidebar.UnreadDoneTip"
    });

    partial void OnPaneCountChanged(int value) { OnPropertyChanged(nameof(HasManyPanes)); OnPropertyChanged(nameof(Icon)); }
    partial void OnUnreadChanged(string? value)
    {
        OnPropertyChanged(nameof(HasUnread)); OnPropertyChanged(nameof(UnreadIsBlocked)); OnPropertyChanged(nameof(UnreadTip));
    }

    public IAsyncRelayCommand SelectCommand { get; }
    public IRelayCommand ToggleCommand { get; }
    public IAsyncRelayCommand RenameCommand { get; }
    public IAsyncRelayCommand OpenInNewWindowCommand { get; }
    public IRelayCommand MoveUpCommand { get; }
    public IRelayCommand MoveDownCommand { get; }
    public IAsyncRelayCommand RestartCommand { get; }
    public IAsyncRelayCommand CloseCommand { get; }
}

/// <summary>A terminal under its workspace, or (<see cref="IsOrphan"/>) one no workspace holds.</summary>
internal sealed partial class SessionRow : SidebarRow
{
    public SessionRow(string key, string sessionId, bool isOrphan, ISidebarActions actions) : base(key)
    {
        SessionId = sessionId;
        IsOrphan = isOrphan;
        SelectCommand = new AsyncRelayCommand(() => actions.SelectSessionAsync(sessionId));
        // Only a terminal shown under its workspace has a pane whose title can be edited.
        RenameCommand = isOrphan ? null : new RelayCommand(() => actions.BeginSessionRename(sessionId));
    }

    public string SessionId { get; }
    public bool IsOrphan { get; }
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _tip = "";
    public IAsyncRelayCommand SelectCommand { get; }
    public IRelayCommand? RenameCommand { get; }
}

/// <summary>
/// The sidebar tree as a flat list of rows. <see cref="Update"/> rebuilds it from the app state and keeps
/// every row whose key is still there as the same object, only changing what it shows. Agents retitle their
/// terminals several times a second; a kept row keeps its container on screen, so a context menu open on
/// it, its hover and its focus survive.
/// </summary>
internal sealed class SidebarViewModel(ISidebarActions actions)
{
    public ObservableCollection<SidebarRow> Rows { get; } = [];

    /// <summary>How many projects the last update showed (zero shows the empty state).</summary>
    public int VisibleProjectCount { get; private set; }

    public void Update(SidebarInput input)
    {
        var existing = Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var desired = new List<SidebarRow>();
        T Row<T>(string key, Func<T> create) where T : SidebarRow
        {
            var row = existing.TryGetValue(key, out var found) && found is T typed ? typed : create();
            desired.Add(row);
            return row;
        }

        var filter = input.Filter.Trim();
        if (input.Attention.Count > 0 && filter.Length == 0)
        {
            Row("attention-header", () => new AttentionHeaderRow("attention-header")).Text =
                Localization.Strings.F("Sidebar.AttentionHeader", input.Attention.Count);
            foreach (var item in input.Attention)
            {
                var row = Row($"attention:{item.Id}", () => new AttentionRow($"attention:{item.Id}", item.Id, actions));
                var blocked = item.AgentState == AgentStates.Blocked;
                row.Label = input.PaneTitle(item);
                row.Icon = blocked ? AntDesignIconKind.BellOutlined : AntDesignIconKind.ExclamationCircleOutlined;
                var reason = blocked ? Localization.Strings.T("Sidebar.AttentionBlocked") : Localization.Strings.F("Sidebar.AttentionExitCode", item.LastCommandExitCode ?? -1);
                // What the agent said ("Claude needs your permission to use Bash") is the most useful line.
                row.Reason = reason;
                row.Tip = item.Notice is { Length: > 0 } notice ? $"{notice}\n{reason}" : reason;
            }
            Row("attention-separator", () => new SeparatorRow("attention-separator"));
        }

        var visibleProjects = 0;
        foreach (var p in input.Projects)
        {
            var children = input.Sessions.Where(s => s.ProjectId == p.Id).ToList();
            var childrenById = children.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var workspaces = input.Workspaces.Where(w => w.ProjectId == p.Id).ToList();
            var projectMatches = p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);
            var matchingSessions = children.Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            var matchingWorkspaces = workspaces.Any(w => w.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
            if (!projectMatches && matchingSessions.Count == 0 && !matchingWorkspaces) continue;
            visibleProjects++;

            var collapsed = input.CollapsedProjects.Contains(p.Id);
            var isSelectedProject = p.Id == input.SelectedProjectId;
            var project = Row($"project:{p.Id}", () => new ProjectRow($"project:{p.Id}", p.Id, actions));
            var dirExists = input.DirectoryExists(p.Directory);
            var tip = dirExists ? p.Directory : Localization.Strings.F("Sidebar.MissingDirTip", p.Directory);
            if (input.GitSummary(p.Id) is { Length: > 0 } git) tip = $"{tip}\n{git}";
            project.Name = p.Name;
            project.IsFavorite = p.IsFavorite;
            project.Tip = tip;
            var hasChildren = workspaces.Count > 0 || children.Count > 0;
            project.HasChildren = hasChildren;
            project.Icon = !dirExists
                ? AntDesignIconKind.WarningOutlined
                : p.IsFavorite
                    ? AntDesignIconKind.StarFilled
                    : (hasChildren && !collapsed ? AntDesignIconKind.FolderOpenOutlined : AntDesignIconKind.FolderOutlined);
            project.IsCollapsed = collapsed;
            project.IsFirst = visibleProjects == 1;
            project.Waiting = children.Count(s => s.State == SessionStates.Running && s.AgentState == AgentStates.Blocked);
            project.IsActive = isSelectedProject && !workspaces.Any(w => w.Id == input.SelectedWorkspaceId);
            project.SetTools(input.Tools);

            if (filter.Length == 0 && collapsed) continue;
            var ownedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var workspace in workspaces)
            {
                var paneIds = PaneLayout.SessionIds(workspace.Panes).Where(childrenById.ContainsKey).ToList();
                if (paneIds.Count == 0) continue;
                ownedIds.UnionWith(paneIds);
                var matchingIds = projectMatches ? paneIds
                    : paneIds.Where(id => childrenById[id].Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
                if (!projectMatches && !workspace.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) && matchingIds.Count == 0) continue;

                var workspaceCollapsed = input.CollapsedWorkspaces.Contains(workspace.Id);
                var terminalsShown = input.ShowTerminals && !workspaceCollapsed;
                var row = Row($"workspace:{workspace.Id}", () => new WorkspaceRow($"workspace:{workspace.Id}", workspace.Id, actions));
                row.Name = workspace.Name;
                row.ProjectId = p.Id;
                row.Tip = Localization.Strings.F("Sidebar.WorkspaceTip", p.Name, workspace.Name);
                row.PaneCount = paneIds.Count;
                row.Unread = paneIds.Select(id => input.Unread.GetValueOrDefault(id)).FirstOrDefault(k => k == AgentStates.Blocked)
                    ?? paneIds.Select(id => input.Unread.GetValueOrDefault(id)).FirstOrDefault(k => k is not null);
                row.ShowToggle = input.ShowTerminals;
                row.IsCollapsed = workspaceCollapsed;
                var childActive = terminalsShown && input.SelectedSessionId is { } selected && matchingIds.Contains(selected);
                row.IsActive = workspace.Id == input.SelectedWorkspaceId && !childActive;

                if (!terminalsShown) continue;
                foreach (var id in matchingIds) UpdateSession(Row($"session:{id}", () => new SessionRow($"session:{id}", id, false, actions)), childrenById[id], input);
            }
            var others = projectMatches ? children : matchingSessions;
            foreach (var session in others.Where(s => !ownedIds.Contains(s.Id)))
                UpdateSession(Row($"orphan:{session.Id}", () => new SessionRow($"orphan:{session.Id}", session.Id, true, actions)), session, input);
        }
        VisibleProjectCount = visibleProjects;
        Sync(desired);
    }

    private static void UpdateSession(SessionRow row, SessionInfo session, SidebarInput input)
    {
        row.Text = $"{(session.State == SessionStates.Running ? "●" : "○")}  {session.Name}";
        row.Tip = $"{session.Executable}\n{session.WorkingDirectory}\n{session.State}";
        row.IsActive = session.Id == input.SelectedSessionId;
    }

    /// <summary>
    /// Makes <see cref="Rows"/> equal <paramref name="desired"/> with the fewest changes: kept rows are never
    /// removed and re-added, which would drop their containers (and close an open menu) all the same.
    /// </summary>
    private void Sync(List<SidebarRow> desired)
    {
        var keep = new HashSet<SidebarRow>(desired, ReferenceEqualityComparer.Instance);
        for (var i = Rows.Count - 1; i >= 0; i--)
            if (!keep.Contains(Rows[i])) Rows.RemoveAt(i);
        for (var i = 0; i < desired.Count; i++)
        {
            if (i < Rows.Count && ReferenceEquals(Rows[i], desired[i])) continue;
            var at = Rows.IndexOf(desired[i]);
            if (at >= 0) Rows.Move(at, i); else Rows.Insert(i, desired[i]);
        }
    }
}
