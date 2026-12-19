using TermFold.Data;
using TermFold.Desktop;
using TermFold.Desktop.Platform;
using TermFold.Protocol;
using TermFold.SessionHost;
using AgentHooks = TermFold.Cli.AgentHooks;

namespace TermFold.Tests;

public sealed class AgentReliabilityTests
{
    [Fact]
    public void Heuristic_tracks_output_approval_prompt_and_hook_suppression()
    {
        var tracker = new AgentHeuristicTracker(2.5);
        var start = DateTimeOffset.UnixEpoch;
        Assert.Equal(AgentStates.Working, tracker.OnOutput("running build\n"u8, start));
        Assert.Null(tracker.Evaluate(start.AddSeconds(1)));

        Assert.Equal(AgentStates.Working, tracker.OnOutput("Allow? [y/N]\n"u8, start.AddSeconds(2)));
        Assert.Equal(AgentStates.Blocked, tracker.Evaluate(start.AddSeconds(5)));
        Assert.Equal(AgentStates.Idle, tracker.OnPrompt(start.AddSeconds(6)));

        var hooked = new AgentHeuristicTracker();
        hooked.MarkHookState();
        Assert.Null(hooked.OnOutput("output\n"u8, start));
        Assert.Null(hooked.Evaluate(start.AddSeconds(10)));

        var explicitState = new AgentHeuristicTracker(2.5, explicitCooldown: TimeSpan.FromSeconds(30));
        Assert.Equal(AgentStates.Working, explicitState.OnOutput("work"u8, start));
        Assert.Null(explicitState.OnOutput("\u001b]7501;state=blocked\u0007"u8, start.AddSeconds(1)));
        Assert.Null(explicitState.Evaluate(start.AddSeconds(10)));
    }

    [Fact]
    public void Claude_hook_maps_permission_request_and_pre_tool_use()
    {
        var permission = AgentHooks.Claude("t1", "PermissionRequest", """{"session_id":"s1","message":"Allow Bash?"}""");
        Assert.NotNull(permission);
        Assert.Equal(AgentStates.Blocked, permission!.AgentState);
        Assert.Equal("Allow Bash?", permission.Notice);
        Assert.Equal("s1", permission.AgentSessionId);

        var preTool = AgentHooks.Claude("t1", "PreToolUse", """{"session_id":"s1","tool_name":"Bash"}""");
        Assert.NotNull(preTool);
        Assert.Equal("keep", preTool!.AgentState);
        Assert.Equal("Bash", preTool.Notice);
    }

    [Fact]
    public void Codex_notify_chains_existing_command_and_restores_on_uninstall()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tf-hooks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.toml");
        try
        {
            File.WriteAllText(path, "notify = [\"notify-send\", \"Codex\"]\nmodel = \"gpt\"\n\n[profiles.x]\nkey = \"v\"\n");
            Assert.Equal(0, AgentHooks.InstallCodexNotify(path, preview: false, uninstall: false, chainExisting: true));
            var installed = File.ReadAllText(path);
            Assert.Contains("termfold", installed);
            Assert.Contains("codex-chain", installed);
            Assert.Contains("notify-send", installed);
            Assert.Contains("model = \"gpt\"", installed);
            Assert.Contains("[profiles.x]", installed);
            Assert.Equal("installed", AgentIntegration.DetectCodex(path).State);

            Assert.Equal(0, AgentHooks.InstallCodexNotify(path, preview: false, uninstall: true));
            var restored = File.ReadAllText(path);
            Assert.Contains("notify = [\"notify-send\", \"Codex\"]", restored);
            Assert.DoesNotContain("codex-chain", restored);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Default_tools_activate_optional_agents_only_when_on_path()
    {
        Assert.Equal(["gemini", "opencode", "aider", "copilot"], TermFoldStore.BuiltInAgentPresets.Select(t => t.Id));
        var dir = Path.Combine(Path.GetTempPath(), "tf-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = OperatingSystem.IsWindows() ? "gemini.exe" : "gemini";
            File.WriteAllText(Path.Combine(dir, file), "");
            var tools = TermFoldStore.CreateDefaultTools(dir);
            Assert.Contains(tools, t => t.Id == "gemini");
            Assert.DoesNotContain(tools, t => t.Id == "opencode");
            Assert.DoesNotContain(TermFoldStore.CreateDefaultTools(Path.Combine(dir, "missing")), t => t.Id == "gemini");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Next_attention_order_includes_failed_exited_sessions()
    {
        SessionInfo Session(string id, string state, int? exitCode) => new()
        {
            Id = id, Name = id, Executable = "x", Arguments = [], WorkingDirectory = ".", State = state, ExitCode = exitCode,
            Launch = new LaunchSpec { Id = id, Name = id, Executable = "x" }
        };
        var sessions = new[]
        {
            Session("ok", SessionStates.Exited, 0),
            Session("fail", SessionStates.Exited, 2),
            Session("run", SessionStates.Running, null)
        };
        Assert.Contains(MainWindow.NextAttentionOrder(sessions, new Dictionary<string, string>(), null), s => s.Id == "fail");
        Assert.DoesNotContain(MainWindow.NextAttentionOrder(sessions, new Dictionary<string, string>(), null), s => s.Id == "ok");
    }

    [Fact]
    public void Toast_launch_argument_round_trips_session_id()
    {
        var arg = WindowsToastNotifier.BuildLaunchArgument("abc/123");
        Assert.Equal("abc/123", WindowsToastNotifier.ParseSessionId(arg));
        Assert.Null(WindowsToastNotifier.ParseSessionId("termfold:activate"));
    }

    [Fact]
    public void Play_sound_setting_defaults_off()
        => Assert.False(new AppSettings().PlaySoundOnAttention);
}
