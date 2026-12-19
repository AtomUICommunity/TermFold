using TermFold.Data;
using TermFold.Desktop.Localization;
using TermFold.Desktop.ViewModels;
using TermFold.Protocol;

namespace TermFold.Tests;

/// <summary>
/// The sidebar's rows are built from app state with no window: what shows, in what order, which row is
/// active, and that an unchanged row stays the same object across updates (so its open menu survives).
/// </summary>
public sealed class SidebarViewModelTests
{
    private readonly Recorder _actions = new();
    private readonly SidebarViewModel _sidebar;

    public SidebarViewModelTests() => _sidebar = new SidebarViewModel(_actions);

    private static ProjectProfile Project(string id, string name) => new() { Id = id, Name = name, Directory = Path.Combine(Path.GetTempPath(), name) };

    private static SessionInfo Session(string id, string project, string name = "PowerShell", string agent = "unknown") => new()
    {
        Id = id, Name = name, ProjectId = project, Executable = "pwsh.exe", Arguments = [], WorkingDirectory = "C:\\",
        AgentState = agent, Launch = new LaunchSpec(),
    };

    private static WorkspacePaneState Workspace(string id, string project, string name, params string[] sessions)
    {
        var workspace = new WorkspacePaneState { Id = id, ProjectId = project, Name = name, Panes = PaneLayout.Single(sessions[0]) };
        foreach (var extra in sessions.Skip(1)) workspace.Panes = PaneLayout.Split(workspace.Panes!, sessions[0], extra, "vertical");
        return workspace;
    }

    private SidebarInput Input(params ProjectProfile[] projects) => new()
    {
        Projects = projects,
        Sessions = [Session("s1", "p1"), Session("s2", "p1"), Session("s3", "p2", "Claude Code")],
        Workspaces = [Workspace("w1", "p1", "Main", "s1", "s2"), Workspace("w2", "p2", "Agent", "s3")],
        Attention = [],
        SelectedProjectId = "p1",
        SelectedWorkspaceId = "w1",
    };

    private string[] Keys() => _sidebar.Rows.Select(r => r.Key).ToArray();

