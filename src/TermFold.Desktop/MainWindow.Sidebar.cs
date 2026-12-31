using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using TermFold.Data;
using TermFold.Desktop.ViewModels;

namespace TermFold.Desktop;

/// <summary>
/// The sidebar: <see cref="SidebarViewModel"/> holds its rows, <c>Controls/SidebarPanel.axaml</c> draws them,
/// and the window carries out what a row asks for (<see cref="ISidebarActions"/>). Rows name what they act
/// on by id and the window looks it up when the action runs, so a row never acts on a replaced object.
/// </summary>
public sealed partial class MainWindow : ISidebarActions
{
    private SidebarViewModel? _sidebarInstance;
    private SidebarViewModel Sidebar
    {
        get
        {
            if (_sidebarInstance is not null) return _sidebarInstance;
            _sidebarInstance = new SidebarViewModel(this);
            C<ItemsControl>("ProjectList").ItemsSource = _sidebarInstance.Rows;
            return _sidebarInstance;
        }
    }

    /// <summary>Gathers what the sidebar shows and updates its rows in place.</summary>
    private void UpdateSidebar(string filter)
    {
        var visibleIds = IsVisible && IsActive && WindowState != WindowState.Minimized
            ? _paneBorders.Where(p => p.Value.IsEffectivelyVisible && p.Value.Bounds.Width > 0 && p.Value.Bounds.Height > 0
                && (_zoomedSessionId is null || p.Key == _zoomedSessionId))
                .Select(p => p.Key).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        Sidebar.Update(new SidebarInput
        {
            Projects = _catalog.Ordered().ToList(),
            Sessions = _sessions,
            Workspaces = _layout.WorkspaceTabs,
            Attention = _attention.Select(_sessions, visibleIds),
            Filter = filter,
            SelectedProjectId = _layout.SelectedProjectId,
            SelectedWorkspaceId = _layout.SelectedWorkspaceId,
            SelectedSessionId = _layout.SelectedSessionId,
            ShowTerminals = _settings.ShowSidebarTerminals,
            CollapsedProjects = _collapsedProjectIds,
            CollapsedWorkspaces = _collapsedWorkspaceIds,
            Unread = _unreadSessions,
            Tools = BuildDefaultShellChoices().Select(c => (c.Label, c.Preset)).ToList(),
            DirectoryExists = DirectoryExistsCached,
            GitSummary = GitSummaryFor,
            PaneTitle = DisplayPaneTitle,
        });
    }

    private string? GitSummaryFor(string projectId)
    {
        if (!_projectGitBadges.TryGetValue(projectId, out var badge) || string.IsNullOrWhiteSpace(badge.Branch)) return null;
        var summary = Localization.Strings.F("Sidebar.GitBranch", badge.Branch);
        if (badge.Dirty > 0) summary += " · " + Localization.Strings.F("Sidebar.GitDirty", badge.Dirty);
        if (badge.Ahead > 0) summary += " · " + Localization.Strings.F("Sidebar.GitAhead", badge.Ahead);
        if (badge.Behind > 0) summary += " · " + Localization.Strings.F("Sidebar.GitBehind", badge.Behind);
        return summary;
    }

    private WorkspacePaneState? WorkspaceById(string id) => _layout.WorkspaceTabs.FirstOrDefault(w => w.Id == id);

    Task ISidebarActions.SelectProjectAsync(string projectId) => Guard(async () =>
    {
        SaveWorkspaceSnapshot();
        _layout.SelectedProjectId = projectId;
        _collapsedProjectIds.Remove(projectId);
        RestoreWorkspaceSnapshot(projectId);
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();
        await RefreshGitStatusAsync();
    });

    void ISidebarActions.ToggleProjectCollapsed(string projectId) => ToggleProjectCollapsed(projectId);

    Task ISidebarActions.NewWorkspaceAsync(string projectId, ToolProfile? tool) => Guard(async () =>
    {
        SaveWorkspaceSnapshot();
        RestoreWorkspaceSnapshot(projectId);
        _collapsedProjectIds.Remove(projectId);
        await CreateShellAsync(newWorkspace: true, explicitTool: tool);
    });

    Task ISidebarActions.NewWorktreeAsync(string projectId) => Guard(async () =>
    {
        SaveWorkspaceSnapshot();
        RestoreWorkspaceSnapshot(projectId);
        _layout.SelectedProjectId = projectId;
        _collapsedProjectIds.Remove(projectId);
        await NewWorktreeSessionAsync();
    });

