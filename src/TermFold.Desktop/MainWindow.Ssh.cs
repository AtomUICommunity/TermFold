using System.Collections.Concurrent;
using Avalonia.Controls;
using TermFold.Data;
using TermFold.Protocol;
using Serilog;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    // One dispatcher task follows the session, including its original backoff deadline.
    private sealed class PendingReconnect(MainWindow owner)
    {
        public MainWindow Owner = owner;
    }

    private readonly Dictionary<string, PendingReconnect> _sshReconnectAttempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (RunningProcess Process, int Attempts)> _sshRetries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _manualSftpSpecs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _detectedChildSshSpecs = new(StringComparer.Ordinal);
    private string? _sftpDismissedSessionId;
    private bool _sftpWired;
    private Avalonia.Threading.DispatcherTimer? _sshChildTimer;
    private int _sshChildProbing;
    private (string Id, long Offset) _sshProbeSeen;
    private int _sshProbeRepeats;

    internal static string? SshHostSpecFor(SessionInfo session)
    {
        if (!SshReconnectPolicy.IsSshExecutable(session.Executable)) return null;
        return SshHostSpecFromArgs(session.Launch.Arguments);
    }

    internal static string? SshHostSpecFromArgs(IReadOnlyList<string> args)
    {
        string? host = null;
        string? login = null;
        var port = 22;
        var extra = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "-p" && i + 1 < args.Count && int.TryParse(args[i + 1], out var parsedPort)) { port = parsedPort; i++; continue; }
            if (arg.StartsWith("-l", StringComparison.Ordinal))
            {
                if (arg.Length == 2 && i + 1 >= args.Count)
                {
                    return null;
                }
                var value = arg.Length > 2 ? arg[2..] : args[++i];
                login ??= value;
                continue;
            }
            if ((arg is "-i" or "-J" or "-o") && i + 1 < args.Count)
            {
                extra.Add(arg);
                extra.Add(QuoteHostPart(args[i + 1]));
                i++;
                continue;
            }
            if (arg is "-L" or "-R" or "-D" && i + 1 < args.Count) { i++; continue; }
            if (arg.StartsWith('-')) continue;
            host = arg;
            break;
        }
        if (string.IsNullOrWhiteSpace(host)) return null;
        if (!string.IsNullOrWhiteSpace(login))
        {
            host = host[(host.LastIndexOf('@') + 1)..];
        }
        var baseSpec = SftpService.BuildHostSpec(login, host, port);
        return extra.Count == 0 ? baseSpec : $"{string.Join(' ', extra)} {baseSpec}";
    }

    private static string QuoteHostPart(string value) =>
        value.Contains(' ') ? $"\"{value.Replace("\"", "")}\"" : value;

    private void UpdateSftpPanel()
    {
        if (this.FindControl<Controls.SftpSidebarPanel>("SftpPanelControl") is not { } panel) return;
        if (!_sftpWired)
        {
            _sftpWired = true;
            panel.Closed += () =>
            {
                _sftpDismissedSessionId = Session?.Id;
                UpdateSftpToggleButton(HasActiveSftpSpec());
                FocusActiveTerminal();
            };
            panel.EditSyncFailed += message => Notice(message, true);
            panel.SyncDirectoryRequested += () => Guard(() => SyncSftpDirectoryAsync(panel));
            if (OperatingSystem.IsWindows())
            {
                _sshChildTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                _sshChildTimer.Tick += (_, _) => ProbeActiveChildSsh();
                _sshChildTimer.Start();
            }
        }
        var spec = ResolveActiveSftpSpec();
        UpdateSftpToggleButton(spec is not null);
        if (spec is null)
        {
            panel.HidePanel();
            return;
        }
        if (_sftpDismissedSessionId == Session?.Id)
        {
            panel.HidePanel();
            return;
        }
        if (this.FindControl<Border>("Inspector") is { IsVisible: true } inspector)
            inspector.IsVisible = false;
        panel.IsVisible = true;
        panel.Open(spec);
    }

    private string? ResolveActiveSftpSpec() =>
        Session is { } session
            ? (SshHostSpecFor(session)
               ?? (_manualSftpSpecs.TryGetValue(session.Id, out var manual) ? manual : null)
               ?? (_detectedChildSshSpecs.TryGetValue(session.Id, out var child) ? child : null))
            : null;

    private bool HasActiveSftpSpec() => ResolveActiveSftpSpec() is not null;

    private void UpdateSftpToggleButton(bool visible)
    {
        if (this.FindControl<AtomUI.Desktop.Controls.Button>("SftpToggleButton") is { } btn)
            btn.IsVisible = visible;
    }

    private void SftpToggleClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (this.FindControl<Controls.SftpSidebarPanel>("SftpPanelControl") is not { } panel) return;
        if (panel.IsVisible)
        {
            _sftpDismissedSessionId = Session?.Id;
            panel.HidePanel();
            FocusActiveTerminal();
            return;
        }
        if (_sftpDismissedSessionId == Session?.Id) _sftpDismissedSessionId = null;
        UpdateSftpPanel();
    }

    internal static string? TryExtractRemotePathFromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var colon = title.IndexOf(':');
        var candidate = colon >= 0 ? title[(colon + 1)..].Trim() : title.Trim();
        if (candidate == "~" || candidate.StartsWith("~/", StringComparison.Ordinal))
            return candidate == "~" ? "." : candidate[2..];
        if (candidate.StartsWith('/')) return candidate;
        return null;
    }

    internal static string? TryExtractLastCdPath(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var lines = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (line.StartsWith('/') && !line.Contains(' ')) return line;
            var matches = System.Text.RegularExpressions.Regex.Matches(line, @"\bcd\s+(""([^""]+)""|'([^']+)'|(/\S+|~/\S+|~))");
            if (matches.Count == 0) continue;
            var match = matches[^1];
            var path = match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Success ? match.Groups[3].Value
                : match.Groups[4].Value;
            if (path == "~") return ".";
            if (path.StartsWith("~/", StringComparison.Ordinal)) return path[2..];
            if (path.StartsWith('/')) return path;
        }
        return null;
    }

    private async Task SyncSftpDirectoryAsync(Controls.SftpSidebarPanel panel)
    {
        if (Session is not { } session) return;
        var target = panel.Target;
        var dir = session.RemoteDirectory
                  ?? TryExtractRemotePathFromTitle(session.OscTitle);
        if (string.IsNullOrWhiteSpace(dir) && _terminals.TryGetValue(session.Id, out var terminal))
        {
            try
            {
                var lines = terminal.Terminal.Buffer.Lines;
                var start = Math.Max(0, lines.Length - 40);
                var sb = new System.Text.StringBuilder();
                for (var i = start; i < lines.Length; i++)
                {
                    var text = lines[i]?.TranslateToString(trimRight: true);
                    if (!string.IsNullOrWhiteSpace(text)) sb.AppendLine(text);
                }
                dir = TryExtractLastCdPath(sb.ToString());
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(dir))
        {
            try
            {
                var recent = await _client.ReadAsync(session.Id, 30);
                dir = TryExtractLastCdPath(recent);
            }
            catch { }
        }
        if (Session?.Id != session.Id || !ReferenceEquals(target, panel.Target))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(dir))
        {
            panel.ShowStatus(Localization.Strings.T("Sftp.SyncDirNotFound"));
            return;
        }
        await panel.LoadAsync(dir);
    }

    internal static string? TryInferSshTargetFromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var trimmed = title.Trim();
        if (trimmed.StartsWith("ssh ", StringComparison.OrdinalIgnoreCase))
        {
            var parts = CommandLineParser.Split(trimmed[4..]);
            for (var i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if ((p is "-p" or "-i" or "-J" or "-o" or "-l" or "-L" or "-R" or "-D") && i + 1 < parts.Count) { i++; continue; }
                if (p.StartsWith('-')) continue;
                return p;
            }
        }
        var at = trimmed.IndexOf('@');
        if (at > 0)
        {
            var before = trimmed[..at].Split([' ', '\t', ':'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            var after = trimmed[(at + 1)..].Split([' ', '\t', ':', '/', '\\'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(before) && !string.IsNullOrWhiteSpace(after))
                return $"{before}@{after}";
        }
        return null;
    }

    internal async Task OpenSftpPanelAsync()
    {
        if (Session is { } current)
        {
            if (_sftpDismissedSessionId == current.Id) _sftpDismissedSessionId = null;
            if (ResolveActiveSftpSpec() is not null)
            {
                UpdateSftpPanel();
                return;
            }
        }

        var sshHosts = SshHostMetadataOrdering.SortAliases(ShellDiscovery.DiscoverSshConfigHosts(), _settings.SshHosts).ToList();
        var inferred = TryInferSshTargetFromTitle(Session?.OscTitle) ?? TryInferSshTargetFromTitle(Session?.Name) ?? "";

        var dialog = new FormDialog(Localization.Strings.T("Sftp.ConnectTitle"), 480);
        var targetBox = dialog.Text(Localization.Strings.T("Sftp.ConnectTarget"), inferred, Localization.Strings.T("Sftp.ConnectPlaceholder"));
        var portBox = dialog.Text(Localization.Strings.T("Sftp.ConnectPort"), "22", "22");

        static string HostLabel(List<SshHostMetadata> metadata, string alias) =>
            SshHostMetadataOrdering.DisplayLabel(alias, SshHostMetadataOrdering.FindMetadata(metadata, alias));

        if (sshHosts.Count > 0)
        {
            var choices = new List<string> { Localization.Strings.T("Sftp.ConnectManual") };
            choices.AddRange(sshHosts.Select(alias => HostLabel(_settings.SshHosts, alias)));
            var hostCombo = dialog.Select(Localization.Strings.T("Sftp.ConnectPreset"), choices, 0);
            hostCombo.SelectionChanged += (_, _) =>
            {
                if (hostCombo.SelectedIndex > 0 && hostCombo.SelectedIndex - 1 < sshHosts.Count)
                    targetBox.Text = sshHosts[hostCombo.SelectedIndex - 1];
            };
            var hostActions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            var favoriteButton = new Button { Content = Localization.Strings.T("Sftp.HostFavorite"), SizeType = AtomUI.CustomizableSizeType.Small, ButtonType = AtomUI.Desktop.Controls.ButtonType.Text };
            var groupButton = new Button { Content = Localization.Strings.T("Sftp.HostSetGroup"), SizeType = AtomUI.CustomizableSizeType.Small, ButtonType = AtomUI.Desktop.Controls.ButtonType.Text };
            favoriteButton.Click += (_, _) =>
            {
                if (hostCombo.SelectedIndex <= 0 || hostCombo.SelectedIndex - 1 >= sshHosts.Count) return;
                var alias = sshHosts[hostCombo.SelectedIndex - 1];
                var metadata = SshHostMetadataOrdering.GetOrAdd(_settings.SshHosts, alias);
                metadata.IsFavorite = !metadata.IsFavorite;
                SaveSettings();
                hostCombo.SetLabel(hostCombo.SelectedIndex, HostLabel(_settings.SshHosts, alias));
                Notice(Localization.Strings.F(metadata.IsFavorite ? "Sftp.HostFavorited" : "Sftp.HostUnfavorited", alias));
            };
            groupButton.Click += async (_, _) =>
            {
                if (hostCombo.SelectedIndex <= 0 || hostCombo.SelectedIndex - 1 >= sshHosts.Count) return;
                await Guard(async () =>
                {
                    var alias = sshHosts[hostCombo.SelectedIndex - 1];
                    var metadata = SshHostMetadataOrdering.GetOrAdd(_settings.SshHosts, alias);
                    var groupDialog = new FormDialog(Localization.Strings.T("Sftp.HostGroupTitle"), 420);
                    var groupBox = groupDialog.Text(Localization.Strings.T("Sftp.HostGroupLabel"), metadata.Group, Localization.Strings.T("Sftp.HostGroupHint"));
                    groupDialog.Actions(() =>
                    {
                        SshHostMetadataOrdering.GetOrAdd(_settings.SshHosts, alias).Group = (groupBox.Text ?? "").Trim();
                        SaveSettings();
                        hostCombo.SetLabel(hostCombo.SelectedIndex, HostLabel(_settings.SshHosts, alias));
                        return Task.CompletedTask;
                    });
                    await groupDialog.ShowDialog<bool>(dialog);
                });
            };
            hostActions.Children.Add(favoriteButton);
            hostActions.Children.Add(groupButton);
            dialog.Add(hostActions);
            dialog.Note(Localization.Strings.T("Sftp.HostGroupNote"));
        }

        string? chosenSpec = null;
        dialog.Actions(() =>
        {
            var rawTarget = (targetBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(rawTarget)) return Task.FromResult(false);
            var port = int.TryParse((portBox.Text ?? "").Trim(), out var parsedPort) ? parsedPort : 22;
            chosenSpec = rawTarget.Contains(' ') ? rawTarget : SftpService.BuildHostSpec(null, rawTarget, port);
            return Task.FromResult(true);
        }, Localization.Strings.T("Sftp.ConnectBtn"));

        if (!await dialog.ShowDialog<bool>(this) || string.IsNullOrWhiteSpace(chosenSpec)) return;

        if (Session is { } active)
        {
            _manualSftpSpecs[active.Id] = chosenSpec;
            _sftpDismissedSessionId = null;
            UpdateSftpPanel();
        }
        else if (this.FindControl<Controls.SftpSidebarPanel>("SftpPanelControl") is { } panel)
        {
            panel.IsVisible = true;
            panel.Open(chosenSpec);
        }
    }

    private void ProbeActiveChildSsh()
    {
        if (!IsVisible || _quitting) return;
        if (Session is not { State: SessionStates.Running, Pid: > 0 } session) return;
        if (SshHostSpecFor(session) is not null || _manualSftpSpecs.ContainsKey(session.Id)) return;
        // Listing every process costs more than anything else an idle window does. An ssh that starts or ends prints
        // something, and one more look after the last output covers the moment between Enter and the new process.
        if (_connections.GetValueOrDefault(session.Id) is TermFold.Sessions.PipePtyConnection connection)
        {
            var seen = (session.Id, connection.ReceivedOffset);
            if (seen == _sshProbeSeen && ++_sshProbeRepeats > 1) return;
            if (seen != _sshProbeSeen)
            {
                _sshProbeSeen = seen;
                _sshProbeRepeats = 0;
            }
        }
        if (Interlocked.CompareExchange(ref _sshChildProbing, 1, 0) != 0) return;

        var sessionId = session.Id;
        var rootPid = session.Pid;
        _ = Task.Run(() =>
        {
            try
            {
                var cmd = OperatingSystem.IsWindows()
                    ? Platform.WindowsProcessInspector.TryFindDescendantCommandLine(rootPid, "ssh.exe")
                    : Platform.UnixProcessInspector.TryFindDescendantCommandLine(rootPid, "ssh");
                string? newSpec = null;
                if (!string.IsNullOrWhiteSpace(cmd))
                {
                    var parts = CommandLineParser.Split(cmd);
                    if (parts.Count > 1) newSpec = SshHostSpecFromArgs(parts.Skip(1).ToList());
                }

                var changed = false;
                if (!string.IsNullOrWhiteSpace(newSpec))
                {
                    if (!_detectedChildSshSpecs.TryGetValue(sessionId, out var prev) || prev != newSpec)
                    {
                        _detectedChildSshSpecs[sessionId] = newSpec;
                        changed = true;
                    }
                }
                else if (_detectedChildSshSpecs.TryRemove(sessionId, out _))
                {
                    if (_sftpDismissedSessionId == sessionId) _sftpDismissedSessionId = null;
                    changed = true;
                }

                if (changed)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!_quitting && Session?.Id == sessionId) UpdateSftpPanel();
                    });
                }
            }
            finally
            {
                Volatile.Write(ref _sshChildProbing, 0);
            }
        });
    }

    private void TransferSshRetries(string id, MainWindow target)
    {
        if (_sshReconnectAttempts.Remove(id, out var pending))
        {
            pending.Owner = target;
            target._sshReconnectAttempts[id] = pending;
        }
        if (_sshRetries.Remove(id, out var retry))
            target._sshRetries[id] = retry;
    }

    private void ScheduleSshReconnect(SessionInfo session)
    {
        if (!SshReconnectPolicy.ShouldAutoReconnect(session.Executable, session.ExitCode)) return;
        if (SessionWindowClaimTable.IsClaimedByOther(session.Id, this)) return;
        var pending = new PendingReconnect(this);
        if (!_sshReconnectAttempts.TryAdd(session.Id, pending)) return;
        var attempt = 0;
        if (_sshRetries.Remove(session.Id, out var prior) &&
            prior.Process == new RunningProcess(session.Id, session.Pid, session.CreatedAt))
            attempt = SshReconnectPolicy.AttemptsAfterExit(prior.Attempts, (session.ExitedAt ?? DateTimeOffset.UtcNow) - session.CreatedAt);
        _ = ReconnectSshAsync(session, attempt, pending);
    }

    // Stay on the UI dispatcher so a rapid exit cannot land between lock release and cleanup.
    private static async Task ReconnectSshAsync(SessionInfo session, int attempt, PendingReconnect pending)
    {
        bool Active(MainWindow window) =>
            !window._quitting && !window._windowClosedCts.IsCancellationRequested &&
            !window._closingSessions.Contains(session.Id) &&
            window._sshReconnectAttempts.GetValueOrDefault(session.Id) == pending &&
            !SessionWindowClaimTable.IsClaimedByOther(session.Id, window);
        try
        {
            for (; attempt < SshReconnectPolicy.MaxAttempts; attempt++)
            {
                // Closing a secondary window can return the pending retry to the primary.
                await Task.Delay(SshReconnectPolicy.DelayForAttempt(attempt));
                MainWindow window;
                while (true)
                {
                    window = pending.Owner;
                    if (!Active(window)) return;
                    await window._createLock.WaitAsync();
                    await window._refreshGate.WaitAsync();
                    if (window == pending.Owner) break;
                    window._refreshGate.Release();
                    window._createLock.Release();
                }
                try
                {
                    if (!Active(window)) return;
                    // The receiving window may still be loading. Host compares PID and creation
                    // time atomically before restarting, even if a pane was closed in transit.
                    var current = (await window._client.ListAsync()).FirstOrDefault(s => s.Id == session.Id);
                    if (!Active(pending.Owner) || current is not { State: SessionStates.Exited } ||
                        current.CreatedAt != session.CreatedAt || current.Pid != session.Pid) return;
                    pending.Owner.Notice(Localization.Strings.F("Ssh.Reconnecting", attempt + 1, SshReconnectPolicy.MaxAttempts));
                    await window.VerifyRegionForLaunchAsync(session.Launch);
                    var restarted = await window._client.RestartExitedAsync(session);
                    var owner = pending.Owner;
                    if (!Active(owner)) return;
                    owner._sshRetries[session.Id] = (new RunningProcess(session.Id, restarted.Pid, restarted.CreatedAt), attempt + 1);
                    owner._attention.Acknowledge(session.Id);
                    if (owner == window)
                    {
                        owner.ApplyRestart(session.Id, restarted);
                        owner.RenderNavigation();
                        await owner.RenderWorkspaceAsync();
                    }
                    else
                        _ = owner.RefreshAsync(skipGit: true);
                    owner = pending.Owner;
                    if (!Active(owner)) return;
                    if (restarted.State == SessionStates.Exited &&
                        SshReconnectPolicy.ShouldAutoReconnect(restarted.Executable, restarted.ExitCode))
                    {
                        owner._sshRetries.Remove(session.Id);
                        session = restarted;
                        continue;
                    }
                    if (restarted.State == SessionStates.Running)
                        owner.Notice(Localization.Strings.T("Ssh.Reconnected"));
                    return;
                }
                catch (TermFold.Sessions.SessionException ex) when (ex.Code is ErrorCodes.SessionChanged or ErrorCodes.NotFound)
                {
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Log.Debug(ex, "SSH reconnect attempt {Attempt} failed", attempt + 1);
                }
                finally { window._refreshGate.Release(); window._createLock.Release(); }
            }
            if (Active(pending.Owner)) pending.Owner.Notice(() => Localization.Strings.T("Ssh.RetryLimit"), true);
        }
        finally
        {
            var attempts = pending.Owner._sshReconnectAttempts;
            if (attempts.GetValueOrDefault(session.Id) == pending) attempts.Remove(session.Id);
        }
    }
}
