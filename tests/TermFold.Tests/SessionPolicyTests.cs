using TermFold.Desktop;
using TermFold.Protocol;

namespace TermFold.Tests;

public sealed class SessionPolicyTests
{
    private static SessionInfo Session(string id, string state = SessionStates.Running, int? exit = null,
        bool restored = false, string agent = "unknown", int? lastCommandExit = null) => new()
    {
        Id = id, Name = id, Executable = "bash", Arguments = [], WorkingDirectory = "/", Launch = new LaunchSpec { Executable = "bash", WorkingDirectory = "/" },
        State = state, ExitCode = exit, RestoredFromState = restored, AgentState = agent, LastCommandExitCode = lastCommandExit
    };

    [Fact]
    public void Window_ownership_does_not_limit_global_shutdown_confirmation()
    {
        var other = new object();
        var id = Guid.NewGuid().ToString("N");
        var all = new[] { Session(id), Session("exit", SessionStates.Exited, 0) };
        Assert.True(SessionWindowClaimTable.TryClaim(id, other));
        try
        {
            var local = SessionPolicies.WindowSessions(all, new object());
            Assert.Empty(RunningProcess.Capture(local));
            Assert.False(RunningProcess.Capture(all).IsSubsetOf(RunningProcess.Capture(local)));
            var approved = RunningProcess.Capture(all);
            Assert.True(RunningProcess.Capture(all).IsSubsetOf(approved));
            Assert.False(RunningProcess.Capture([Session("different")]).IsSubsetOf(approved));
            Assert.True(RunningProcess.Capture([]).IsSubsetOf(approved));
        }
        finally { SessionWindowClaimTable.Release(id, other); }
    }

    [Fact]
    public void Broadcast_disarms_when_workspace_or_target_changes()
    {
        var pair = new HashSet<string> { "a", "b" };
        Assert.True(SessionPolicies.CanBroadcast("first", "first", pair, pair));
        Assert.False(SessionPolicies.CanBroadcast("first", "second", pair, pair));
        Assert.False(SessionPolicies.CanBroadcast("first", "first", pair, new HashSet<string> { "a", "c" }));
    }

    [Fact]
    public void Message_does_not_imply_completion_and_exit_wins_over_message()
    {
        var before = Session("s", agent: AgentStates.Working);
        var message = before with { Notice = "progress", NoticeAt = DateTimeOffset.UtcNow };
        Assert.Equal("message", SessionPolicies.Notification(before, message));
        Assert.Null(SessionPolicies.Notification(message, message));
        Assert.Equal("failed", SessionPolicies.Notification(before, message with { State = SessionStates.Exited, ExitCode = 255 }));
        Assert.Equal("failed-command", SessionPolicies.Notification(before, message with { AgentState = AgentStates.Idle, LastCommandExitCode = 1 }));
    }

    [Fact]
    public void Compact_list_preserves_distinct_prefixes_and_unicode_while_default_retains_full_paths()
    {
        var a = Session("12345678a000") with { WorkingDirectory = "/a/b/中文目录/", Name = "one" };
        var b = a with { Id = "12345678b000", Name = "two" };
        var lines = TermFold.Cli.SessionListFormatter.Lines([a, b], true).ToArray();
        Assert.StartsWith("12345678a  ", lines[0]);
        Assert.StartsWith("12345678b  ", lines[1]);
        Assert.EndsWith("中文目录", lines[0]);
        Assert.Equal("12345678a000\trunning\tunknown\tone\t/a/b/中文目录/",
            Assert.Single(TermFold.Cli.SessionListFormatter.Lines([a], false)));
        Assert.Empty(TermFold.Cli.SessionListFormatter.Lines([], true));
    }

    [Theory]
    [InlineData(CloseOnExitModes.Graceful, 0, true)]
    [InlineData(CloseOnExitModes.Graceful, 1, false)]
    [InlineData(CloseOnExitModes.Graceful, null, false)]
    [InlineData(CloseOnExitModes.Always, 1, true)]
    [InlineData(CloseOnExitModes.Never, 0, false)]
    public void Exit_closes_by_the_close_on_exit_setting(string mode, int? exitCode, bool closes)
        => Assert.Equal(closes, SessionPolicies.ShouldCloseExited(Session("s", SessionStates.Exited, exitCode), mode, RestoreModes.Auto));

    [Fact]
    public void Running_session_never_closes()
        => Assert.False(SessionPolicies.ShouldCloseExited(Session("s"), CloseOnExitModes.Always, RestoreModes.Never));

    [Theory]
    [InlineData(RestoreModes.Never, false)]
    [InlineData(RestoreModes.Ask, false)]
    [InlineData(RestoreModes.Auto, false)]
    public void Restored_session_keeps_its_pane_under_every_restore_setting(string restore, bool closes)
        => Assert.Equal(closes, SessionPolicies.ShouldCloseExited(Session("s", SessionStates.Exited, 0, restored: true), CloseOnExitModes.Always, restore));

    [Fact]
    public void Blocked_agent_is_always_listed()
    {
        var tracker = new AttentionTracker();
        var blocked = Session("b", agent: AgentStates.Blocked);
        Assert.Single(tracker.Select([blocked], new HashSet<string> { "b" }));
        tracker.Acknowledge("b");
        Assert.Single(tracker.Select([blocked], new HashSet<string>()));
    }

    [Fact]
    public void Failed_command_is_listed_until_seen_on_screen()
    {
        var tracker = new AttentionTracker();
        var failed = Session("f", lastCommandExit: 2);
        Assert.Single(tracker.Select([failed], new HashSet<string>()));
        Assert.Empty(tracker.Select([failed], new HashSet<string> { "f" }));
        // Seen once is enough: switching away does not bring it back.
        Assert.Empty(tracker.Select([failed], new HashSet<string>()));
    }

    [Fact]
    public void Acknowledged_failure_returns_only_after_a_new_failure()
    {
        var tracker = new AttentionTracker();
        tracker.Acknowledge("f");
        Assert.Empty(tracker.Select([Session("f", lastCommandExit: 2)], new HashSet<string>()));
        // A new command clears the exit code, which clears the acknowledgement...
        Assert.Empty(tracker.Select([Session("f", lastCommandExit: null)], new HashSet<string>()));
        // ...so the next failure is news again.
        Assert.Single(tracker.Select([Session("f", lastCommandExit: 1)], new HashSet<string>()));
    }

    [Fact]
    public void Exited_session_with_a_failed_last_command_is_not_listed()
        => Assert.Empty(new AttentionTracker().Select([Session("x", SessionStates.Exited, 0, lastCommandExit: 1)], new HashSet<string>()));
}
