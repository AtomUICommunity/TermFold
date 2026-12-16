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
    [InlineData(RestoreModes.Never, true)]
    [InlineData(RestoreModes.Ask, false)]
    [InlineData(RestoreModes.Auto, false)]
    public void Restored_session_follows_the_restore_setting_not_close_on_exit(string restore, bool closes)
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
