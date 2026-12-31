using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using Porta.Pty;
using TermFold.Data;
using TermFold.Protocol;
using TermFold.Sessions;

if (args.FirstOrDefault() == "--child") return Child(args[1..]);
return await SmokeAsync(args);

static int Child(string[] arguments)
{
    // The cwd is reported through a file: a long macOS temp path would wrap in the PTY, and
    // /var is a symlink to /private/var so the physical and logical paths differ.
    if (Environment.GetEnvironmentVariable("WORKBENCH_CWD_REPORT") is { Length: > 0 } report)
        File.WriteAllText(report, Environment.CurrentDirectory);
    Console.OutputEncoding = new UTF8Encoding(false);
    Console.InputEncoding = new UTF8Encoding(false);
    Console.WriteLine("BOOT_READY");
    Console.WriteLine("ENV=" + B64(System.Environment.GetEnvironmentVariable("WORKBENCH_TEST") ?? ""));
    for (var i = 0; i < arguments.Length; i++) Console.WriteLine($"ARG{i}=" + B64(arguments[i]));
    // Like Codex or vim, a size change is when a full-screen program draws its whole screen again: say when it happens.
    new Thread(() =>
    {
        var last = (Console.WindowWidth, Console.WindowHeight);
        while (true)
        {
            Thread.Sleep(30);
            var now = (Console.WindowWidth, Console.WindowHeight);
            if (now == last) continue;
            last = now;
            Console.WriteLine($"SIZE_CHANGED={now.Item1}x{now.Item2}");
        }
    }) { IsBackground = true }.Start();
    string? line;
    while ((line = Console.ReadLine()) is not null)
    {
        if (line == "size") Console.WriteLine($"SIZE={Console.WindowWidth}x{Console.WindowHeight}");
        else if (line == "burst")
        {
            for (var i = 0; i < 500; i++) { Console.WriteLine($"SEQ_{i:D5}_END"); Thread.Sleep(2); }
            Console.WriteLine("BURST_DONE");
        }
        else if (line == "overflow")
        {
            for (var i = 0; i < 90000; i++) Console.WriteLine($"LONG_{i:D6}_abcdefghijklmnopqrstuvwxyz0123456789_END");
            Console.WriteLine("OVERFLOW_DONE");
        }
        else if (line.StartsWith("osc ", StringComparison.Ordinal))
        {
            var target = Encoding.UTF8.GetString(Convert.FromBase64String(line[4..]));
            Console.Write("\u001b]7;" + new Uri(target).AbsoluteUri + "\u0007");
            Console.WriteLine("OSC_DONE");
        }
        else if (line.StartsWith("osc-title ", StringComparison.Ordinal))
        {
            var reported = Encoding.UTF8.GetString(Convert.FromBase64String(line[10..]));
            Console.Write("\u001b]2;" + reported + "\u0007");
            Console.WriteLine("OSC_TITLE_DONE");
        }
        else if (line.StartsWith("osc-raw ", StringComparison.Ordinal))
        {
            Console.Write(Encoding.UTF8.GetString(Convert.FromBase64String(line[8..])));
            Console.WriteLine("OSC_RAW_DONE");
        }
        else if (line == "limit") Console.WriteLine("\u001b[1m5-hour limit reached ∙ resets 3pm\u001b[0m (Asia/Shanghai)");
        else if (line == "exit") { Console.WriteLine("FINAL_OUTPUT_BEFORE_EXIT"); return 37; }
        else Console.WriteLine("ECHO=" + B64(line));
    }
    return 0;
}
static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
/// <summary>
/// Resolves symlinked path segments. macOS temp directories live under /var, which is a link to
/// /private/var: the parent keeps the logical path while the child reports the physical one.
/// </summary>
static string CanonicalPath(string path)
{
    var full = Path.GetFullPath(path);
    var root = Path.GetPathRoot(full) ?? Path.DirectorySeparatorChar.ToString();
    var current = root;
    foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
    {
        var next = Path.Combine(current, segment);
        try { current = new DirectoryInfo(next).ResolveLinkTarget(true)?.FullName ?? next; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { current = next; }
    }
    return current.TrimEnd(Path.DirectorySeparatorChar);
}
static bool SamePath(string left, string right) => string.Equals(
    CanonicalPath(left), CanonicalPath(right),
    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); Console.WriteLine("PASS: " + message); }
static void DumpHostLog(string temp)
{
    // Every log in the temp directory, not just host.log: a scenario may start its own host with a
    // different --log path, and that host is usually the one that died.
    foreach (var log in Directory.EnumerateFiles(temp, "*.log").OrderBy(path => path))
    {
        Console.Error.WriteLine($"Host log tail ({Path.GetFileName(log)}):");
        foreach (var line in File.ReadAllLines(log).TakeLast(40)) Console.Error.WriteLine("  " + line);
    }
}

