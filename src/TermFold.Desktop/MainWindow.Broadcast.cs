using Serilog;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private string? _broadcastWorkspace;
    private HashSet<string> _broadcastTargets = [];
    private HashSet<string> RunningPanes()
    {
        var panes = PaneLayout.SessionIds(_layout.Panes).ToHashSet();
        return _sessions.Where(s => panes.Contains(s.Id) && s.State == SessionStates.Running)
            .Select(s => s.Id).ToHashSet();
    }

    private async Task ChooseBroadcastAsync()
    {
        if (_broadcastInput) { ToggleBroadcastInput(); return; }
        var workspace = _layout.SelectedWorkspaceId;
        var running = RunningPanes();
        if (running.Count < 2 || workspace is null)
        {
            Notice(Localization.Strings.T("Broadcast.TooFew"));
            return;
        }
        var dialog = new FormDialog(Localization.Strings.T("Broadcast.Targets"), 460);
        var choices = _sessions.Where(s => running.Contains(s.Id))
            .ToDictionary(s => s.Id, s => dialog.Check(DisplayPaneTitle(s), true));
        dialog.Actions(() =>
        {
            if (workspace != _layout.SelectedWorkspaceId || _broadcastInput) return Task.CompletedTask;
            var selected = RunningPanes();
            selected.RemoveWhere(id => !choices.TryGetValue(id, out var check) || check.IsChecked != true);
            if (selected.Count < 2) throw new InvalidOperationException(Localization.Strings.T("Broadcast.TooFew"));
            ToggleBroadcastInput(selected);
            return Task.CompletedTask;
        }, Localization.Strings.T("Palette.Broadcast"));
        await dialog.ShowDialog<bool>(this);
    }

    private void ToggleBroadcastInput(HashSet<string>? targets = null)
    {
        _broadcastInput = !_broadcastInput;
        _broadcastWorkspace = _broadcastInput ? _layout.SelectedWorkspaceId : null;
        _broadcastTargets = _broadcastInput ? targets ?? RunningPanes() : [];
        Notice(Localization.Strings.T(_broadcastInput ? "Broadcast.On" : "Broadcast.Off"));
        C<AtomUI.Desktop.Controls.TextBlock>("HostStatus").Text =
            (_broadcastInput ? Localization.Strings.T("Status.HostBroadcastPrefix") : "") +
            Localization.Strings.F("Status.HostRunning", _sessions.Count(s => s.State == SessionStates.Running));
        UpdatePaneHighlights();
        UpdateZoomBroadcastBadges();
    }

    private void ValidateBroadcast()
    {
        if (_broadcastInput && !SessionPolicies.CanBroadcast(_broadcastWorkspace, _layout.SelectedWorkspaceId,
            _broadcastTargets, RunningPanes())) ToggleBroadcastInput();
    }

    private async Task<int> BroadcastToSiblingPanesAsync(string activeId, ReadOnlyMemory<byte> bytes)
    {
        var written = 0;
        if (!_broadcastInput || bytes.Length == 0) return written;
        ValidateBroadcast();
        var targets = _broadcastTargets;
        if (!targets.Contains(activeId)) return written;
        var failed = 0;
        foreach (var id in targets)
        {
            if (id == activeId) continue;
            if (targets != _broadcastTargets || _broadcastWorkspace != _layout.SelectedWorkspaceId) return written;
            if (!_connections.TryGetValue(id, out var conn)) { failed++; continue; }
            try
            {
                await conn.WriterStream.WriteAsync(bytes);
                written += bytes.Length;
                await conn.WriterStream.FlushAsync();
            }
            catch (Exception ex) { failed++; Log.Warning(ex, "Broadcast failed for {SessionId}", id); }
        }
        if (failed == 0 || targets != _broadcastTargets) return written;
        ToggleBroadcastInput();
        Notice(Localization.Strings.F("Broadcast.Failed", failed), true);
        return written;
    }
}
