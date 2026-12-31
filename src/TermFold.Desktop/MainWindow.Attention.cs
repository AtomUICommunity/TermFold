using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;
using TermFold.Protocol;

namespace TermFold.Desktop;

/// <summary>
/// Telling the user that a terminal needs them: the unread marks, system notifications on every platform,
/// a flashing taskbar button, and the shortcut that goes to the next terminal waiting for an answer.
/// </summary>
public partial class MainWindow
{
    /// <summary>The terminal the last notification was about: a click on the notification opens it.</summary>
    private string? _lastNotifiedSessionId;

    /// <summary>
    /// Reacts to one change of a session the host reported. Each change notifies once: a new state that needs
    /// the user, a new message from the agent (OSC 9/99/777, termfold notify, a hook), or an exit.
    /// </summary>
    private void OnSessionTransition(SessionInfo prev, SessionInfo session)
    {
        var isBackground = session.Id != _layout.SelectedSessionId || !IsActive;
        var title = DisplayPaneTitle(session);
        var newNotice = SessionPolicies.HasNewMessage(prev, session);
        var notification = SessionPolicies.Notification(prev, session);
        if (notification is not null || session.AttentionAt != prev.AttentionAt || session.CreatedAt != prev.CreatedAt)
        {
            _attention.Changed(session.Id);
        }
        if (notification == AgentStates.Blocked)
        {
            if (isBackground) _unreadSessions[session.Id] = AgentStates.Blocked;
            NotifyAbout(session, Localization.Strings.F("Notify.NeedsYouTitle", title),
                newNotice ? session.Notice! : Localization.Strings.F("Notify.AgentReadyBody", title), urgent: true);
            NoticeBackgroundWorkspace(session, needsYou: true);
        }
        else if (notification == AgentStates.Done)
        {
            if (isBackground) _unreadSessions[session.Id] = "done";
            NotifyAbout(session, Localization.Strings.F("Notify.DoneTitle", title),
                newNotice ? session.Notice! : Localization.Strings.F("Notify.AgentReadyBody", title), urgent: false);
            NoticeBackgroundWorkspace(session, needsYou: false);
        }
        else if (notification == "failed-command")
        {
            if (isBackground) _unreadSessions[session.Id] = "failed";
            NotifyAbout(session, title, Localization.Strings.F("Pane.Status.FailedCmd", session.LastCommandExitCode), urgent: true);
        }
        else if (notification == "message")
        {
            if (isBackground) _unreadSessions.TryAdd(session.Id, "message");
            NotifyAbout(session, Localization.Strings.F("Notify.MessageTitle", title), session.Notice!, urgent: false);
        }
        else if (notification is "failed" or "exited")
        {
            if (isBackground) _unreadSessions[session.Id] = session.ExitCode is not null and not 0 ? "failed" : "done";
            NotifyAbout(session, Localization.Strings.T("Notify.AgentReadyTitle"),
                Localization.Strings.F("Notify.SessionExitedBody", title, session.ExitCode?.ToString() ?? "?"), urgent: false);
            ScheduleSshReconnect(session);
        }

        if (session.UsageLimit is { } limit && limit != prev.UsageLimit)
            NotifyAbout(session, Localization.Strings.F("Notify.UsageLimitTitle", title),
                Localization.Strings.F("Notify.UsageLimitBody", limit), urgent: false);
        if (session.DetectedUrl is { Length: > 0 } url && !string.Equals(url, prev.DetectedUrl, StringComparison.Ordinal)
            && IsSafeExternalUrl(url, out _))
        {
            Notice(() => Localization.Strings.F("Trigger.UrlFound", url), () => Localization.Strings.T("Trigger.OpenUrl"), () =>
            {
                OpenExternalUrl(url);
                return Task.CompletedTask;
            }, persist: true);
        }
    }

    private void NotifyAbout(SessionInfo session, string title, string body, bool urgent)
    {
        if (Program.VerifyMode || (IsVisible && IsActive && session.Id == _layout.SelectedSessionId)) return;
        _lastNotifiedSessionId = session.Id;
        if (urgent && _settings.FlashTaskbarOnAttention) FlashTaskbar();
        if (urgent && _settings.PlaySoundOnAttention) PlayAttentionSound();
        NotifyBackground(title, body);
    }

    private static void PlayAttentionSound()
    {
        if (OperatingSystem.IsWindows())
        {
            try { MessageBeep(0x00000040); }
            catch { }
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                const string sound = "/System/Library/Sounds/Glass.aiff";
                if (!File.Exists(sound)) return;
                var start = new ProcessStartInfo("afplay") { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add(sound);
                using var _ = Process.Start(start);
            }
            catch { }
        }
    }

