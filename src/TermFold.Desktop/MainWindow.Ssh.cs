using System.Collections.Concurrent;
using Avalonia.Controls;
using TermFold.Data;
using TermFold.Protocol;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly ConcurrentDictionary<string, int> _sshReconnectAttempts = new(StringComparer.Ordinal);

    internal static string? SshHostSpecFor(SessionInfo session)
    {
        if (!SshReconnectPolicy.IsSshExecutable(session.Executable)) return null;
        var args = session.Launch.Arguments;
        string? host = null;
        var port = 22;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "-p" && i + 1 < args.Count && int.TryParse(args[i + 1], out var parsedPort)) { port = parsedPort; i++; continue; }
            if (arg == "-i" || arg == "-J" || arg == "-o" || arg == "-L" || arg == "-R" || arg == "-D") { i++; continue; }
            if (arg.StartsWith('-')) continue;
            host = arg;
            break;
        }
        return string.IsNullOrWhiteSpace(host) ? null : SftpService.BuildHostSpec(null, host, port);
    }

    private void UpdateSftpPanel()
    {
        if (this.FindControl<Controls.SftpSidebarPanel>("SftpPanelControl") is not { } panel) return;
        var spec = Session is { } session ? SshHostSpecFor(session) : null;
        if (spec is null)
        {
            panel.IsVisible = false;
            return;
        }
        panel.IsVisible = true;
        panel.Open(spec);
    }

    private void ScheduleSshReconnect(SessionInfo session)
    {
        if (!SshReconnectPolicy.ShouldAutoReconnect(session.Executable, session.ExitCode)) return;
        if (_sshReconnectAttempts.ContainsKey(session.Id)) return;
        _sshReconnectAttempts[session.Id] = 1;
        _ = Task.Run(async () =>
        {
            try
            {
                for (var attempt = 0; attempt < SshReconnectPolicy.MaxAttempts; attempt++)
                {
                    await Task.Delay(SshReconnectPolicy.DelayForAttempt(attempt), _windowClosedCts.Token);
                    var ok = false;
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        if (_quitting) return;
                        var current = _sessions.FirstOrDefault(s => s.Id == session.Id);
                        if (current is null || current.State == SessionStates.Running) { ok = true; return; }
                        try
                        {
                            _attention.Acknowledge(session.Id);
                            Notice(Localization.Strings.F("Ssh.Reconnecting", attempt + 1, SshReconnectPolicy.MaxAttempts));
                            await RestartSessionAsync(session.Id);
                            ok = true;
                        }
                        catch (Exception ex)
                        {
                            Log.Debug(ex, "SSH reconnect attempt {Attempt} failed", attempt + 1);
                        }
                    });
                    if (ok)
                    {
                        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => Notice(Localization.Strings.T("Ssh.Reconnected")));
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally { _sshReconnectAttempts.TryRemove(session.Id, out _); }
        });
    }
}
