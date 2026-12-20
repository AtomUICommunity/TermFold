using System.Text.Json;
using Avalonia;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private static PaneNode? ClonePanes(PaneNode? node) => node is null ? null : new PaneNode
    {
        Id = node.Id,
        SessionId = node.SessionId,
        First = ClonePanes(node.First),
        Second = ClonePanes(node.Second),
        Orientation = node.Orientation,
        Ratio = node.Ratio
    };

    private static WorkspacePaneState CloneWorkspace(WorkspacePaneState workspace) => new()
    {
        Id = workspace.Id,
        ProjectId = workspace.ProjectId,
        Name = workspace.Name,
        SelectedSessionId = workspace.SelectedSessionId,
        SecondarySessionId = workspace.SecondarySessionId,
        SplitOrientation = workspace.SplitOrientation,
        Panes = ClonePanes(workspace.Panes)
    };

    internal async Task OpenNewWindowAsync()
    {
        if (Application.Current is App app)
            app.OpenSecondaryWindow(this, Project?.Id);
        await Task.CompletedTask;
    }

    internal async Task OpenWorkspaceInNewWindowAsync(string workspaceId)
    {
        if (Application.Current is App app)
            app.OpenSecondaryWindow(this, null, workspaceId);
        await Task.CompletedTask;
    }

    /// <summary>Finds and clones a workspace for a tear-off window without touching ownership yet.</summary>
    internal WorkspacePaneState? PrepareWorkspaceForTransfer(string workspaceId)
    {
        var workspace = _layout.WorkspaceTabs.FirstOrDefault(w => w.Id == workspaceId);
        return workspace is null || PaneLayout.SessionIds(workspace.Panes).Any(_closingSessions.Contains)
            ? null : CloneWorkspace(workspace);
    }

    /// <summary>Detaches the workspace from this window and hands its session claims to the new window.</summary>
    internal void CompleteWorkspaceTransfer(WorkspacePaneState transferred, MainWindow target)
    {
        var source = _layout.WorkspaceTabs.FirstOrDefault(w => w.Id == transferred.Id);
        if (source is not null)
        {
            foreach (var id in PaneLayout.SessionIds(source.Panes))
            {
                ReleaseTerminal(id);
                if (SessionWindowClaimTable.Transfer(id, this, target))
                    TransferSshRetries(id, target);
            }
            _layout.WorkspaceTabs.Remove(source);
            if (_layout.ActiveWorkspaceIds.GetValueOrDefault(source.ProjectId) == source.Id)
                _layout.ActiveWorkspaceIds.Remove(source.ProjectId);
            if (_layout.SelectedWorkspaceId == source.Id)
                RestoreWorkspaceSnapshot(source.ProjectId);
            _workspaceKey = "";
            SaveLayout();
            RenderNavigation();
            _ = RenderWorkspaceAsync();
        }
    }

    /// <summary>Called on the primary when a secondary window closes: its workspaces become available again.</summary>
    internal void AdoptWorkspacesFromSecondary(MainWindow secondary)
    {
        if (!IsPrimaryWindow) return;
        // Quit saves one final layout after all secondary windows have detached.
        if (secondary._layout.WorkspaceTabs.Any(w => _catalog.Find(w.ProjectId) is null)) _catalog.Reload();
        var adopted = false;
        foreach (var workspace in secondary._layout.WorkspaceTabs)
        {
            if (_layout.WorkspaceTabs.Any(w => w.Id == workspace.Id)) continue;
            if (!_projects.Any(p => p.Id == workspace.ProjectId)) continue;
            foreach (var id in PaneLayout.SessionIds(workspace.Panes))
                if (SessionWindowClaimTable.TryClaim(id, this))
                    secondary.TransferSshRetries(id, this);
            _layout.WorkspaceTabs.Add(workspace);
            adopted = true;
        }
        if (!adopted || _quitting) return;
        _workspaceKey = "";
        SaveLayout();
        RenderNavigation();
        _ = RenderWorkspaceAsync();
        _ = RefreshAsync(skipGit: true);
    }

    internal void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == Avalonia.Controls.WindowState.Minimized) WindowState = Avalonia.Controls.WindowState.Normal;
        Activate();
        FocusActiveTerminal();
    }

    /// <summary>Activates another window that owns one of these sessions instead of stealing its attachment.</summary>
    internal bool TryActivateOtherOwner(IEnumerable<string> sessionIds)
    {
        foreach (var id in sessionIds)
        {
            if (SessionWindowClaimTable.OwnerOf(id) is MainWindow owner && !ReferenceEquals(owner, this))
            {
                owner.BringToFront();
                return true;
            }
        }
        return false;
    }

    internal void ClaimWorkspaceSessions(WorkspacePaneState workspace)
    {
        foreach (var id in PaneLayout.SessionIds(workspace.Panes))
            SessionWindowClaimTable.TryClaim(id, this);
    }
}
