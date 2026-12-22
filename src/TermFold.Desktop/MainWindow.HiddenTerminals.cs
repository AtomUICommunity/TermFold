using Avalonia.Controls;
using TermFold.Data;
using TermFold.Protocol;
using TermFold.Sessions;

namespace TermFold.Desktop;

/// <summary>
/// Terminals of recently used workspaces stay alive while hidden, so switching back shows them as they were.
/// The others are released, and the host replays their output when they are shown again.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Hides what left the screen and releases every hidden terminal beyond the kept workspaces.</summary>
    private void TrimHiddenTerminals(HashSet<string> visible)
    {
        var kept = _workspaceMru.Where(id => id != _layout.SelectedWorkspaceId)
            .Select(id => _layout.WorkspaceTabs.FirstOrDefault(w => w.Id == id)).OfType<WorkspacePaneState>()
            .Take(KeptWorkspaceLimit).SelectMany(w => PaneLayout.SessionIds(w.Panes)).ToHashSet();
        foreach (var id in _terminals.Keys.Where(id => !visible.Contains(id)).ToList())
        {
            if (kept.Contains(id) && CanKeepHidden(id, _sessions.FirstOrDefault(s => s.Id == id))) HideTerminal(id);
            else ReleaseTerminal(id);
        }
        // One that lost its connection while hidden attaches afresh instead of showing stale output.
        foreach (var id in visible.Where(id => !_terminalHosts.ContainsKey(id) && _connections.GetValueOrDefault(id) is PipePtyConnection { ConnectionError: not null }).ToList())
            ReleaseTerminal(id);
    }

    private const int MaxKeptWorkspaces = 5;

    private int KeptWorkspaceLimit => Math.Clamp(_settings.KeptWorkspaces, 0, MaxKeptWorkspaces);

    /// <summary>A hidden terminal whose process ended, was replaced or lost its connection must attach afresh.</summary>
    private void ReleaseStaleHiddenTerminals(IReadOnlyDictionary<string, SessionInfo> previous)
    {
        var visible = PaneLayout.SessionIds(_layout.Panes).ToHashSet();
        foreach (var id in _terminals.Keys.Where(id => !visible.Contains(id)).ToList())
        {
            var session = _sessions.FirstOrDefault(s => s.Id == id);
            if (!CanKeepHidden(id, session) || (previous.TryGetValue(id, out var old) && old.Pid != session!.Pid)) ReleaseTerminal(id);
        }
    }

    private bool CanKeepHidden(string id, SessionInfo? session) => session is { State: SessionStates.Running }
        && _connections.TryGetValue(id, out var connection) && connection is not PipePtyConnection { ConnectionError: not null };

    private void HideTerminal(string id)
    {
        if (!_terminalHosts.Remove(id, out var host)) return;
        var terminal = _terminals[id];
        host.Children.Remove(terminal);
        CloseBarsOf(terminal);
    }

    /// <summary>The find and AI bars act on one terminal and go when it does.</summary>
    private void CloseBarsOf(Iciclecreek.Terminal.TerminalControl terminal)
    {
        this.FindControl<Controls.TerminalFindBar>("TerminalFindBarControl")?.CloseIfTarget(terminal);
        this.FindControl<Controls.AiCommandBar>("AiCommandBarControl")?.CloseIfTarget(terminal);
        ClearHoveredLink();
    }
}
