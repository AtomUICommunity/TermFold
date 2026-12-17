using System.Text;
using TermFold.Protocol;
using TermFold.SessionHost;
using TermFold.Sessions;

internal static class OscVerification
{
    public static async Task RunAsync(Action<bool, string> check, SessionClient client, string cwd)
    {
        ParserChecks(check, cwd);
        await LiveChecksAsync(check, client, cwd);
    }

    private static void ParserChecks(Action<bool, string> check, string cwd)
    {
        var uri = new Uri(cwd).AbsoluteUri;
        var bytes = Encoding.UTF8.GetBytes("\u001b]7;" + uri + "\u0007");

        var tracker = new OscDirectoryTracker();
        var first = tracker.Feed(bytes.AsSpan(0, 5)).Directory;
        var second = tracker.Feed(bytes.AsSpan(5)).Directory;
        check(first is null && second is not null && PathsEqual(second, cwd), "OSC 7 split across reads still yields the directory");

        var st = Encoding.UTF8.GetBytes("\u001b]7;" + uri + "\u001b\\");
        check(PathsEqual(new OscDirectoryTracker().Feed(st).Directory, cwd), "OSC 7 accepts the ST terminator");

        var title = Encoding.UTF8.GetBytes("\u001b]0;some title\u0007" + "\u001b]7;" + uri + "\u0007");
        check(PathsEqual(new OscDirectoryTracker().Feed(title).Directory, cwd), "unrelated OSC sequences do not block directory tracking");

        var remote = Encoding.UTF8.GetBytes("\u001b]7;file://remote-host.invalid" + new Uri(cwd).AbsolutePath + "\u0007");
        check(new OscDirectoryTracker().Feed(remote).Directory is null, "OSC 7 from another host is ignored");

        var missing = Encoding.UTF8.GetBytes("\u001b]7;" + new Uri(Path.Combine(cwd, "does-not-exist-" + Guid.NewGuid().ToString("N"))).AbsoluteUri + "\u0007");
        check(new OscDirectoryTracker().Feed(missing).Directory is null, "OSC 7 for a missing directory is ignored");

        var overflow = new List<byte>(Encoding.ASCII.GetBytes("\u001b]7;file:///"));
        overflow.AddRange(new byte[9000]);
        overflow.Add(0x07);
        overflow.AddRange(Encoding.ASCII.GetBytes("\u001b]7;" + uri + "\u0007"));
        check(PathsEqual(new OscDirectoryTracker().Feed(overflow.ToArray()).Directory, cwd), "oversized OSC payload is bounded and the next sequence is still parsed");

        var titleBel = Encoding.UTF8.GetBytes("\u001b]2;构建中 · 75%\u0007");
        var titleSt = Encoding.UTF8.GetBytes("\u001b]0;窗口标题\u001b\\");
        var titleSplit = Encoding.UTF8.GetBytes("\u001b]2;分片标题\u0007");
        check(new OscDirectoryTracker().Feed(titleBel).Title == "构建中 · 75%", "OSC 2 title is parsed from a BEL terminated sequence");
        check(new OscDirectoryTracker().Feed(titleSt).Title == "窗口标题", "OSC 0 title accepts the ST terminator");
        var splitTracker = new OscDirectoryTracker();
        _ = splitTracker.Feed(titleSplit.AsSpan(0, 6));
        check(splitTracker.Feed(titleSplit.AsSpan(6)).Title == "分片标题", "OSC title split across reads is still parsed");
        check(new OscDirectoryTracker().Feed(Encoding.UTF8.GetBytes("\u001b]2;\u0007")).Title is null, "an empty OSC title is ignored");
        var passthrough = Encoding.UTF8.GetBytes("before\u001b]7;" + uri + "\u0007after");
        var copy = passthrough.ToArray();
        _ = new OscDirectoryTracker().Feed(passthrough);
        check(passthrough.AsSpan().SequenceEqual(copy), "tracking never rewrites terminal bytes");

        var statusTracker = new OscDirectoryTracker();
        check(statusTracker.FeedAll(Encoding.ASCII.GetBytes("\u001b]133;A\u0007")).AgentState == "idle", "OSC 133;A sets idle");
        check(statusTracker.FeedAll(Encoding.ASCII.GetBytes("\u001b]133;C\u0007")).AgentState == "working", "OSC 133;C sets working");
        var exitObs = statusTracker.FeedAll(Encoding.ASCII.GetBytes("\u001b]133;D;2\u0007"));
        check(exitObs.AgentState == "idle" && exitObs.CommandExitCode == 2, "OSC 133;D;2 sets idle with exit code 2");
        check(statusTracker.FeedAll(Encoding.ASCII.GetBytes("\u001b]633;C\u0007")).AgentState == "working", "OSC 633;C sets working");
        check(statusTracker.FeedAll(Encoding.ASCII.GetBytes("\u001b]9;4;1;50\u0007")).Attention == false, "OSC 9;4 progress does not trigger attention");
        var osc9 = statusTracker.FeedAll(Encoding.ASCII.GetBytes("\u001b]9;Need input\u0007"));
        check(osc9.Attention && osc9.Notice == "Need input", "OSC 9 notification triggers attention and carries its text");
        var osc777 = new OscDirectoryTracker().FeedAll(Encoding.UTF8.GetBytes("\u001b]777;notify;Claude Code;构建完成\u0007"));
        check(osc777.Notice == "构建完成", "OSC 777 notify carries its body as the notice");
        var osc99 = new OscDirectoryTracker().FeedAll(Encoding.UTF8.GetBytes("\u001b]99;i=1:d=0;Tests passed\u001b\\"));
        check(osc99.Notice == "Tests passed", "OSC 99 notification carries its payload as the notice");
        var agent = new OscDirectoryTracker().FeedAll(Encoding.UTF8.GetBytes("\u001b]7501;state=blocked;app=claude;msg=Allow Bash?\u0007"));
        check(agent.AgentState == AgentStates.Blocked && agent.Attention && agent.AgentKind == "claude" && agent.Notice == "Allow Bash?",
            "OSC 7501 agent status reports state, agent and message");
        check(new OscDirectoryTracker().FeedAll(Encoding.UTF8.GetBytes("\u001b]7501;status=finished\u0007")).AgentState == AgentStates.Done,
            "OSC 7501 understands synonyms of the agent states");
        check(new OscDirectoryTracker().FeedAll(Encoding.UTF8.GetBytes("\u001b]9;a\u0001b\nc\u0007")).Notice == "a b c", "notices are one line without control characters");

        check(TerminalText.Tail(Encoding.UTF8.GetBytes("one\r\n\u001b[31mtwo\u001b[0m\r\nprogress 10%\rprogress 99%\r\n\u001b]0;title\u0007three\r\n\r\n"), 3)
            .SequenceEqual(["two", "progress 99%", "three"]), "read strips colours, OSC and overwritten progress lines");
        check(TerminalText.FindUsageLimit(Encoding.UTF8.GetBytes("\u001b[1m5-hour limit reached ∙ resets 3pm\u001b[0m (Asia/Shanghai)")) == "3pm", "a Claude usage limit message is recognized");
        check(TerminalText.FindUsageLimit(Encoding.UTF8.GetBytes("You've hit your usage limit. Try again in 2 hours 3 minutes.")) == "2 hours 3 minutes", "a Codex usage limit message is recognized");
        check(TerminalText.FindUsageLimit(Encoding.UTF8.GetBytes("ulimit -n 1024")) is null, "ordinary output is not mistaken for a usage limit");
    }