    void ISidebarActions.OpenProjectFolder(string projectId)
    {
        if (_catalog.Find(projectId) is { } project) OpenProjectDirectory(project.Directory);
    }

    void ISidebarActions.OpenProjectSettings(string projectId)
    {
        if (_layout.SelectedProjectId != projectId)
        {
            SaveWorkspaceSnapshot();
            RestoreWorkspaceSnapshot(projectId);
            SaveLayout(); RenderNavigation(); _ = RenderWorkspaceAsync();
        }
        ProjectSettingsClick(this, new Avalonia.Interactivity.RoutedEventArgs());
    }

    Task ISidebarActions.RenameProjectAsync(string projectId) =>
        _catalog.Find(projectId) is { } project ? Guard(() => RenameProjectAsync(project)) : Task.CompletedTask;

    Task ISidebarActions.RelocateProjectAsync(string projectId) =>
        _catalog.Find(projectId) is { } project ? Guard(() => RelocateProjectDirectoryAsync(project)) : Task.CompletedTask;

    Task ISidebarActions.RemoveProjectAsync(string projectId) =>
        _catalog.Find(projectId) is { } project ? Guard(() => RemoveProjectFromListAsync(project)) : Task.CompletedTask;

    Task ISidebarActions.ToggleFavoriteProjectAsync(string projectId) => Guard(() =>
    {
        if (_catalog.Find(projectId) is null) return Task.CompletedTask;
        _catalog.Edit(projectId, project => project.IsFavorite = !project.IsFavorite);
        RenderNavigation();
        return Task.CompletedTask;
    });

    Task ISidebarActions.SelectWorkspaceAsync(string workspaceId) =>
        WorkspaceById(workspaceId) is { } workspace ? Guard(() => SelectWorkspaceAsync(workspace)) : Task.CompletedTask;

    void ISidebarActions.ToggleWorkspaceCollapsed(string workspaceId)
    {
        if (!_collapsedWorkspaceIds.Add(workspaceId)) _collapsedWorkspaceIds.Remove(workspaceId);
        RenderNavigation();
    }

    Task ISidebarActions.RenameWorkspaceAsync(string workspaceId) =>
        WorkspaceById(workspaceId) is { } workspace ? Guard(() => RenameWorkspaceAsync(workspace)) : Task.CompletedTask;

    Task ISidebarActions.OpenWorkspaceInNewWindowAsync(string workspaceId) =>
        WorkspaceById(workspaceId) is not null ? Guard(() => OpenWorkspaceInNewWindowAsync(workspaceId)) : Task.CompletedTask;

    void ISidebarActions.MoveWorkspaceTo(string workspaceId, string targetWorkspaceId)
    {
        if (WorkspaceById(workspaceId) is { } workspace && WorkspaceById(targetWorkspaceId) is { } target) MoveWorkspaceTo(workspace, target);
    }

    void ISidebarActions.MoveWorkspace(string workspaceId, int delta)
    {
        if (WorkspaceById(workspaceId) is { } workspace) MoveWorkspace(workspace, delta);
    }

    Task ISidebarActions.RestartWorkspaceAsync(string workspaceId) =>
        WorkspaceById(workspaceId) is { } workspace ? Guard(() => RestartWorkspaceAsync(workspace)) : Task.CompletedTask;

    Task ISidebarActions.CloseWorkspaceAsync(string workspaceId) =>
        WorkspaceById(workspaceId) is { } workspace ? Guard(() => CloseWorkspaceAsync(workspace)) : Task.CompletedTask;

    Task ISidebarActions.SelectSessionAsync(string sessionId) =>
        _sessions.FirstOrDefault(s => s.Id == sessionId) is { } session ? Guard(() => SelectSessionAsync(session)) : Task.CompletedTask;

    void ISidebarActions.BeginSessionRename(string sessionId)
    {
        ActivatePane(sessionId);
        BeginPaneTitleEdit(sessionId);
    }

    Task ISidebarActions.OpenAttentionAsync(string sessionId)
    {
        return _sessions.FirstOrDefault(s => s.Id == sessionId) is { } session ? Guard(() => JumpToSessionAsync(session)) : Task.CompletedTask;
    }
}