    [Fact]
    public void Lists_each_project_with_its_workspaces_in_the_given_order()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")));
        Assert.Equal(["project:p1", "workspace:w1", "project:p2", "workspace:w2"], Keys());
        Assert.Equal(2, _sidebar.VisibleProjectCount);
        var main = Assert.IsType<WorkspaceRow>(_sidebar.Rows[1]);
        Assert.Equal(2, main.PaneCount);
        Assert.True(main.HasManyPanes);
        Assert.True(main.IsActive);
        Assert.False(_sidebar.Rows[0].IsActive); // its workspace is the active row, not the project
        Assert.True(((ProjectRow)_sidebar.Rows[0]).IsFirst);
        Assert.False(((ProjectRow)_sidebar.Rows[2]).IsFirst);
    }

    [Fact]
    public void An_unchanged_update_keeps_every_row_object()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")));
        var before = _sidebar.Rows.ToList();
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")));
        Assert.Equal(before, _sidebar.Rows, ReferenceEqualityComparer.Instance);
    }

    [Fact]
    public void A_rename_changes_the_row_in_place()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")));
        var row = (ProjectRow)_sidebar.Rows[0];
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var renamed = Project("p1", "alpha");
        renamed.Name = "Client A";
        _sidebar.Update(Input(renamed, Project("p2", "beta")));
        Assert.Same(row, _sidebar.Rows[0]);
        Assert.Equal("Client A", row.Name);
        Assert.Equal([nameof(ProjectRow.Name)], changed);
    }

    [Fact]
    public void Attention_rows_appear_on_top_and_rows_below_them_are_kept()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")));
        var before = _sidebar.Rows.ToList();
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")) with
        {
            Attention = [Session("s3", "p2", "Claude Code", AgentStates.Blocked)],
        });
        Assert.Equal(["attention-header", "attention:s3", "attention-separator"], Keys().Take(3));
        Assert.All(before, row => Assert.Contains(row, _sidebar.Rows));
    }

    [Fact]
    public void A_collapsed_project_hides_its_workspaces_until_a_filter_is_typed()
    {
        var input = Input(Project("p1", "alpha"), Project("p2", "beta")) with { CollapsedProjects = new HashSet<string> { "p1" } };
        _sidebar.Update(input);
        Assert.Equal(["project:p1", "project:p2", "workspace:w2"], Keys());
        Assert.True(((ProjectRow)_sidebar.Rows[0]).IsCollapsed);
        _sidebar.Update(input with { Filter = "Main" });
        Assert.Equal(["project:p1", "workspace:w1"], Keys());
    }

    [Fact]
    public void A_filter_with_no_match_shows_nothing()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")) with { Filter = "zzz" });
        Assert.Empty(_sidebar.Rows);
        Assert.Equal(0, _sidebar.VisibleProjectCount);
    }

    [Fact]
    public void Terminal_rows_show_only_when_enabled_and_the_active_one_takes_the_highlight()
    {
        var input = Input(Project("p1", "alpha"), Project("p2", "beta")) with { ShowTerminals = true, SelectedSessionId = "s2" };
        _sidebar.Update(input);
        Assert.Equal(["project:p1", "workspace:w1", "session:s1", "session:s2", "project:p2", "workspace:w2", "session:s3"], Keys());
        Assert.False(_sidebar.Rows[1].IsActive);
        Assert.True(_sidebar.Rows[3].IsActive);
        Assert.True(((WorkspaceRow)_sidebar.Rows[1]).ShowToggle);
    }

    [Fact]
    public void An_unread_blocked_terminal_marks_its_workspace()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")) with
        {
            Unread = new Dictionary<string, string> { ["s2"] = AgentStates.Blocked },
        });
        var main = (WorkspaceRow)_sidebar.Rows[1];
        Assert.True(main.HasUnread);
        Assert.True(main.UnreadIsBlocked);
    }

    [Fact]
    public void Row_commands_act_on_the_id_they_stand_for()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")) with
        {
            Tools = [("Claude Code", new ToolProfile { Id = "claude", Name = "Claude Code" })],
        });
        var project = (ProjectRow)_sidebar.Rows[2];
        project.RenameCommand.Execute(null);
        project.ToolChoices.Single().Command.Execute(null);
        ((WorkspaceRow)_sidebar.Rows[1]).MoveDownCommand.Execute(null);
        Assert.Equal(["rename-project p2", "new-workspace p2 claude", "move-workspace w1 1"], _actions.Calls);
    }

    [Fact]
    public void Favorite_toggle_command_and_label_follow_the_project()
    {
        _sidebar.Update(Input(Project("p1", "alpha"), Project("p2", "beta")));
        var project = (ProjectRow)_sidebar.Rows[2];
        project.ToggleFavoriteCommand.Execute(null);
        Assert.Contains("favorite-project p2", _actions.Calls);
        var favorite = Project("p1", "alpha");
        favorite.IsFavorite = true;
        _sidebar.Update(Input(favorite, Project("p2", "beta")));
        Assert.True(((ProjectRow)_sidebar.Rows[0]).IsFavorite);
        Assert.Equal(Strings.T("Project.Menu.Unfavorite"), ((ProjectRow)_sidebar.Rows[0]).FavoriteMenuLabel);
    }

    private sealed class Recorder : ISidebarActions
    {
        public List<string> Calls { get; } = [];
        private Task Log(string call) { Calls.Add(call); return Task.CompletedTask; }

        public Task SelectProjectAsync(string projectId) => Log($"select-project {projectId}");
        public void ToggleProjectCollapsed(string projectId) => Calls.Add($"toggle-project {projectId}");
        public Task NewWorkspaceAsync(string projectId, ToolProfile? tool = null) => Log($"new-workspace {projectId} {tool?.Id}".TrimEnd());
        public Task NewWorktreeAsync(string projectId) => Log($"new-worktree {projectId}");
        public void OpenProjectFolder(string projectId) => Calls.Add($"open-folder {projectId}");
        public void OpenProjectSettings(string projectId) => Calls.Add($"settings {projectId}");
        public Task RenameProjectAsync(string projectId) => Log($"rename-project {projectId}");
        public Task RelocateProjectAsync(string projectId) => Log($"relocate {projectId}");
        public Task RemoveProjectAsync(string projectId) => Log($"remove {projectId}");
        public Task ToggleFavoriteProjectAsync(string projectId) => Log($"favorite-project {projectId}");
        public Task SelectWorkspaceAsync(string workspaceId) => Log($"select-workspace {workspaceId}");
        public void ToggleWorkspaceCollapsed(string workspaceId) => Calls.Add($"toggle-workspace {workspaceId}");
        public Task RenameWorkspaceAsync(string workspaceId) => Log($"rename-workspace {workspaceId}");
        public void MoveWorkspace(string workspaceId, int delta) => Calls.Add($"move-workspace {workspaceId} {delta}");
        public void MoveWorkspaceTo(string workspaceId, string targetWorkspaceId) => Calls.Add($"move-workspace-to {workspaceId} {targetWorkspaceId}");
        public Task RestartWorkspaceAsync(string workspaceId) => Log($"restart {workspaceId}");
        public Task CloseWorkspaceAsync(string workspaceId) => Log($"close {workspaceId}");
        public Task SelectSessionAsync(string sessionId) => Log($"select-session {sessionId}");
        public void BeginSessionRename(string sessionId) => Calls.Add($"rename-session {sessionId}");
        public Task OpenAttentionAsync(string sessionId) => Log($"attention {sessionId}");
    }
}