    private void NotifyBackground(string title, string body)
    {
        if (Program.VerifyMode || (IsVisible && IsActive) || !_settings.SystemNotifications) return;
        if (OperatingSystem.IsWindows())
        {
            // Shell_NotifyIconW(NIF_INFO) renders as a native Windows 10/11 Action Center toast with zero
            // child processes and delivers NIN_BALLOONUSERCLICK back to OpenLastNotified() when clicked.
            // Fall back to WinRT PowerShell toast only if the tray icon was not registered.
            if (_windowsTray is not null && _windowsTray.ShowBalloon(title, body, silent: !_settings.PlaySoundOnAttention))
                return;
            var sessionId = _lastNotifiedSessionId;
            _ = Task.Run(() => Platform.WindowsToastNotifier.TryShow(title, body, sessionId));
            return;
        }
        try
        {
            var start = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
            if (OperatingSystem.IsMacOS())
            {
                // The texts go in as arguments, never into the script, so nothing in them can be run.
                start.FileName = "osascript";
                foreach (var line in new[] { "on run argv", "display notification (item 2 of argv) with title \"TermFold\" subtitle (item 1 of argv)", "end run" })
                {
                    start.ArgumentList.Add("-e");
                    start.ArgumentList.Add(line);
                }
            }
            else if (OperatingSystem.IsLinux())
            {
                start.FileName = "notify-send";
                start.ArgumentList.Add("--app-name=TermFold");
                start.ArgumentList.Add("--");
            }
            else return;
            start.ArgumentList.Add(title);
            start.ArgumentList.Add(body);
            using var process = Process.Start(start);
        }
        catch (Exception ex) { Log.Debug(ex, "System notification failed"); }
    }

    /// <summary>Opens the terminal of the last notification.</summary>
    private void OpenLastNotified()
    {
        if (_lastNotifiedSessionId is { } id && _sessions.FirstOrDefault(s => s.Id == id) is { } session)
        {
            _ = Guard(() => JumpToSessionAsync(session));
        }
    }

    /// <summary>
    /// Goes to the next terminal that waits for the user: first those blocked on a question (longest waiting
    /// first), then those with unread output. Repeating it walks through them; the current one comes last.
    /// </summary>
    private async Task JumpToNextAttentionAsync()
    {
        var current = _layout.SelectedSessionId;
        if (_attention.Next(_sessions, _unreadSessions, current) is not { } next)
        {
            Notice(Localization.Strings.T("Notice.NothingWaiting"));
            return;
        }
        await JumpToSessionAsync(next);
        if (_layout.SelectedSessionId == next.Id && _paneBorders.ContainsKey(next.Id))
        {
            _attention.Visited(next.Id);
        }
    }

    internal static IReadOnlyList<SessionInfo> NextAttentionOrder(IReadOnlyList<SessionInfo> sessions,
        IReadOnlyDictionary<string, string> unread, string? current, bool includeCurrent = false)
    {
        var running = sessions.Where(s => s.State == SessionStates.Running).ToList();
        var blocked = running.Where(s => s.AgentState == AgentStates.Blocked)
            .OrderBy(s => s.AttentionAt ?? DateTimeOffset.MaxValue).ThenBy(s => s.Id, StringComparer.Ordinal);
        var failedExited = sessions.Where(s => s.State == SessionStates.Exited && s.ExitCode is not null and not 0)
            .OrderBy(s => s.AttentionAt ?? DateTimeOffset.MaxValue).ThenBy(s => s.Id, StringComparer.Ordinal);
        var waiting = running.Where(s => s.AgentState != AgentStates.Blocked && unread.ContainsKey(s.Id))
            .OrderBy(s => unread[s.Id] == AgentStates.Blocked ? 0 : 1).ThenBy(s => s.Id, StringComparer.Ordinal);
        var order = blocked.Concat(failedExited).Concat(waiting).ToList();
        var cursor = order.FindIndex(s => s.Id == current);
        if (cursor < 0 || order.Count < 2)
        {
            return order;
        }
        return order.Skip(cursor + 1).Concat(order.Take(cursor + (includeCurrent ? 1 : 0))).ToList();
    }

    internal async Task ActivateSessionFromNotificationAsync(string sessionId)
    {
        if (_sessions.FirstOrDefault(s => s.Id == sessionId) is not { } session) return;
        await Guard(() => JumpToSessionAsync(session));
    }

    /// <summary>Flashes the taskbar button until the window is activated (Windows only).</summary>
    private void FlashTaskbar()
    {
        if (!OperatingSystem.IsWindows() || IsActive) return;
        try
        {
            if (TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == IntPtr.Zero) return;
            const uint FLASHW_TRAY = 0x2, FLASHW_TIMERNOFG = 0xC;
            var info = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = hwnd,
                dwFlags = FLASHW_TRAY | FLASHW_TIMERNOFG,
                uCount = 3
            };
            FlashWindowEx(ref info);
        }
        catch (Exception ex) { Log.Debug(ex, "FlashWindowEx failed"); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint uType);
}