static void CheckDataSmoke(string directory)
{
    Directory.CreateDirectory(directory);
    var storePath = Path.Combine(directory, "store");
    var store = new TermFoldStore(storePath);
    var defaultShell = OperatingSystem.IsWindows() ? "powershell" : "bash";
    Check(new AppSettings().DefaultShell == defaultShell && store.LoadSettings().DefaultShell == defaultShell, "Default shell matches the current operating system");
    store.SaveSettings(new AppSettings { DefaultShell = "cmd", TerminalBackground = "#123ABC", TerminalBackgroundOpacity = 42 });
    var customized = store.LoadSettings();
    Check(customized.DefaultShell == "cmd", "cmd is an accepted default shell");
    Check(customized.TerminalBackground == "#123ABC" && customized.TerminalBackgroundOpacity == 42, "terminal background color and opacity persist");
    foreach (var unixShell in new[] { "bash", "sh" })
    {
        store.SaveSettings(new AppSettings { DefaultShell = unixShell });
        Check(store.LoadSettings().DefaultShell == unixShell, unixShell + " shell settings persist");
    }
    store.SaveSettings(new AppSettings { DefaultShell = "discovered:Git Bash" });
    Check(store.LoadSettings().DefaultShell == "discovered:Git Bash", "custom or discovered default shell persists");
    try { store.SaveSettings(new AppSettings { DefaultShell = "   " }); throw new Exception("Invalid shell was accepted"); }
    catch (ArgumentException) { Check(true, "empty default shell is rejected"); }
    try { store.SaveSettings(new AppSettings { TerminalBackground = "red" }); throw new Exception("Invalid terminal color was accepted"); }
    catch (ArgumentException) { Check(true, "terminal background settings are validated"); }

    var split = PaneLayout.Split(PaneLayout.Single("a"), "a", "b", "horizontal");
    Check(PaneLayout.SessionIds(split).SequenceEqual(new[] { "a", "b" }) && split.Orientation == "horizontal", "pane split inserts a leaf with requested orientation");
    try { _ = PaneLayout.Split(split, "missing", "c", "vertical"); throw new Exception("Missing active pane was accepted"); }
    catch (ArgumentException) { Check(true, "pane split requires an existing active session"); }
    var normalized = PaneLayout.Normalize(new PaneNode
    {
        First = new PaneNode { SessionId = "a" },
        Second = new PaneNode { First = new PaneNode { SessionId = "b" }, Second = new PaneNode { SessionId = "b" }, Ratio = 0.5 }
    }, new HashSet<string>(new[] { "a", "b" }, StringComparer.Ordinal));
    Check(PaneLayout.SessionIds(normalized).SequenceEqual(new[] { "a", "b" }), "pane normalization prunes duplicate leaves and collapses unary branches");
    Check(PaneLayout.Normalize(PaneLayout.Single("stale"), new HashSet<string>()) is null, "pane normalization prunes invalid sessions");

    var layout = new SavedLayout { SelectedSessionId = "a", Panes = split };
    store.SaveLayout(layout);
    store = new TermFoldStore(storePath);
    Check(PaneLayout.SessionIds(store.LoadLayout().Panes).SequenceEqual(new[] { "a", "b" }), "pane tree persists across store reopen");
    var legacy = System.Text.Json.JsonSerializer.Deserialize<SavedLayout>("{\"SelectedSessionId\":\"legacy\",\"SecondarySessionId\":null}");
    Check(legacy is { SelectedSessionId: "legacy", Panes: null }, "legacy layout JSON defaults Panes to null");
    try { store.SaveLayout(new SavedLayout { Panes = new PaneNode { First = new PaneNode { SessionId = "x" }, Second = new PaneNode { SessionId = "y" }, Ratio = 0.95 } }); throw new Exception("Invalid pane ratio was accepted"); }
    catch (ArgumentException) { Check(true, "layout validation rejects pane ratios outside 0.1..0.9"); }
    try { store.SaveLayout(new SavedLayout { Panes = PaneLayout.Split(PaneLayout.Single("x"), "x", "x", "vertical") }); throw new Exception("Duplicate pane leaf was accepted"); }
    catch (ArgumentException) { Check(true, "layout validation rejects duplicate pane leaves"); }
    var deep = PaneLayout.Single("leaf");
    for (var i = 0; i < 17; i++) deep = new PaneNode { First = deep, Second = PaneLayout.Single("leaf-" + i) };
    try { store.SaveLayout(new SavedLayout { Panes = deep }); throw new Exception("Over-depth pane tree was accepted"); }
    catch (ArgumentException) { Check(true, "layout validation rejects pane trees deeper than 16"); }
}