    private static async Task LiveChecksAsync(Action<bool, string> check, SessionClient client, string cwd)
    {
        await client.EnsureHostAsync();
        var target = Path.Combine(cwd, "reported-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(target);
        var spec = new LaunchSpec
        {
            Id = "osc-" + Guid.NewGuid().ToString("N")[..8], Name = "OSC", ProjectId = "smoke-project",
            Executable = System.Environment.ProcessPath!, Arguments = ["--child"], WorkingDirectory = cwd, Columns = 100, Rows = 30
        };
        var created = await client.CreateAsync(spec);
        try
        {
            using var connection = await client.AttachAsync(created.Id);
            var recording = new Recorder(connection.ReaderStream);
            try
            {
                await recording.WaitContains("BOOT_READY");
                await SendInput(connection, "osc " + Convert.ToBase64String(Encoding.UTF8.GetBytes(target)));
                await recording.WaitContains("OSC_DONE");
                SessionInfo? reported = null;
                for (var i = 0; i < 200 && reported is null; i++)
                {
                    var info = (await client.ListAsync()).Single(s => s.Id == created.Id);
                    if (PathsEqual(info.WorkingDirectory, target)) reported = info;
                    else await Task.Delay(50);
                }
                check(reported is not null, "host publishes the OSC 7 directory for the session");
                check(reported is not null && PathsEqual(reported.Launch.WorkingDirectory, target), "reported directory becomes the restart launch directory");

                await SendInput(connection, "osc " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.Combine(cwd, "missing-" + Guid.NewGuid().ToString("N")))));
                await recording.WaitContains("OSC_DONE", 2);
                var afterInvalid = (await client.ListAsync()).Single(s => s.Id == created.Id);
                check(PathsEqual(afterInvalid.WorkingDirectory, target), "invalid OSC 7 leaves the last known directory intact");

                await SendInput(connection, "osc-title " + Convert.ToBase64String(Encoding.UTF8.GetBytes("构建日志 · 42%")));
                await recording.WaitContains("OSC_TITLE_DONE");
                SessionInfo? titled = null;
                for (var attempt = 0; attempt < 100 && titled is null; attempt++)
                {
                    var info = (await client.ListAsync()).Single(s => s.Id == created.Id);
                    if (info.OscTitle == "构建日志 · 42%") titled = info;
                    else await Task.Delay(50);
                }
                check(titled is not null, "host publishes the OSC title reported by the shell");

                await SendInput(connection, "osc-raw " + Convert.ToBase64String(Encoding.UTF8.GetBytes("\u001b]7501;state=blocked;app=claude;msg=Allow edit?\u0007")));
                await recording.WaitContains("OSC_RAW_DONE");
                var blocked = await WaitForAsync(client, created.Id, s => s.AgentState == AgentStates.Blocked && s.Notice == "Allow edit?");
                check(blocked is { AgentKind: "claude", AttentionAt: not null, NoticeAt: not null }, "host publishes OSC 7501 state, agent and notice");

                var notified = await client.NotifyAsync(created.Id, "deploy finished");
                check(notified.Notice == "deploy finished" && notified.NoticeAt > blocked!.NoticeAt, "termfold notify sets a new notice");
                var hookReport = await client.ReportAgentAsync(new SetStateRequest(created.Id, AgentStates.Done, "hook", null, "sess-42", "codex", "All tests pass"));
                check(hookReport is { AgentState: "done", AgentSessionId: "sess-42", AgentKind: "codex", Notice: "All tests pass" }, "an agent hook reports state, session id and message together");
                var kept = await client.ReportAgentAsync(new SetStateRequest(created.Id, "keep", "hook", null, null, null, "Still here"));
                check(kept.AgentState == "done" && kept.AgentSessionId == "sess-42" && kept.Notice == "Still here", "a keep report changes the notice only");

                await SendInput(connection, "limit");
                var limited = await WaitForAsync(client, created.Id, s => s.UsageLimit is not null);
                check(limited?.UsageLimit == "3pm", "host notices an agent's usage limit in the output");
                var working = await client.ReportAgentAsync(new SetStateRequest(created.Id, AgentStates.Working));
                check(working.UsageLimit is null, "starting to work again clears the usage limit");

                var text = await client.ReadAsync(created.Id, 20);
                check(text.Contains("OSC_RAW_DONE") && !text.Contains('\u001b'), "termfold read returns the recent output as plain text");

                var restarted = await client.RestartAsync(created.Id);
                check(PathsEqual(restarted.WorkingDirectory, target), "restart uses the directory reported by the terminal");
                using var child = System.Diagnostics.Process.GetProcessById(restarted.Pid);
                await client.StopAsync(restarted.Id);
            }
            finally { await recording.StopAsync(); }
        }
        finally
        {
            await client.StopAsync(created.Id);
            await client.DeleteAsync(created.Id);
        }
    }

    private static async Task<SessionInfo?> WaitForAsync(SessionClient client, string id, Func<SessionInfo, bool> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var info = (await client.ListAsync()).Single(s => s.Id == id);
            if (condition(info)) return info;
            await Task.Delay(50);
        }
        return null;
    }

    private static bool PathsEqual(string? left, string? right) =>
        left is not null && right is not null
        && string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static async Task SendInput(Porta.Pty.IPtyConnection connection, string line) =>
        await connection.WriterStream.WriteAsync(Encoding.UTF8.GetBytes(line + "\r"));
}
