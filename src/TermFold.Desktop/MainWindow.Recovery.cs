using Avalonia.Controls;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private string? _notifiedHostVersion;
    private bool _pendingHostUpdate;

    /// <summary>Build metadata after '+' is irrelevant; only the actual version matters.</summary>
    internal static string? NormalizeVersion(string? version) =>
        version?.Split('+')[0].Trim() is { Length: > 0 } value ? value : null;

    /// <summary>Warns at most once per stale host version instead of on every refresh.</summary>
    internal static bool NeedsHostVersionNotice(string? hostVersion, string? appVersion, string? notifiedVersion) =>
        hostVersion is not null && appVersion is not null && hostVersion != appVersion && notifiedVersion != hostVersion;

    private async Task CheckHostVersionAsync()
    {
        try
        {
            var host = await _client.GetHostInfoAsync();
            if (!host.SupportsConfirmedShutdown)
            {
                _pendingHostUpdate = false;
                Notice(() => Localization.Strings.T("Recovery.LegacyShutdown"), true);
                return;
            }
            var current = typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
            var hostVersion = NormalizeVersion(host.ProgramVersion);
            var appVersion = NormalizeVersion(current);
            if (!NeedsHostVersionNotice(hostVersion, appVersion, _notifiedHostVersion)) return;
            _notifiedHostVersion = hostVersion;
            var detail = Localization.Strings.F("Recovery.StaleHostDetail", hostVersion ?? Localization.Strings.T("Pane.Menu.UnknownExit"), appVersion ?? Localization.Strings.T("Pane.Menu.UnknownExit"));
            // The host outlives the UI on purpose (tray close keeps sessions), so an idle host left over
            // from a previous build is replaced automatically; running sessions defer it until they exit.
            if (_sessions.All(session => session.State != SessionStates.Running))
            {
                Notice(Localization.Strings.F("Recovery.SwitchingHost", detail));
                await RestartIdleHostAsync();
            }
            else
            {
                _pendingHostUpdate = true;
                Notice(Localization.Strings.F("Recovery.DeferredHostSwitch", detail));
            }
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Host version check failed"); }
    }

    private async Task RestartIdleHostAsync()
    {
        if (_sessions.Any(s => s.State == SessionStates.Running)) { Notice(Localization.Strings.T("Recovery.RunningStopsRestart")); return; }
        await _refreshGate.WaitAsync();
        try
        {
            if (!await _client.ShutdownConfirmedAsync(new HashSet<RunningProcess>()))
            {
                _pendingHostUpdate = true;
                Notice(Localization.Strings.T("Recovery.RunningStopsRestart"));
                return;
            }
            await _client.EnsureHostAsync();
            _hostConnected = true;
            _notifiedHostVersion = null;
            _pendingHostUpdate = false;
            HideNotice();
        }
        catch (TermFold.Sessions.SessionException ex) when (ex.Code == ErrorCodes.LegacyShutdown)
        {
            _pendingHostUpdate = false;
            Notice(() => Localization.Strings.T("Recovery.LegacyShutdown"), true);
            return;
        }
        finally { _refreshGate.Release(); }
        await RefreshAsync();
        await CheckHostVersionAsync();
    }

    private bool ShouldCloseExited(SessionInfo session) =>
        SessionPolicies.ShouldCloseExited(session, _settings.CloseOnExit, _settings.RestoreOnHostRestart);

    private async Task HandleRestoredSessionsAsync()
    {
        var restored = _sessions.Where(s => s.CanRecover && _restorationHandled.Add(s.Id)).ToArray();
        if (restored.Length == 0) return;
        foreach (var session in restored) ReleaseTerminal(session.Id);
        _workspaceKey = "";
        if (_settings.RestoreOnHostRestart == "auto")
        {
            foreach (var session in restored)
            {
                try { await RestartSessionCoreAsync(session, resume: AgentResume.CanResume(session)); }
                catch (Exception ex) { ShowError(ex); }
            }
            _sessions = await ListWindowSessionsAsync();
        }
        else if (_settings.RestoreOnHostRestart == "ask")
            Notice(() => Localization.Strings.F("Recovery.RestoredNotice", restored.Length), () => Localization.Strings.T("Recovery.RestoreAllBtn"),
                () => RestoreAllAsync(restored.Select(s => s.Id).ToArray()), persist: true);
    }

    /// <summary>Starts every listed terminal again, resuming the agent conversations that can be resumed.</summary>
    private async Task RestoreAllAsync(IReadOnlyList<string> ids)
    {
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            foreach (var id in ids)
            {
                if (_sessions.FirstOrDefault(s => s.Id == id) is not { CanRecover: true } session) continue;
                try { await RestartSessionCoreAsync(session, resume: AgentResume.CanResume(session)); }
                catch (Exception ex) { ShowError(ex); }
            }
            _sessions = await ListWindowSessionsAsync();
            RenderNavigation(); await RenderWorkspaceAsync();
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }

    private async Task RestartSessionCoreAsync(SessionInfo target, bool resume = false)
    {
        var id = target.Id;
        await VerifyRegionForLaunchAsync(target.Launch);
        if (resume && !AgentResume.CanResume(target))
        {
            Notice(Localization.Strings.T("Recovery.NoResumeFallback"));
            resume = false;
        }
        try
        {
            var restarted = await _client.RestartAsync(id, resume ? "resume" : "original",
                expected: new RunningProcess(id, target.Pid, target.CreatedAt));
            ApplyRestart(id, restarted);
        }
        catch (TermFold.Sessions.SessionException ex) when (ex.Code == ErrorCodes.SessionChanged)
        {
            _sessions = await ListWindowSessionsAsync();
            _workspaceKey = "";
            Notice(() => Localization.Strings.T("Recovery.TasksChanged"), true);
        }
    }

    private void ApplyRestart(string id, SessionInfo restarted)
    {
        _restorationHandled.Remove(id);
        ReleaseTerminal(id);
        var index = _sessions.FindIndex(s => s.Id == id);
        if (index >= 0) _sessions[index] = restarted;
        _workspaceKey = "";
    }

    private async Task RestartSessionAsync(string id, bool resume = false)
    {
        if (_sessions.FirstOrDefault(s => s.Id == id) is not { } target)
        {
            return;
        }
        if (target.State == SessionStates.Running
            && !await ConfirmAsync(Localization.Strings.T(resume ? "Recovery.ResumeTitle" : "Recovery.RestartTitle"), Localization.Strings.T(resume ? "Recovery.ResumeConfirm" : "Recovery.RestartConfirm"))) return;
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            await RestartSessionCoreAsync(target, resume);
            RenderNavigation(); await RenderWorkspaceAsync();
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }
    private async Task RestartWorkspaceAsync(WorkspacePaneState workspace)
    {
        var ids = PaneLayout.SessionIds(workspace.Panes).ToArray();
        var targets = _sessions.Where(s => ids.Contains(s.Id)).ToArray();
        if (targets.Any(s => s.State == SessionStates.Running)
            && !await ConfirmAsync(Localization.Strings.T("Recovery.RestartAllTitle"), Localization.Strings.T("Recovery.RestartAllConfirm"))) return;
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            foreach (var target in targets)
            {
                await RestartSessionCoreAsync(target);
            }
            RenderNavigation(); await RenderWorkspaceAsync();
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }

    private void RememberClosedSession(SessionInfo session)
    {
        _recentlyClosed.Insert(0, session);
        if (_recentlyClosed.Count > 12) _recentlyClosed.RemoveAt(_recentlyClosed.Count - 1);
    }

    private async Task<bool> ConfirmCloseSessionsAsync(IEnumerable<string> ids)
    {
        var selected = ids.ToHashSet();
        var count = _sessions.Count(s => selected.Contains(s.Id) && s.State == SessionStates.Running);
        return await ConfirmRunningCountAsync(count);
    }

    private async Task<bool> ConfirmRunningCountAsync(int count)
    {
        if (!_settings.ConfirmCloseRunningSessions || count == 0) return true;
        var dialog = new FormDialog(Localization.Strings.T("Recovery.CloseRunningTitle"), 460);
        dialog.Note(Localization.Strings.F("Recovery.CloseRunningNote", count));
        var skip = dialog.Check(Localization.Strings.T("Recovery.CloseRunningDontAsk"), false);
        dialog.Actions(() =>
        {
            if (skip.IsChecked == true) { _settings.ConfirmCloseRunningSessions = false; SaveSettings(); }
            return Task.CompletedTask;
        }, Localization.Strings.T("Recovery.CloseRunningBtn"));
        return await dialog.ShowDialog<bool>(this);
    }
}