static async Task<int> SmokeAsync(string[] args)
{
    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    var host = args.FirstOrDefault() ?? Path.Combine(root, "src/TermFold.SessionHost/bin/" + (AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug") + "/net10.0/TermFold.SessionHost" + (OperatingSystem.IsWindows() ? ".exe" : ""));
    // CI points this outside the checkout so a failure uploads its host log as an artifact. Pipe
    // names still live in the system temp directory, so the unix socket path limit is unaffected.
    var evidenceRoot = Environment.GetEnvironmentVariable("TERMFOLD_SMOKE_DIR") is { Length: > 0 } configured
        ? Path.GetFullPath(configured)
        : Path.GetTempPath();
    var temp = Path.Combine(evidenceRoot, "workbench-smoke-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temp);
    var cwd = Path.Combine(temp, "cwd with spaces"); Directory.CreateDirectory(cwd);
    var options = new SessionClientOptions { HostExecutablePath = host, PipeName = SmokePipes.New("smoke"), LogPath = Path.Combine(temp, "host.log"), StatePath = Path.Combine(temp, "state.json") };
    using var client = new SessionClient(options);
    IPtyConnection? current = null;
    Recorder? recording = null;
    var hostPids = new HashSet<int>();
    try
    {
        await CheckProtocolAsync();
        if (args is [_, "--upgrade-from", var baseline])
        {
            using var previous = new SessionClient(options with { HostExecutablePath = baseline });
            try
            {
                await previous.EnsureHostAsync();
                var old = await client.GetHostInfoAsync();
                Check(!old.SupportsConfirmedShutdown && !old.SupportsConfirmedClose, $"baseline {old.ProgramVersion} lacks conditional close and shutdown");
                var child = await previous.CreateAsync(new LaunchSpec
                {
                    Name = "升级测试", ProjectId = "upgrade", Executable = Environment.ProcessPath!,
                    Arguments = ["--child"], WorkingDirectory = cwd
                });
                await ReadUntilAsync(client, child.Id, "BOOT_READY");
                try
                {
                    await client.ShutdownConfirmedAsync(RunningProcess.Capture([child]));
                    throw new Exception("Old host accepted conditional shutdown.");
                }
                catch (SessionException ex) when (ex.Code == ErrorCodes.LegacyShutdown) { }
                await client.WriteInputAsync(child.Id, Encoding.UTF8.GetBytes("upgrade-probe\r"));
                var marker = "ECHO=" + B64("upgrade-probe");
                await ReadUntilAsync(client, child.Id, marker);
                Check((await client.ListAsync()).Single().Pid == child.Pid, "legacy refusal preserves the interactive PTY");
                await previous.ShutdownAsync();
                await client.EnsureHostAsync();
                var updated = await client.GetHostInfoAsync();
                Check(updated.SupportsConfirmedClose && updated.SupportsConfirmedShutdown, "replacement host advertises both capabilities");
                var migrated = (await client.ListAsync()).Single();
                Check(migrated.RestoredFromState && migrated.Id == child.Id && migrated.Name == child.Name &&
                    (await client.ReadAsync(migrated.Id)).Contains(marker), "old history and scrollback survive upgrade");
                var running = await client.RestartAsync(migrated.Id);
                await ReadUntilAsync(client, running.Id, "BOOT_READY", occurrences: 2);
                Check(await client.CloseConfirmedAsync(running.Id, running) && (await client.ListAsync()).Count == 0,
                    "upgraded session restarts and closes cleanly");
                Check(await client.ShutdownConfirmedAsync(new HashSet<RunningProcess>()), "new host exits after migration");
                return 0;
            }
            finally { await previous.ShutdownAsync(); }
        }
        var legacy = options with { PipeName = SmokePipes.New("legacy") };
        using (var pipe = new NamedPipeServerStream(Wire.FitPipeName(legacy.PipeName), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        using (var legacyClient = new SessionClient(legacy))
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var pending = legacyClient.ShutdownConfirmedAsync(new HashSet<RunningProcess>(), deadline.Token);
            await pipe.WaitForConnectionAsync(deadline.Token);
            using var reader = Wire.Reader(pipe);
            using var writer = Wire.Writer(pipe);
            var ping = await Wire.ReadAsync(reader, deadline.Token);
            Check(ping?.Action == "ping", "conditional shutdown checks host capabilities first");
            var payload = System.Text.Json.JsonSerializer.SerializeToElement(new { processId = Environment.ProcessId, protocolVersion = 2 });
            await Wire.WriteAsync(writer, new Message { Id = ping!.Id, Action = "ok", Payload = payload }, deadline.Token);
            try { await pending; throw new Exception("Legacy shutdown should have been rejected."); }
            catch (SessionException ex) when (ex.Code == ErrorCodes.LegacyShutdown)
            {
                Check(true, "missing host capability refuses shutdown without fallback");
            }
        }
        await ReconnectVerification.RunAsync(Check);
        // Exercise native OSC paths even on Linux CI outside WSL.
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is null)
            Environment.SetEnvironmentVariable("WSL_DISTRO_NAME", "TermFoldSmoke");
        await OscVerification.RunAsync(Check, client, cwd);
        CheckDataSmoke(Path.Combine(temp, "data"));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.EnsureHostAsync()));
        hostPids.Add(client.HostProcessId!.Value);
        Check(client.HostProcessId.HasValue, "EnsureHostAsync starts custom host and concurrent startup is idempotent");
        {
            // A client that connects and closes before the host accepts it -- a readiness probe giving up at
            // its 250 ms timeout -- once ended the host's accept loop, and the host with every session in it.
            var acceptingPid = client.HostProcessId!.Value;
            for (var i = 0; i < 50; i++)
            {
                using var vanishing = new NamedPipeClientStream(".", Wire.FitPipeName(options.PipeName), PipeDirection.InOut, PipeOptions.Asynchronous);
                try { await vanishing.ConnectAsync(2000); } catch (TimeoutException) { }
            }
            await Task.Delay(300);
            Check(await client.ProbeAsync() && client.HostProcessId == acceptingPid, "clients that connect and close at once leave the host running");
        }
        var expectedArgs = new[] { "two words", "", "quote\"inside", "trailing slash\\", "中文参数" };
        var spec = new LaunchSpec
        {
            Id = "smoke-session", Name = "Smoke", ProjectId = "smoke-project", Executable = System.Environment.ProcessPath!,
            Arguments = new[] { "--child" }.Concat(expectedArgs).ToArray(), WorkingDirectory = cwd,
            Environment = new Dictionary<string, string>
            {
                ["WORKBENCH_TEST"] = "value with spaces 中文",
                ["WORKBENCH_CWD_REPORT"] = Path.Combine(temp, "child-cwd.txt")
            }, Columns = 120, Rows = 32
        };
        var created = await client.CreateAsync(spec);
        Check(created.Pid > 0 && created.State == "running", "real PTY child created");
        await ExpectError(async () => _ = await client.DeleteAsync(created.Id), "running sessions cannot be deleted");
        current = await client.AttachAsync(created.Id);
        recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("ARG4=" + B64(expectedArgs[4]));
        var output = recording.Text;
        var childCwdReport = Path.Combine(temp, "child-cwd.txt");
        Check(File.Exists(childCwdReport) && SamePath(File.ReadAllText(childCwdReport), cwd), "child working directory preserves spaces");
        Check(output.Contains("ENV=" + B64("value with spaces 中文")), "inherited environment override survives Unicode and spaces");
        for (var i = 0; i < expectedArgs.Length; i++) Check(output.Contains($"ARG{i}=" + B64(expectedArgs[i])), $"argv[{i}] round trips exactly");
        await Send(current, "hello interactive");
        await recording.WaitContains("ECHO=" + B64("hello interactive"));
        Check(true, "interactive input crosses pipe and PTY");
        await ((PipePtyConnection)current).ResizeAsync(93, 27);
        await Send(current, "size");
        await recording.WaitContains("SIZE=93x27");
        var resized = (await client.ListAsync()).Single(s => s.Id == created.Id);
        Check(resized.Columns == 93 && resized.Rows == 27, "resize changes actual child console and metadata");
        await ExpectError(() => ((PipePtyConnection)current).ResizeAsync(0, 25), "invalid resize reports host error");
        await ExpectError(async () => { using var duplicate = await client.AttachAsync(created.Id); }, "second concurrent attachment rejected");
        await ExpectError(() => client.CreateAsync(spec), "duplicate session id rejected");
        await ExpectError(() => client.CreateAsync(spec with { Id = "bad-cwd", WorkingDirectory = Path.Combine(temp, "missing") }), "invalid cwd reports actionable error");
        await ExpectError(() => client.CreateAsync(spec with { Id = "bad-exe", Executable = "nonexistent-workbench-program-xyz.exe" }), "invalid executable reports spawn error");
        Check((await client.RenameAsync(created.Id, "Renamed")).Name == "Renamed", "rename round trips");
        await CheckUnixExecutableResolutionAsync(client, cwd);

        await recording.StopAsync();
        // SupportsCancellableRead is a real guarantee: an idle pending read returns promptly and consumes no byte.
        using (var cancel = new CancellationTokenSource(100))
        {
            try { _ = await current.ReaderStream.ReadAsync(new byte[8192], cancel.Token); throw new Exception("Idle read unexpectedly completed"); }
            catch (OperationCanceledException) { Check(true, "idle read cancellation leaves PTY alive"); }
        }
        recording = new Recorder(current.ReaderStream);
        await Send(current, "burst");
        await recording.WaitContains("SEQ_00010_END");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => ((PipePtyConnection)current).ResizeAsync(93, 27))
            .Concat(Enumerable.Range(0, 12).Select(async _ => { _ = (await client.ListAsync()).Count; })));
        Check(true, "concurrent request ids and resize acknowledgements remain responsive during live output");
        await recording.StopAsync();
        current.Dispose(); current = null;
        // Host must continue draining while detached. Attach during output, then verify each complete byte range once.
        await Task.Delay(80);
        current = await client.AttachAsync(created.Id);
        recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("BURST_DONE");
        output = recording.Text;
        var sequence = Regex.Matches(output, "SEQ_(\\d{5})_END").Select(m => int.Parse(m.Groups[1].Value)).ToArray();
        Check(sequence.SequenceEqual(Enumerable.Range(0, 500)), "atomic replay/live boundary has all 500 ordered records exactly once");
        Check((await client.ListAsync()).Single(s => s.Id == created.Id).Pid == created.Pid, "detach and reattach retain same PTY process");
        await recording.StopAsync();
        byte[]? replayBytes = null;
        for (var cycle = 0; cycle < 8; cycle++)
        {
            current.Dispose();
            current = await client.AttachAsync(created.Id); // Deliberately no settling delay.
            recording = new Recorder(current.ReaderStream);
            var snapshot = (PipePtyConnection)current;
            await recording.WaitLength(checked((int)(snapshot.ReplayEnd - snapshot.ReplayStart)));
            await recording.StopAsync();
            if (replayBytes is not null && !replayBytes.SequenceEqual(recording.Bytes)) throw new Exception("Raw replay bytes changed while child was idle");
            replayBytes = recording.Bytes;
        }
        Check(true, "eight immediate detach/reattach cycles retain byte-for-byte identical raw replay");
        recording = new Recorder(current.ReaderStream);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Send(current, "parallel-" + i)));
        for (var i = 0; i < 12; i++) await recording.WaitContains("ECHO=" + B64("parallel-" + i));
        Check(true, "parallel input writes remain complete without interleaving");
        var eventExit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        current.ProcessExited += (_, e) => eventExit.TrySetResult(e.ExitCode);
        await Send(current, "exit");
        await recording.WaitContains("FINAL_OUTPUT_BEFORE_EXIT");
        await recording.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(await eventExit.Task.WaitAsync(TimeSpan.FromSeconds(5)) == 37 && current.WaitForExit(0) && current.ExitCode == 37, "exit event, WaitForExit and exit code agree after final output drains");
        current.Dispose(); current = null;
        await Task.Delay(50);
        current = await client.AttachAsync(created.Id);
        recording = new Recorder(current.ReaderStream);
        await recording.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(recording.Text.Contains("FINAL_OUTPUT_BEFORE_EXIT") && current.WaitForExit(1000) && current.ExitCode == 37, "exited session replays output then exit");
        current.Resize(80, 24);
        Check(true, "final layout resize against an exited PTY is ignored without crashing");
        current.Dispose(); current = null;
        var restarted = await client.RestartAsync(created.Id);
        Check(restarted.Pid != created.Pid && restarted.Name == "Renamed" && restarted.Columns == 93, "restart retains launch, name and size with a new process");
        current = await client.AttachAsync(created.Id);
        recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("BOOT_READY");
        await current.KillAsync();
        await recording.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Check(current.WaitForExit(1000) && (await client.ListAsync()).Single(s => s.Id == created.Id).State == "exited", "IPtyConnection.KillAsync kills and reaps real PTY without blocking output drain");
        current.Dispose(); current = null;
        Check((await client.StopAsync(created.Id)).State == "exited", "stop on exited session is idempotent");

        // Exercise bounded replay with a detached producer exceeding 1 MiB.
        var large = await client.CreateAsync(spec with { Id = "bounded", Name = "Bounded" });
        current = await client.AttachAsync(large.Id);
        recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("BOOT_READY");
        await Send(current, "overflow");
        await recording.StopAsync(); current.Dispose(); current = null;
        await Task.Delay(3500);
        current = await client.AttachAsync(large.Id);
        var pipeConnection = (PipePtyConnection)current;
        recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("OVERFLOW_DONE", 30000);
        // The kept suffix, after the few bytes that restore the terminal modes the trimmed part had set.
        Check(pipeConnection.ReplayStart > 0 && pipeConnection.ReplayEnd - pipeConnection.ReplayStart <= 1048576 + 1024, "detached raw replay retains bounded 1 MiB suffix");
        var records = Regex.Matches(recording.Text, "LONG_(\\d{6})_abcdefghijklmnopqrstuvwxyz0123456789_END").Select(m => int.Parse(m.Groups[1].Value)).ToArray();
        Check(records.Length > 0 && records.Zip(records.Skip(1)).All(p => p.Second == p.First + 1) && records[^1] == 89999, "bounded replay suffix remains ordered and reaches final record");
        {
            // A trimmed replay no longer holds what first drew the screen, so the host changes the size by a row
            // and back: the program sees both changes after the replay and draws its whole screen again.
            var replayLength = checked((int)(pipeConnection.ReplayEnd - pipeConnection.ReplayStart));
            await recording.WaitLength(replayLength);
            string After() => Encoding.UTF8.GetString(recording.Bytes.AsSpan(replayLength));
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline && Regex.Matches(After(), "SIZE_CHANGED=").Count < 2) await Task.Delay(100);
            var changes = Regex.Matches(After(), @"SIZE_CHANGED=(\d+)x(\d+)").Select(m => m.Groups[2].Value).ToArray();
            Check(changes.Length >= 2 && changes[^1] == spec.Rows.ToString() && changes[0] != spec.Rows.ToString(),
                $"attaching to a trimmed replay makes the program redraw: it sees the size change and change back ({string.Join(", ", changes)})");
        }
        await recording.StopAsync(); current.Dispose(); current = null;
        await client.StopAsync(large.Id);

        // Restart host, not the UI: saved launch metadata is restored without claiming old processes survived.
        var hostPid = client.HostProcessId!.Value;
        using (var hostProcess = Process.GetProcessById(hostPid)) { hostProcess.Kill(); await hostProcess.WaitForExitAsync(); }
        await client.EnsureHostAsync(); hostPids.Add(client.HostProcessId!.Value);
        var history = (await client.ListAsync()).Single(s => s.Id == created.Id);
        Check(history.Pid == 0 && history.RestoredFromState && history.State == "exited" && history.Name == "Renamed" && history.Launch.Arguments.SequenceEqual(spec.Arguments), "host restart restores saved session metadata and exact launch spec");
        var restored = await client.RestartAsync(created.Id);
        current = await client.AttachAsync(restored.Id); recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("ARG4=" + B64(expectedArgs[4]));
        Check(recording.Text.Contains("ENV=" + B64("value with spaces 中文")), "restored launch restarts with correct env and argv");
        await recording.StopAsync(); current.Dispose(); current = null;
        await client.StopAsync(restored.Id);

        // Verify resume mode uses ResumeArguments without overwriting original Arguments, and falls back when empty.
        var resumeArgs = new[] { "--child" }.Concat(expectedArgs.Take(4)).Append("RESUME_ARG_MARKER").ToArray();
        var resumable = await client.CreateAsync(spec with { Id = "resume-check", Name = "ResumeCheck", ResumeArguments = resumeArgs });
        await client.StopAsync(resumable.Id);
        var resumed = await client.RestartAsync(resumable.Id, "resume");
        current = await client.AttachAsync(resumed.Id); recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("ARG4=" + B64("RESUME_ARG_MARKER"));
        Check(resumed.Launch.Arguments.SequenceEqual(spec.Arguments) && resumed.Launch.ResumeArguments.SequenceEqual(resumeArgs), "resume restart uses ResumeArguments and preserves original Arguments");
        await recording.StopAsync(); current.Dispose(); current = null;
        await client.StopAsync(resumable.Id);
        await client.DeleteAsync(resumable.Id);

        var noResume = await client.CreateAsync(spec with { Id = "no-resume-check", Name = "NoResumeCheck" });
        await client.StopAsync(noResume.Id);
        var fallback = await client.RestartAsync(noResume.Id, "resume");
        current = await client.AttachAsync(fallback.Id); recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("ARG4=" + B64(expectedArgs[4]));
        Check(true, "resume restart with empty ResumeArguments falls back to original Arguments");
        await recording.StopAsync(); current.Dispose(); current = null;
        await client.StopAsync(noResume.Id);
        await client.DeleteAsync(noResume.Id);
        Check(await client.DeleteAsync(restored.Id) && !(await client.ListAsync()).Any(s => s.Id == restored.Id), "exited session deletion removes persisted host history");
        Check(await client.DeleteAsync(restored.Id), "deleting an already removed session is idempotent");
        // Resume arguments may name the agent's own session; the host fills in the id the agent's hook reported.
        var agentResume = await client.CreateAsync(spec with { Id = "agent-resume", Name = "AgentResume", Arguments = ["--child"],
            ResumeArguments = ["--child", "resume=" + AgentResume.Placeholder] });
        await client.StopAsync(agentResume.Id);
        var notYet = await client.RestartAsync(agentResume.Id, "resume");
        // The child numbers the arguments after "--child": the resume argument would be ARG0.
        await ReadUntilAsync(client, notYet.Id, "ENV=");
        await Task.Delay(300);
        Check(!(await client.ReadAsync(notYet.Id, 500)).Contains("ARG0="), "resume without a recorded agent session starts normally instead of guessing");
        await client.ReportAgentAsync(new SetStateRequest(agentResume.Id, AgentStates.Idle, "hook", null, "abc-123", "claude"));
        await client.StopAsync(agentResume.Id);
        var resumedAgent = await client.RestartAsync(agentResume.Id, "resume");
        var resumedText = await ReadUntilAsync(client, resumedAgent.Id, "ARG0=" + B64("resume=abc-123"));
        Check(resumedText.Contains("ARG0=" + B64("resume=abc-123")) && resumedAgent.AgentSessionId == "abc-123",
            "resume fills in the agent session id the hook reported, and keeps it on the new session");
        await client.StopAsync(agentResume.Id);
        await client.DeleteAsync(agentResume.Id);

        // The CLI's agent hooks: Claude Code sends JSON on stdin, Codex passes it as an argument.
        var cli = Path.Combine(root, "src/TermFold.Cli/bin/" + (AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug") + "/net10.0/termfold" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        if (File.Exists(cli))
        {
            var hooked = await client.CreateAsync(spec with { Id = "hook-check", Name = "HookCheck", Arguments = ["--child"] });
            var hookEnv = new Dictionary<string, string> { ["TERMFOLD_SESSION_ID"] = hooked.Id, ["TERMFOLD_PIPE"] = options.PipeName! };
            await RunCliAsync(cli, ["hook", "claude", "UserPromptSubmit"], hookEnv, "{\"session_id\":\"claude-77\",\"hook_event_name\":\"UserPromptSubmit\"}");
            var afterPrompt = (await client.ListAsync()).Single(s => s.Id == hooked.Id);
            Check(afterPrompt is { AgentState: "working", AgentSessionId: "claude-77", AgentKind: "claude" }, "claude hook: a submitted prompt marks the terminal working and records the conversation id");
            await RunCliAsync(cli, ["hook", "claude", "Notification"], hookEnv, "{\"session_id\":\"claude-77\",\"message\":\"Claude needs your permission to use Bash\"}");
            var afterNotify = (await client.ListAsync()).Single(s => s.Id == hooked.Id);
            Check(afterNotify is { AgentState: "blocked", Notice: "Claude needs your permission to use Bash", AttentionAt: not null }, "claude hook: a permission prompt marks the terminal blocked with the question");
            await RunCliAsync(cli, ["hook", "claude", "Stop"], hookEnv, "{\"session_id\":\"claude-77\"}");
            Check((await client.ListAsync()).Single(s => s.Id == hooked.Id).AgentState == "done", "claude hook: stop marks the task done");
            var codexExit = await RunCliAsync(cli, ["hook", "codex", "{\"type\":\"agent-turn-complete\",\"thread-id\":\"codex-9\",\"last-assistant-message\":\"Refactor complete\\nDetails\"}"], hookEnv, null);
            var afterCodex = (await client.ListAsync()).Single(s => s.Id == hooked.Id);
            Check(codexExit.Code == 0 && afterCodex is { AgentSessionId: "codex-9", AgentKind: "codex", Notice: "Refactor complete" }, "codex notify: a finished turn records the thread id and the first line of the reply");
            var outside = await RunCliAsync(cli, ["hook", "claude", "Stop"], new Dictionary<string, string> { ["TERMFOLD_SESSION_ID"] = "", ["TERMFOLD_PIPE"] = "nobody-listens" }, "{}");
            Check(outside.Code == 0, "a hook outside TermFold exits 0 so it never fails the agent");
            var read = await RunCliAsync(cli, ["read", "--lines", "5"], hookEnv, null);
            Check(read.Code == 0 && read.Output.Contains("BOOT_READY") && read.Output.Contains("ENV="), "termfold read inside a terminal reads that terminal");

            var codexHome = Path.Combine(temp, "codex-home");
            Directory.CreateDirectory(codexHome);
            await File.WriteAllTextAsync(Path.Combine(codexHome, "config.toml"), "model = \"o4\"\n\n[profiles.fast]\nmodel = \"mini\"\n");
            var codexEnv = new Dictionary<string, string> { ["CODEX_HOME"] = codexHome };
            await RunCliAsync(cli, ["integration", "install", "codex"], codexEnv, null);
            await RunCliAsync(cli, ["integration", "install", "codex"], codexEnv, null);
            var toml = await File.ReadAllTextAsync(Path.Combine(codexHome, "config.toml"));
            Check(Regex.Matches(toml, "termfold").Count == 1 && toml.IndexOf("notify", StringComparison.Ordinal) < toml.IndexOf("[profiles", StringComparison.Ordinal),
                "codex integration adds one top-level notify entry, before the first table, once");
            await RunCliAsync(cli, ["integration", "install", "codex", "--uninstall"], codexEnv, null);
            Check(!(await File.ReadAllTextAsync(Path.Combine(codexHome, "config.toml"))).Contains("termfold"), "codex integration uninstalls cleanly");
            await File.WriteAllTextAsync(Path.Combine(codexHome, "config.toml"), "notify = [\"other-tool\"]\n");
            var clash = await RunCliAsync(cli, ["integration", "install", "codex"], codexEnv, null);
            Check(clash.Code == 0 && (await File.ReadAllTextAsync(Path.Combine(codexHome, "config.toml"))) == "notify = [\"termfold\", \"hook\", \"codex-chain\", \"--\", \"other-tool\"]\n",
                "codex integration keeps calling another notify program");
            await RunCliAsync(cli, ["integration", "install", "codex", "--uninstall"], codexEnv, null);
            Check(await File.ReadAllTextAsync(Path.Combine(codexHome, "config.toml")) == "notify = [\"other-tool\"]\n", "codex integration gives the notify program back unchanged");

            Directory.CreateDirectory(Path.Combine(temp, "caller", "sub dir"));
            foreach (var (typed, expected) in new[] { ("sub dir", "caller/sub dir"), (".", "caller"), ("..", "") })
            {
                var opened = await RunCliAsync(cli, ["new", "--name", "Cwd", "--cwd", typed, "--", Environment.ProcessPath!, "--child", "--token=FAKE-ARG"], hookEnv, null, Path.Combine(temp, "caller"));
                var there = (await client.ListAsync()).SingleOrDefault(s => s.Id == opened.Output.Trim());
                Check(there is not null && Path.TrimEndingDirectorySeparator(there.WorkingDirectory) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(temp, expected))),
                    $"termfold new --cwd '{typed}' starts from the caller's folder");
                if (typed != "..")
                {
                    await client.StopAsync(there!.Id);
                    await client.DeleteAsync(there.Id);
                    continue;
                }
                var summary = await RunCliAsync(cli, ["list", "--json"], hookEnv, null);
                var full = await RunCliAsync(cli, ["list", "--json", "--full"], hookEnv, null);
                Check(summary.Output.Contains(there!.Id) && !summary.Output.Contains("FAKE-ARG") && full.Output.Contains("FAKE-ARG"), "termfold list --json leaves out arguments unless --full is given");
                async Task<int> Wait(string id, string state) => (await RunCliAsync(cli, ["wait", id, "--state", state, "--timeout", "2"], hookEnv, null)).Code;
                Check(await Wait(there.Id, "idel") == 2, "termfold wait: a misspelled state is an error");
                Check(await Wait(there.Id, "blocked") == 124, "termfold wait: 124 on timeout");
                await client.StopAsync(there.Id);
                Check(await Wait(there.Id, "blocked") == 3 && await Wait(there.Id, "exited") == 0, "termfold wait: an early end is not success");
                await client.DeleteAsync(there.Id);
                Check(await Wait(there.Id, "blocked") == 4, "termfold wait: a removed session ends the wait at once");
            }
            await client.StopAsync(hooked.Id);
            await client.DeleteAsync(hooked.Id);
        }
        else Check(true, "CLI hook checks skipped: build src/TermFold.Cli first");

        // A client that has not read everything when its session is restarted must still get the rest and the exit.
        // Losing them looks like a dropped connection, and the reconnect then fails on the replaced session.
        // A raw pipe is used because the real client always reads ahead.
        var replaced = await client.CreateAsync(spec with { Id = "replace-check", Name = "ReplaceCheck", Arguments = ["--child"] });
        var received = new MemoryStream();
        var last = "";
        using (var behind = new NamedPipeClientStream(".", Wire.FitPipeName(options.PipeName), PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await behind.ConnectAsync(limit.Token);
            using var behindReader = Wire.Reader(behind);
            // Not disposed: its flush throws once the host has closed the pipe.
            var behindWriter = Wire.Writer(behind);
            await Wire.WriteAsync(behindWriter, Message.Create("attach", "attach", new SessionId(replaced.Id)), limit.Token);
            Check((await Wire.ReadAsync(behindReader, limit.Token))?.Action == "ok", "raw client attaches");
            await Wire.WriteAsync(behindWriter, Message.Create(null, "input", new InputRequest(Encoding.UTF8.GetBytes("burst\r"))), limit.Token);
            await ReadUntilAsync(client, replaced.Id, "BURST_DONE");
            await client.RestartAsync(replaced.Id);
            try
            {
                while (await Wire.ReadAsync(behindReader, limit.Token) is { } message)
                {
                    last = message.Action;
                    if (last == "output") received.Write(message.Get<OutputFrame>().Data);
                }
            }
            catch (IOException) { }
        }
        Check(Encoding.UTF8.GetString(received.ToArray()).Contains("BURST_DONE") && last == "exit",
            "a client that is behind receives the remaining output and the exit when its session is restarted");
        await client.StopAsync(replaced.Id);
        await client.DeleteAsync(replaced.Id);

        // Output saved when the host stops comes back above the restarted terminal's new output.
        var persisted = await client.CreateAsync(spec with { Id = "persist-check", Name = "PersistCheck", Arguments = ["--child"] });
        current = await client.AttachAsync(persisted.Id); recording = new Recorder(current.ReaderStream);
        await recording.WaitContains("BOOT_READY");
        await Send(current, "persist-marker-line");
        await recording.WaitContains("ECHO=" + B64("persist-marker-line"));
        await recording.StopAsync(); current.Dispose(); current = null;
        await client.ShutdownAsync();
        await client.EnsureHostAsync(); hostPids.Add(client.HostProcessId!.Value);
        Check((await client.ReadAsync(persisted.Id)).Contains("ECHO=" + B64("persist-marker-line")), "termfold read shows the saved output of a terminal that is not running");
        var reborn = await client.RestartAsync(persisted.Id);
        var rebornText = await ReadUntilAsync(client, reborn.Id, "BOOT_READY", occurrences: 2);
        Check(rebornText.Contains("ECHO=" + B64("persist-marker-line")) && rebornText.Contains("↻"), "output saved at shutdown is shown above the restarted terminal's output");
        await client.StopAsync(reborn.Id);
        await client.DeleteAsync(reborn.Id);
        var scrollbackDir = Path.GetFullPath(options.StatePath!) + ".scrollback";
        // Only this terminal's file: other sessions still in the host's history keep theirs.
        var persistedFile = Path.Combine(scrollbackDir, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(persisted.Id)))[..32] + ".bin");
        Check(!File.Exists(persistedFile), "closing a terminal deletes its saved output");

        var info = await client.GetHostInfoAsync();
        Check(!string.IsNullOrWhiteSpace(info.ProgramVersion), "host reports application version");
        using var shutdownProcess = Process.GetProcessById(info.ProcessId);
        await client.ShutdownAsync();
        Check(shutdownProcess.HasExited, "shutdown waits for host exit");
        await client.ShutdownAsync();
        Check(true, "shutdown without running host is idempotent");
        var quietState = Path.Combine(temp, "quiet-state.json");
        var quietLog = Path.Combine(temp, "quiet.log");
        using (var quiet = new SessionClient(options with { PipeName = SmokePipes.New("quiet"), StatePath = quietState, LogPath = quietLog, ReplayEnabled = false, LogEnabled = false }))
        {
            await quiet.EnsureHostAsync(); hostPids.Add(quiet.HostProcessId!.Value);
            var quietSession = await quiet.CreateAsync(spec with { Id = "quiet" });
            using (var initial = await quiet.AttachAsync(quietSession.Id))
            {
                var first = new Recorder(initial.ReaderStream);
                // Without replay, whatever the child printed before this attach is gone, BOOT_READY included.
                await Send(initial, "quiet-first-marker");
                await first.WaitContains("ECHO=" + B64("quiet-first-marker"));
                await first.StopAsync();
            }
            Check(!await quiet.ShutdownConfirmedAsync(new HashSet<RunningProcess>()), "idle shutdown refuses a newly started child");
            using (var again = await quiet.AttachAsync(quietSession.Id))
            {
                var live = new Recorder(again.ReaderStream);
                await Send(again, "quiet-live-marker");
                await live.WaitContains("ECHO=" + B64("quiet-live-marker"));
                Check(!live.Text.Contains("BOOT_READY"), "disabled replay retains live output but omits old output");
                await live.StopAsync();
            }
            var staleApproval = RunningProcess.Capture([quietSession]);
            var priorExit = await quiet.StopAsync(quietSession.Id);
            quietSession = await quiet.RestartExitedAsync(priorExit);
            try
            {
                await quiet.RestartExitedAsync(priorExit);
                throw new Exception("Stale reconnect replaced a running terminal.");
            }
            catch (SessionException ex) when (ex.Code == ErrorCodes.SessionChanged) { }
            Check((await quiet.ListAsync()).Single().Pid == quietSession.Pid, "stale reconnect leaves replacement process intact");
            Check(!await quiet.ShutdownConfirmedAsync(staleApproval), "same-id restart invalidates shutdown approval");
            var modified = File.GetLastWriteTimeUtc(quietState);
            await Task.Delay(1200);
            Check(File.GetLastWriteTimeUtc(quietState) == modified, "idle host does not rewrite unchanged state");
            using var childProcess = Process.GetProcessById(quietSession.Pid);
            Check(await quiet.ShutdownConfirmedAsync(RunningProcess.Capture([quietSession])), "confirmed shutdown accepted");
            Check(childProcess.HasExited, "graceful shutdown reaps running PTY child");
            Check(!File.Exists(quietLog), "disabled host logging creates no log file");
            await quiet.EnsureHostAsync(); hostPids.Add(quiet.HostProcessId!.Value);
            Check((await quiet.ListAsync()).Single().RestoredFromState, "graceful shutdown preserves history for next start");
            await quiet.ShutdownAsync();
        }
        // Verify protocol v2 event subscription (snapshot -> upsert -> exited -> removed) and coded errors.
        {
            await client.EnsureHostAsync(); hostPids.Add(client.HostProcessId!.Value);
            using var subCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var events = new System.Threading.Channels.Channel<SessionEvent>[1];
            events[0] = System.Threading.Channels.Channel.CreateUnbounded<SessionEvent>();
            var subTask = Task.Run(async () =>
            {
                try
                {
                    await client.SubscribeEventsAsync(ev => { events[0].Writer.TryWrite(ev); return Task.CompletedTask; }, subCts.Token);
                    events[0].Writer.TryComplete();
                }
                catch (Exception ex)
                {
                    events[0].Writer.TryComplete(ex);
                    throw;
                }
            });
            var snap = await events[0].Reader.ReadAsync(subCts.Token);
            Check(snap.Kind == "snapshot" && snap.Sessions is not null, "subscribe-events pushes initial snapshot");
            var evSession = await client.CreateAsync(spec with { Id = "ev-check", Name = "EventCheck" });
            SessionEvent? upsert = null;
            while (upsert is null)
            {
                var next = await events[0].Reader.ReadAsync(subCts.Token);
                if (next.Kind == "upsert" && next.Session?.Id == "ev-check") upsert = next;
            }
            Check(upsert.Session!.State == "running", "subscribe-events pushes upsert on create");
            await client.StopAsync(evSession.Id);
            SessionEvent? exitedEv = null;
            while (exitedEv is null)
            {
                var next = await events[0].Reader.ReadAsync(subCts.Token);
                if (next.Kind == "upsert" && next.Session?.Id == "ev-check" && next.Session.State == "exited") exitedEv = next;
            }
            Check(exitedEv.Session!.State == "exited", "subscribe-events pushes upsert on exit");
            await client.DeleteAsync(evSession.Id);
            SessionEvent? removedEv = null;
            while (removedEv is null)
            {
                var next = await events[0].Reader.ReadAsync(subCts.Token);
                if (next.Kind == "removed" && next.SessionId == "ev-check") removedEv = next;
            }
            Check(true, "subscribe-events pushes removed on delete");
            subCts.Cancel();
            try { await subTask; } catch (OperationCanceledException) { }

            try { await client.RenameAsync("missing-session-id", "NewName"); Check(false, "expected coded not-found"); }
            catch (SessionException ex) { Check(ex.Code == ErrorCodes.NotFound, "v2 error responses carry structured Code"); }
            await client.ShutdownAsync();
        }
        Check(true, "all host/session smoke scenarios completed");
        Console.WriteLine("Smoke artifacts: " + temp);
        return 0;
    }
    catch (Exception ex)
    {
        // Public CI annotations must not include PTY output, environment values or local paths.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            var locations = new StackTrace(ex, true).GetFrames()
                .Where(frame => frame.GetFileLineNumber() > 0)
                .Select(frame => $"{Path.GetFileName(frame.GetFileName())}:{frame.GetFileLineNumber()}")
                .Take(5);
            Console.Error.WriteLine($"::warning title=Session smoke failure::{ex.GetType().Name} at {string.Join(" > ", locations)}");
        }
        Console.Error.WriteLine(ex);
        DumpHostLog(temp);
        Console.Error.WriteLine("Smoke artifacts: " + temp);
        return 1;
    }
    finally
    {
        if (recording is not null) await recording.StopAsync();
        current?.Dispose();
        foreach (var pid in hostPids)
        {
            try { using var process = Process.GetProcessById(pid); process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            catch (ArgumentException) { } catch (InvalidOperationException) { }
        }
    }
}
static async Task CheckUnixExecutableResolutionAsync(SessionClient client, string cwd)
{
    if (OperatingSystem.IsWindows()) return;
    var bin = Path.Combine(cwd, "unix bin with spaces");
    Directory.CreateDirectory(bin);
    const string program = "workbench-unix-path-fixture";
    const string marker = "UNIX_EXECUTABLE_FIXTURE_OK";
    var executable = Path.Combine(bin, program);
    // The cwd is written to a file instead of the terminal: a long macOS temp path would wrap in the
    // PTY, and $PWD may be the physical path (/private/var) while the launch used the logical one.
    var reportPath = Path.Combine(cwd, "fixture-cwd.txt");
    await File.WriteAllTextAsync(executable,
        "#!/bin/sh\nprintf '%s\\n' '" + marker + "'\nprintf '%s' \"$PWD\" > '" + reportPath.Replace("'", "'\\''") + "'\nexit 23\n",
        new UTF8Encoding(false));
    File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    var spec = new LaunchSpec
    {
        Name = "Unix executable fixture", ProjectId = "unix-executable-fixture", Executable = program,
        WorkingDirectory = cwd, Environment = new Dictionary<string, string> { ["PATH"] = bin }
    };

    async Task CheckLaunch(LaunchSpec launch, string message)
    {
        var session = await client.CreateAsync(launch);
        using var connection = await client.AttachAsync(session.Id);
        var recorder = new Recorder(connection.ReaderStream);
        try
        {
            await recorder.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check(recorder.Text.Contains(marker) && File.Exists(reportPath) && SamePath(File.ReadAllText(reportPath), cwd)
                && connection.WaitForExit(1000) && connection.ExitCode == 23, message);
        }
        finally { await recorder.StopAsync(); }
        connection.Dispose();
        if (File.Exists(reportPath)) File.Delete(reportPath);
        Check(await client.DeleteAsync(session.Id), message + " cleans up exited session");
    }

    await CheckLaunch(spec with { Id = "unix-custom-path" }, "Unix bare executable resolves launch PATH containing spaces and preserves cwd/output/exit");
    await CheckLaunch(spec with { Id = "unix-relative-path", Executable = "./unix bin with spaces/" + program }, "Unix ./ executable resolves against launch cwd containing spaces");
    await CheckLaunch(spec with { Id = "unix-relative-search-path", Environment = new Dictionary<string, string> { ["PATH"] = "./unix bin with spaces" } }, "Unix relative PATH entry resolves against launch cwd");
    await CheckLaunch(spec with { Id = "unix-absolute-path", Executable = executable }, "Unix absolute executable path containing spaces launches");

    var nonExecutable = Path.Combine(bin, "workbench-no-execute-fixture");
    await File.WriteAllTextAsync(nonExecutable, "#!/bin/sh\nprintf 'SHOULD_NOT_RUN\\n'\n", new UTF8Encoding(false));
    File.SetUnixFileMode(nonExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    await ExpectError(() => client.CreateAsync(spec with { Id = "unix-no-execute", Executable = Path.GetFileName(nonExecutable) }), "Unix non-executable PATH candidate reports host error before fork");
    await ExpectError(() => client.CreateAsync(spec with { Id = "unix-relative-no-execute", Executable = "./unix bin with spaces/workbench-no-execute-fixture" }), "Unix non-executable ./ candidate reports host error before fork");
    await ExpectError(() => client.CreateAsync(spec with { Id = "unix-relative-missing", Executable = "./unix bin with spaces/missing-executable" }), "Unix missing ./ executable reports host error before fork");
    Check(!(await client.ListAsync()).Any(s => s.Id is "unix-no-execute" or "unix-relative-no-execute" or "unix-relative-missing"), "Unix executable preflight failures leave no session metadata");
}

static async Task CheckProtocolAsync()
{
    var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    using var memory = new MemoryStream();
    using var writer = Wire.Writer(memory);
    await Wire.WriteAsync(writer, Message.Create("one", "output", new OutputFrame(17, bytes)), default);
    await Wire.WriteAsync(writer, Message.Create("two", "ok", "second line"), default);
    memory.Position = 0;
    using var reader = Wire.Reader(memory);
    var first = await Wire.ReadAsync(reader, default);
    var second = await Wire.ReadAsync(reader, default);
    Check(first!.Get<OutputFrame>().Data.SequenceEqual(bytes) && second!.Id == "two" && await Wire.ReadAsync(reader, default) is null, "JSON lines preserve arbitrary bytes and buffered multi-message framing");
    using var oversized = new MemoryStream(Encoding.UTF8.GetBytes(new string('x', Wire.MaxLineCharacters + 1) + "\n"));
    using var oversizedReader = Wire.Reader(oversized);
    try { await Wire.ReadAsync(oversizedReader, default); throw new Exception("Oversized protocol line accepted"); }
    catch (InvalidDataException) { Check(true, "oversized protocol lines are rejected before unbounded allocation"); }
    using var truncated = new MemoryStream(Encoding.UTF8.GetBytes("{\"id\":\"partial\"}"));
    using var truncatedReader = Wire.Reader(truncated);
    try { await Wire.ReadAsync(truncatedReader, default); throw new Exception("Truncated protocol line accepted"); }
    catch (EndOfStreamException) { Check(true, "incomplete protocol messages report EOF"); }
    // Unix pipes are unix domain sockets, so an oversized name has to be shortened before either
    // side connects; otherwise .NET throws deep inside NamedPipeServerStream.
    var longName = new string('n', 200);
    var fitted = Wire.FitPipeName(longName);
    Check(OperatingSystem.IsWindows()
            ? fitted == longName
            : fitted.Length <= 104 - Path.Combine(Path.GetTempPath(), "CoreFxPipe_").Length && fitted == Wire.FitPipeName(longName) && fitted != longName,
        "oversized pipe names are shortened deterministically for unix sockets");
}
static async Task<(int Code, string Output)> RunCliAsync(string cli, string[] args, Dictionary<string, string> environment, string? stdin, string? directory = null)
{
    var start = new ProcessStartInfo(cli) { WorkingDirectory = directory ?? "", RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var arg in args) start.ArgumentList.Add(arg);
    foreach (var (key, value) in environment) start.Environment[key] = value;
    using var process = Process.Start(start)!;
    if (stdin is not null) await process.StandardInput.WriteAsync(stdin);
    process.StandardInput.Close();
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
    return (process.ExitCode, await output + await error);
}
static async Task<string> ReadUntilAsync(SessionClient client, string id, string marker, int occurrences = 1)
{
    var text = "";
    for (var i = 0; i < 200; i++)
    {
        text = await client.ReadAsync(id, 500);
        if (Regex.Matches(text, Regex.Escape(marker)).Count >= occurrences) return text;
        await Task.Delay(50);
    }
    return text;
}
static Task Send(IPtyConnection connection, string text) => connection.WriterStream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r")).AsTask();
static async Task ExpectError(Func<Task> action, string message)
{
    try { await action(); }
    catch (SessionException) { Check(true, message); return; }
    throw new Exception("FAIL: expected host error: " + message);
}

sealed class Recorder
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly MemoryStream _bytes = new();
    private readonly object _gate = new();
    public byte[] Bytes { get { lock (_gate) return _bytes.ToArray(); } }
    public string Text => Encoding.UTF8.GetString(Bytes);
    public Task Completion { get; }
    public Recorder(Stream stream)
    {
        Completion = Task.Run(async () =>
        {
            var buffer = new byte[16384];
            try
            {
                int count;
                while ((count = await stream.ReadAsync(buffer, _cancel.Token)) > 0)
                    lock (_gate) _bytes.Write(buffer, 0, count);
            }
            catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        });
    }
    public async Task WaitContains(string text, int timeout = 20000)
    {
        var watch = Stopwatch.StartNew();
        while (!Text.Contains(text))
        {
            if (Completion.IsCompleted) { await Completion; throw new Exception("Output ended before " + text + "\n" + Text); }
            if (watch.ElapsedMilliseconds > timeout) throw new TimeoutException("Missing " + text + "\n" + Text[^Math.Min(Text.Length, 2000)..]);
            await Task.Delay(20);
        }
    }
    public async Task WaitLength(int length)
    {
        var watch = Stopwatch.StartNew();
        while (Bytes.Length < length)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException("Raw replay did not reach expected byte length");
            await Task.Delay(10);
        }
    }
    public async Task StopAsync() { _cancel.Cancel(); await Completion; }
}
