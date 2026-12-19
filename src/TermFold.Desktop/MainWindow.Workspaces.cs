using System.Diagnostics;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using TermFold.Data;
using TermFold.Protocol;
using Serilog;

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
        foreach (var session in _sessions.Where(s => !owned.Contains(s.Id) && _projects.Any(p => p.Id == s.ProjectId)
            && !SessionWindowClaimTable.IsClaimedByOther(s.Id, this)))
        {
            if (TryPlaceNear(session)) continue;
            _layout.WorkspaceTabs.Add(new WorkspacePaneState { ProjectId = session.ProjectId!, Name = session.Name,
                Panes = PaneLayout.Single(session.Id), SelectedSessionId = session.Id });
        }
        foreach (var workspace in _layout.WorkspaceTabs) ClaimWorkspaceSessions(workspace);
    }

    /// <summary>
    /// A terminal started with "termfold new --split &lt;id&gt;" joins the workspace of that terminal, beside it
    /// (right) or below it (down), instead of opening a workspace of its own.
    /// </summary>
    private bool TryPlaceNear(SessionInfo session)
    {
        if (session.Launch.PlaceNear is not { Length: > 0 } anchor) return false;
        var host = _layout.WorkspaceTabs.FirstOrDefault(w => w.ProjectId == session.ProjectId && PaneLayout.SessionIds(w.Panes).Contains(anchor));
        if (host is null) return false;
        var orientation = session.Launch.PlaceDirection == "down" ? "horizontal" : "vertical";
        try
        {
            var current = WorkspaceLayout.Current(_layout) == host;
            host.Panes = PaneLayout.Split(current ? _layout.Panes ?? host.Panes : host.Panes, anchor, session.Id, orientation);
            if (current) _layout.Panes = host.Panes;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // The workspace is full (or the anchor moved): a workspace of its own still shows the terminal.
            Log.Debug(ex, "Could not place {SessionId} next to {Anchor}", session.Id, anchor);
            return false;
        }
    }

    private async Task RenameWorkspaceAsync(WorkspacePaneState workspace)
    {
        if (!_layout.WorkspaceTabs.Contains(workspace)) return;
        var dialog = new FormDialog(Localization.Strings.T("Workspace.RenameTitle"));
        var name = dialog.Text(Localization.Strings.T("Workspace.RenameLabel"), workspace.Name);
        dialog.Note(Localization.Strings.T("Workspace.RenameNote"));
        dialog.Actions(async () =>
        {
            var value = DisplayNames.Check(name.Text);
            if (value.Length == 0) throw new ArgumentException(Localization.Strings.T("Workspace.NameEmptyErr"));
            await ApplyWorkspaceRenameAsync(workspace, value);
        });
        await dialog.ShowDialog<bool>(this);
    }

    /// <summary>Renames a workspace in the tab bar, the sidebar and the persisted layout.</summary>
    internal async Task ApplyWorkspaceRenameAsync(WorkspacePaneState workspace, string name)
    {
        name = DisplayNames.Check(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_layout.WorkspaceTabs.Contains(workspace)) return;
        workspace.Name = name;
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

    /// <summary>Moves a workspace to the place of another of the same project; those between shift by one.</summary>
    internal void MoveWorkspaceTo(WorkspacePaneState workspace, WorkspacePaneState target)
    {
        if (workspace == target || workspace.ProjectId != target.ProjectId) return;
        var from = _layout.WorkspaceTabs.IndexOf(workspace);
        var to = _layout.WorkspaceTabs.IndexOf(target);
        if (from < 0 || to < 0) return;
        _layout.WorkspaceTabs.RemoveAt(from);
        // After the removal the target's index already shifted when moving down, so the workspace lands after it.
        _layout.WorkspaceTabs.Insert(to, workspace);
        _workspaceKey = ""; SaveLayout(); RenderNavigation();
    }

    /// <summary>Moves a pane into another workspace of the same project, or into a new workspace when target is null.</summary>
    internal async Task MovePaneToWorkspaceAsync(string sessionId, string? targetWorkspaceId)
    {
        SaveWorkspaceSnapshot();
        var source = _layout.WorkspaceTabs.FirstOrDefault(w => PaneLayout.SessionIds(w.Panes).Contains(sessionId));
        if (source is null) return;
        if (targetWorkspaceId is not null && targetWorkspaceId == source.Id) return;
        WorkspacePaneState target;
        if (targetWorkspaceId is null)
        {
            var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
            target = new WorkspacePaneState
            {
                ProjectId = source.ProjectId,
                Name = session is null ? source.Name : DisplayPaneTitle(session),
                Panes = PaneLayout.Single(sessionId),
                SelectedSessionId = sessionId
            };
            _layout.WorkspaceTabs.Add(target);
        }
        else
        {
            var found = _layout.WorkspaceTabs.FirstOrDefault(w => w.Id == targetWorkspaceId);
            if (found is null || found.ProjectId != source.ProjectId) return;
            target = found;
        }
        var sourceIds = PaneLayout.SessionIds(source.Panes).Where(id => id != sessionId).ToHashSet(StringComparer.Ordinal);
        source.Panes = PaneLayout.Normalize(source.Panes, sourceIds);
        if (source.SelectedSessionId == sessionId)
            source.SelectedSessionId = PaneLayout.SessionIds(source.Panes).FirstOrDefault() ?? sourceIds.FirstOrDefault();
        source.SecondarySessionId = PaneLayout.SessionIds(source.Panes).FirstOrDefault(id => id != source.SelectedSessionId);
        if (target.Panes is null || !PaneLayout.SessionIds(target.Panes).Any())
        {
            target.Panes = PaneLayout.Single(sessionId);
        }
        else
        {
            var anchor = target.SelectedSessionId is { } selected && PaneLayout.SessionIds(target.Panes).Contains(selected)
                ? selected : PaneLayout.SessionIds(target.Panes).First();
            target.Panes = PaneLayout.Split(target.Panes, anchor, sessionId, "vertical");
        }
        target.SelectedSessionId = sessionId;
        _zoomedSessionId = null;
        if (source.Panes is null)
        {
            _layout.WorkspaceTabs.Remove(source);
            WorkspaceLayout.Select(_layout, target, target.ProjectId);
        }
        else if (_layout.SelectedWorkspaceId == source.Id)
        {
            _layout.Panes = source.Panes;
            _layout.SelectedSessionId = source.SelectedSessionId;
            _layout.SecondarySessionId = source.SecondarySessionId;
        }
        else if (_layout.SelectedWorkspaceId == target.Id)
        {
            _layout.Panes = target.Panes;
            _layout.SelectedSessionId = target.SelectedSessionId;
            _layout.SecondarySessionId = target.SecondarySessionId ?? PaneLayout.SessionIds(target.Panes).FirstOrDefault(id => id != target.SelectedSessionId);
        }
        _workspaceKey = "";
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
    }

    private async Task SelectWorkspaceAsync(WorkspacePaneState workspace)
    {
        if (TryActivateOtherOwner(PaneLayout.SessionIds(workspace.Panes))) return;
        _zoomedSessionId = null;
        this.FindControl<Controls.TerminalFindBar>("TerminalFindBarControl")?.Close(restoreFocus: false);
        this.FindControl<Controls.AiCommandBar>("AiCommandBarControl")?.Close(restoreFocus: false);
        SaveWorkspaceSnapshot();
        NoteWorkspaceUsed(_layout.SelectedWorkspaceId);
        WorkspaceLayout.Select(_layout, workspace, workspace.ProjectId);
        NoteWorkspaceUsed(workspace.Id);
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
                SessionWindowClaimTable.Release(id, this);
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

    private async Task RenameProjectAsync(ProjectProfile project)
    {
        var dialog = new FormDialog(Localization.Strings.T("Project.RenameTitle"));
        var nameInput = dialog.Text(Localization.Strings.T("Project.RenameLabel"), project.Name);
        dialog.Note(Localization.Strings.F("Project.RenameNote", project.Directory));
        dialog.Actions(() =>
        {
            _catalog.Rename(project.Id, nameInput.Text);
            RenderNavigation();
            return Task.CompletedTask;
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
        _catalog.Relocate(project.Id, folder);
        RenderNavigation(); await RefreshGitStatusAsync(force: true);
    }

    private static void OpenProjectDirectory(string path)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
        start.ArgumentList.Add(path); Process.Start(start);
    }

    /// <summary>Removes a project after one confirmation, asked over <paramref name="confirmOwner"/> (the main window by default).</summary>
    private async Task RemoveProjectFromListAsync(ProjectProfile project, TopLevel? confirmOwner = null)
    {
        if (!await ConfirmAsync(Localization.Strings.T("Project.RemoveTitle"), Localization.Strings.F("Project.RemoveConfirm", project.Name), confirmOwner)) return;
        foreach (var workspace in _layout.WorkspaceTabs.Where(w => w.ProjectId == project.Id).ToArray()) await CloseWorkspaceAsync(workspace);
        _catalog.Remove(project.Id);
        WorkspaceLayout.RemoveProject(_layout, project.Id);
        if (_layout.SelectedProjectId is null && _projects.FirstOrDefault() is { } next) RestoreWorkspaceSnapshot(next.Id);
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); await RefreshGitStatusAsync(force: true);
    }
}
