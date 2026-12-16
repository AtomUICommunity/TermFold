using System.Diagnostics;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private void BeginWorkspace(string projectId, string sessionId, string name)
    {
        SaveWorkspaceSnapshot();
        var workspace = new WorkspacePaneState { ProjectId = projectId, Name = name,
            Panes = PaneLayout.Single(sessionId), SelectedSessionId = sessionId };
        _layout.WorkspaceTabs.Add(workspace);
        WorkspaceLayout.Select(_layout, workspace, projectId);
    }

    /// <summary>Adds a terminal as another pane of the active workspace, or starts a workspace when none exists.</summary>
    private void AttachSessionToWorkspace(string projectId, string sessionId, string name, string orientation = "vertical")
    {
        var current = WorkspaceLayout.Current(_layout);
        if (current is null || current.ProjectId != projectId || current.Panes is null || current.SelectedSessionId is null)
        {
            BeginWorkspace(projectId, sessionId, name);
            return;
        }
        SaveWorkspaceSnapshot();
        current.Panes = PaneLayout.Split(current.Panes, current.SelectedSessionId, sessionId, orientation);
        current.SelectedSessionId = sessionId;
        WorkspaceLayout.Select(_layout, current, projectId);
        _layout.SelectedSessionId = sessionId;
    }

    private void RestoreRunningWorkspaces()
    {
        WorkspaceLayout.Migrate(_layout);
        foreach (var workspace in _layout.WorkspaceTabs)
        {
            var valid = _sessions.Where(s => s.ProjectId == workspace.ProjectId).Select(s => s.Id).ToHashSet();
            workspace.Panes = PaneLayout.Normalize(workspace.Panes, valid);
            var ids = PaneLayout.SessionIds(workspace.Panes).ToArray();
            if (!ids.Contains(workspace.SelectedSessionId)) workspace.SelectedSessionId = ids.FirstOrDefault();
            workspace.SecondarySessionId = ids.FirstOrDefault(id => id != workspace.SelectedSessionId);
        }
        _layout.WorkspaceTabs.RemoveAll(w => w.Panes is null);
        foreach (var entry in _layout.ActiveWorkspaceIds.Where(kv => !_layout.WorkspaceTabs.Any(w => w.Id == kv.Value)).ToList())
            _layout.ActiveWorkspaceIds.Remove(entry.Key);
        if (_layout.SelectedWorkspaceId is not null && !_layout.WorkspaceTabs.Any(w => w.Id == _layout.SelectedWorkspaceId))
            RestoreWorkspaceSnapshot(_layout.SelectedProjectId ?? _projects.FirstOrDefault()?.Id ?? "");
        var owned = _layout.WorkspaceTabs.SelectMany(w => PaneLayout.SessionIds(w.Panes)).ToHashSet();
        foreach (var session in _sessions.Where(s => !owned.Contains(s.Id) && _projects.Any(p => p.Id == s.ProjectId)))
            _layout.WorkspaceTabs.Add(new WorkspacePaneState { ProjectId = session.ProjectId!, Name = session.Name,
                Panes = PaneLayout.Single(session.Id), SelectedSessionId = session.Id });
    }

    private async Task RenameWorkspaceAsync(WorkspacePaneState workspace)
    {
        if (!_layout.WorkspaceTabs.Contains(workspace)) return;
        var dialog = new FormDialog(Localization.Strings.T("Workspace.RenameTitle"));
        var name = dialog.Text(Localization.Strings.T("Workspace.RenameLabel"), workspace.Name);
        dialog.Note(Localization.Strings.T("Workspace.RenameNote"));
        dialog.Actions(async () =>
        {
            var value = (name.Text ?? "").Trim();
            if (value.Length == 0) throw new ArgumentException(Localization.Strings.T("Workspace.NameEmptyErr"));
            if (value.Length > 60) throw new ArgumentException(Localization.Strings.T("Workspace.NameTooLongErr"));
            await ApplyWorkspaceRenameAsync(workspace, value);
        });
        await dialog.ShowDialog<bool>(this);
    }

    /// <summary>Renames a workspace in the tab bar, the sidebar and the persisted layout.</summary>
    internal async Task ApplyWorkspaceRenameAsync(WorkspacePaneState workspace, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_layout.WorkspaceTabs.Contains(workspace)) return;
        workspace.Name = name.Trim();
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();
    }

    /// <summary>Reorders workspaces inside their folder; order is persisted with the layout.</summary>
    internal void MoveWorkspace(WorkspacePaneState workspace, int delta)
    {
        var index = _layout.WorkspaceTabs.IndexOf(workspace);
        if (index < 0) return;
        var siblings = _layout.WorkspaceTabs.Where(candidate => candidate.ProjectId == workspace.ProjectId).ToList();
        var position = siblings.IndexOf(workspace);
        var targetPosition = position + delta;
        if (targetPosition < 0 || targetPosition >= siblings.Count) return;
        var targetIndex = _layout.WorkspaceTabs.IndexOf(siblings[targetPosition]);
        (_layout.WorkspaceTabs[index], _layout.WorkspaceTabs[targetIndex]) = (_layout.WorkspaceTabs[targetIndex], _layout.WorkspaceTabs[index]);
        _workspaceKey = ""; SaveLayout(); RenderNavigation();
    }

    private async Task SelectWorkspaceAsync(WorkspacePaneState workspace)
    {
        _zoomedSessionId = null;
        this.FindControl<Controls.TerminalFindBar>("TerminalFindBarControl")?.Close(restoreFocus: false);
        SaveWorkspaceSnapshot();
        WorkspaceLayout.Select(_layout, workspace, workspace.ProjectId);
        foreach (var id in PaneLayout.SessionIds(workspace.Panes)) _unreadSessions.Remove(id);
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
        await RefreshGitStatusAsync(force: true);
    }

    private async Task CloseWorkspaceAsync(WorkspacePaneState workspace)
    {
        if (!await ConfirmCloseSessionsAsync(PaneLayout.SessionIds(workspace.Panes))) return;
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            SaveWorkspaceSnapshot();
            foreach (var id in PaneLayout.SessionIds(workspace.Panes).ToArray())
            {
                if (_sessions.Any(s => s.Id == id && s.State == SessionStates.Running)) await _client.StopAsync(id);
                await _client.DeleteAsync(id); ReleaseTerminal(id);
                _sessions.RemoveAll(s => s.Id == id);
            }
            _layout.WorkspaceTabs.Remove(workspace);
            if (_layout.ActiveWorkspaceIds.GetValueOrDefault(workspace.ProjectId) == workspace.Id)
                _layout.ActiveWorkspaceIds.Remove(workspace.ProjectId);
            if (_layout.SelectedWorkspaceId == workspace.Id) RestoreWorkspaceSnapshot(workspace.ProjectId);
            _workspaceKey = ""; SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }

    private ContextMenu CreateProjectContextMenu(ProjectProfile project)
    {
        var open = new MenuItem { Header = Localization.Strings.T("Project.Menu.Open"), Icon = ThemeTokens.Icon(AntDesignIconKind.FolderOpenOutlined) };
        open.Click += (_, _) => OpenProjectDirectory(project.Directory);
        var create = new MenuItem { Header = Localization.Strings.T("Project.Menu.NewWorkspace"), Icon = ThemeTokens.Icon(AntDesignIconKind.PlusOutlined) };
        create.Click += async (_, _) => await Guard(async () => { SaveWorkspaceSnapshot(); RestoreWorkspaceSnapshot(project.Id); await CreateShellAsync(newWorkspace: true); });
        var newWithTool = new MenuItem { Header = Localization.Strings.T("Project.Menu.NewWithTool"), Icon = ThemeTokens.Icon(AntDesignIconKind.CodeOutlined) };
        foreach (var (_, label, preset) in BuildDefaultShellChoices())
        {
            var captured = preset;
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => await Guard(async () =>
            {
                SaveWorkspaceSnapshot();
                RestoreWorkspaceSnapshot(project.Id);
                await CreateShellAsync(newWorkspace: true, explicitTool: captured);
            });
            newWithTool.Items.Add(item);
        }
        var settings = new MenuItem { Header = Localization.Strings.T("Project.Menu.Settings"), Icon = ThemeTokens.Icon(AntDesignIconKind.SettingOutlined) };
        settings.Click += (_, _) =>
        {
            if (_layout.SelectedProjectId != project.Id)
            {
                SaveWorkspaceSnapshot();
                RestoreWorkspaceSnapshot(project.Id);
                SaveLayout(); RenderNavigation(); _ = RenderWorkspaceAsync();
            }
            ProjectSettingsClick(this, new Avalonia.Interactivity.RoutedEventArgs());
        };
        var rename = new MenuItem { Header = Localization.Strings.T("Project.Menu.Rename"), Icon = ThemeTokens.Icon(AntDesignIconKind.TagOutlined) };
        rename.Click += async (_, _) => await Guard(() => RenameProjectAsync(project));
        var relocate = new MenuItem { Header = Localization.Strings.T("Project.Menu.Relocate"), Icon = ThemeTokens.Icon(AntDesignIconKind.EditOutlined) };
        relocate.Click += async (_, _) => await Guard(() => RelocateProjectDirectoryAsync(project));
        var remove = new MenuItem { Header = Localization.Strings.T("Project.Menu.Remove"), IsDanger = true, Icon = ThemeTokens.Icon(AntDesignIconKind.DeleteOutlined) };
        remove.Click += async (_, _) => await Guard(() => RemoveProjectFromListAsync(project));
        return new ContextMenu { ItemsSource = new object[] { open, create, newWithTool, settings, rename, relocate, new Separator(), remove } };
    }

    private async Task RenameProjectAsync(ProjectProfile project)
    {
        var dialog = new FormDialog(Localization.Strings.T("Project.RenameTitle"));
        var nameInput = dialog.Text(Localization.Strings.T("Project.RenameLabel"), project.Name);
        dialog.Note(Localization.Strings.F("Project.RenameNote", project.Directory));
        dialog.Actions(async () =>
        {
            var raw = (nameInput.Text ?? "").Trim();
            if (raw.Length > 80) throw new ArgumentException(Localization.Strings.T("Project.NameTooLongErr"));
            var nextName = raw.Length > 0
                ? raw
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(project.Directory));
            if (string.IsNullOrWhiteSpace(nextName)) nextName = project.Directory;
            var updated = new ProjectProfile
            {
                Id = project.Id,
                Name = nextName,
                Directory = project.Directory,
                IsFavorite = project.IsFavorite,
                Environment = project.Environment
            };
            _store.SaveProject(updated);
            var idx = _projects.FindIndex(p => p.Id == project.Id);
            if (idx >= 0) _projects[idx] = updated;
            RenderNavigation();
            await Task.CompletedTask;
        });
        await dialog.ShowDialog<bool>(this);
    }

    private async Task RelocateProjectDirectoryAsync(ProjectProfile project)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = Localization.Strings.F("Project.RelocateTitle", project.Name),
            AllowMultiple = false
        });
        var folder = picked.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var updated = new ProjectProfile
        {
            Id = project.Id, Name = project.Name, Directory = folder,
            IsFavorite = project.IsFavorite, Environment = project.Environment
        };
        _store.SaveProject(updated);
        var idx = _projects.FindIndex(p => p.Id == project.Id);
        if (idx >= 0) _projects[idx] = updated;
        RenderNavigation(); await RefreshGitStatusAsync(force: true);

    }

    private static void OpenProjectDirectory(string path)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
        start.ArgumentList.Add(path); Process.Start(start);
    }

    private async Task RemoveProjectFromListAsync(ProjectProfile project)
    {
        if (!await ConfirmAsync(Localization.Strings.T("Project.RemoveTitle"), Localization.Strings.F("Project.RemoveConfirm", project.Name))) return;
        foreach (var workspace in _layout.WorkspaceTabs.Where(w => w.ProjectId == project.Id).ToArray()) await CloseWorkspaceAsync(workspace);
        _store.DeleteProject(project.Id); _projects.RemoveAll(p => p.Id == project.Id);
        WorkspaceLayout.RemoveProject(_layout, project.Id);
        if (_layout.SelectedProjectId is null && _projects.FirstOrDefault() is { } next) RestoreWorkspaceSnapshot(next.Id);
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); await RefreshGitStatusAsync(force: true);
    }
}
