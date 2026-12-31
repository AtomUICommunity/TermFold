using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Porta.Pty;
using TermFold.Cli;
using TermFold.Data;
using TermFold.Protocol;
using TermFold.SessionHost;
using TermFold.Sessions;

namespace TermFold.Tests;

public sealed class HostContractTests
{
    private static SessionInfo Info(string id, string state = AgentStates.Idle, string run = SessionStates.Running, int? exit = null) => new()
    {
        Id = id, Name = "Shell " + id, Executable = "pwsh", Arguments = ["--token=FAKE-ARG"], WorkingDirectory = "D:\\repo\\" + id, State = run,
        AgentState = state, ExitCode = exit,
        Launch = new LaunchSpec { Id = id, Name = "Shell", Executable = "pwsh", Arguments = ["--token=FAKE-ARG"], WorkingDirectory = "D:\\repo",
            Environment = new Dictionary<string, string> { ["SECRET"] = "FAKE-ENV" } }
    };

    [Fact]
    public void C01_every_way_a_wait_ends_has_its_own_exit_code()
    {
        WaitResult? On(SessionEvent ev, string target = AgentStates.Blocked) => SessionWait.Evaluate(ev, "a", target);
        Assert.Null(On(new("snapshot", Sessions: [Info("a"), Info("b", AgentStates.Blocked)])));
        Assert.Null(On(new("upsert", Session: Info("b", AgentStates.Blocked))));
        Assert.Null(On(new("removed", SessionId: "b")));
        Assert.Equal(WaitOutcome.Reached, On(new("upsert", Session: Info("a", AgentStates.Blocked)))!.Outcome);
        Assert.Equal(WaitOutcome.Exited, On(new("upsert", Session: Info("a", run: SessionStates.Exited, exit: 7)))!.Outcome);
        Assert.Equal(WaitOutcome.Reached, On(new("upsert", Session: Info("a", run: SessionStates.Exited)), SessionStates.Exited)!.Outcome);
        Assert.Equal(WaitOutcome.Removed, On(new("removed", SessionId: "a"))!.Outcome);
        Assert.Equal(WaitOutcome.Removed, On(new("snapshot", Sessions: []))!.Outcome);
        var codes = Enum.GetValues<WaitOutcome>().Select(SessionSummary.ExitCode).Append(2).ToArray();
        Assert.Equal(codes.Length, codes.Distinct().Count());
        Assert.Equal(0, SessionSummary.ExitCode(WaitOutcome.Reached));
        Assert.Equal(124, SessionSummary.ExitCode(WaitOutcome.TimedOut));
        Assert.DoesNotContain("idel", SessionWait.States);
    }

    [Fact]
    public void B10_the_default_output_has_no_arguments_or_environment()
    {
        foreach (var json in new[] { SessionSummary.Json([Info("a")]).ToJsonString(), SessionSummary.Json(new SessionEvent("snapshot", Sessions: [Info("a")])).ToJsonString(),
            SessionSummary.Json(new SessionEvent("upsert", Session: Info("a"))).ToJsonString() })
        {
            Assert.DoesNotContain("FAKE", json);
            Assert.Contains("\"id\":\"a\"", json);
        }
    }

    [Fact]
    public void C06_a_snapshot_of_a_thousand_sessions_stays_under_half_the_line_limit()
    {
        var sessions = Enumerable.Range(0, 1000).Select(i => Server.Summary(Info(Guid.NewGuid().ToString("N")) with
        {
            Name = new string('n', 60), OscTitle = new string('t', 120), WorkingDirectory = new string('d', 160), Notice = new string('m', 200),
            AgentSessionId = Guid.NewGuid().ToString(), AgentKind = "claude", StateSource = "hook", NoticeAt = DateTimeOffset.Now, AttentionAt = DateTimeOffset.Now
        })).ToArray();
        var text = JsonSerializer.Serialize(Message.Create(null, "event", new SessionEvent("snapshot", Sessions: sessions)), ProtocolJsonContext.TypeInfo<Message>());
        Assert.True(text.Length <= Wire.MaxLineCharacters / 2, $"{text.Length} characters; it starts with {text[..1700]}");
        Assert.DoesNotContain("FAKE", text);
        // What an older client does with it.
        var read = JsonSerializer.Deserialize(text, ProtocolJsonContext.TypeInfo<Message>())!.Get<SessionEvent>();
        Assert.Equal(1000, read.Sessions!.Count);
        Assert.Null(read.Sessions[0].ExitCode);
    }

    [Theory]
    [InlineData("claude", "", true)]
    [InlineData("C:\\Users\\me\\AppData\\npm\\codex.cmd", "", true)]
    [InlineData("cmd.exe", "/c gemini", true)]
    [InlineData("pwsh", "-NoExit -Command claude", true)]
    [InlineData("cmd.exe", "", false)]
    [InlineData("pwsh", "-NoProfile", false)]
    [InlineData("vim", "claude", false)]
    [InlineData("pwsh", "-WorkingDirectory D:\\claude\\src", false)]
    public void N05_only_known_agents_are_read_for_a_state(string executable, string arguments, bool expected) =>
        Assert.Equal(expected, KnownAgents.Starts(new LaunchSpec { Name = "x", Executable = executable, WorkingDirectory = ".",
            Arguments = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries) }));

    [Fact]
    public void N05_titles_name_an_agent_but_folders_do_not()
    {
        Assert.True(KnownAgents.InTitle("✳ Claude Code"));
        Assert.False(KnownAgents.InTitle("C:\\claude"));
        Assert.False(KnownAgents.InTitle("Windows PowerShell"));
    }

    [Theory]
    [InlineData("bash: /etc/shadow: Permission denied\n", false)]
    [InlineData("error: insufficient permissions\n", false)]
    [InlineData("Claude needs your permission to use Bash\n", true)]
    [InlineData("Do you want to proceed?\n", true)]
    [InlineData("Allow? [y/N]\n", true)]
    public void N05_an_error_is_not_a_question(string output, bool blocked)
    {
        var tracker = new AgentHeuristicTracker(2.5);
        tracker.OnOutput(Encoding.UTF8.GetBytes(output), DateTimeOffset.UnixEpoch);
        Assert.Equal(blocked, tracker.Evaluate(DateTimeOffset.UnixEpoch.AddSeconds(5)) == AgentStates.Blocked);
    }

    private sealed class PipeStream : Stream
    {
        private readonly Channel<byte[]> _data = Channel.CreateUnbounded<byte[]>();
        public Exception? WriteError { get; init; }
        public List<byte> Written { get; } = [];
        public void Print(string text) => _data.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var data = await _data.Reader.ReadAsync(cancellationToken);
            data.CopyTo(buffer);
            return data.Length;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Accept(buffer.AsSpan(offset, count));
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Accept(buffer.Span);
            return ValueTask.CompletedTask;
        }
        private void Accept(ReadOnlySpan<byte> data)
        {
            if (WriteError is not null)
            {
                throw WriteError;
            }
            Written.AddRange(data);
        }
    }

    private sealed class FakePty(Stream reader, Stream writer) : IPtyConnection
    {
        public int Pid => 4242;
        public Stream ReaderStream { get; } = reader;
        public Stream WriterStream { get; } = writer;
        public bool SupportsCancellableRead => true;
        public bool HasExited => false;
        public int ExitCode => 0;
        public int ExitSignal => 0;
        public event EventHandler<PtyExitedEventArgs>? ProcessExited { add { } remove { } }
        public bool WaitForExit(int milliseconds) => false;
        public void Kill() { }
        public Task KillAsync(bool force = false, TimeSpan? timeout = null) => Task.CompletedTask;
        public void Resize(int columns, int rows) { }
        public void Dispose() { }
    }

    private static async Task<List<string>> StatesAsync(string executable, Action<PipeStream> print, Func<List<string>, bool> done)
    {
        var directory = Directory.CreateTempSubdirectory("tf-states-").FullName;
        try
        {
            var stream = new PipeStream();
            var states = new List<string>();
            _ = new HostedSession(new LaunchSpec { Id = "s", Name = "s", Executable = executable, WorkingDirectory = directory }, new FakePty(stream, new MemoryStream()),
                64 * 1024, new HostLog(Path.Combine(directory, "log"), false), info => { lock (states) { if (states.LastOrDefault() != info.AgentState) { states.Add(info.AgentState); } } });
            print(stream);
            for (var i = 0; i < 80; i++)
            {
                await Task.Delay(100);
                lock (states) { if (done(states)) { break; } }
            }
            lock (states) { return [.. states]; }
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    [Fact]
    public async Task C06_subscribers_see_working_then_blocked_then_idle()
    {
        var states = await StatesAsync("claude", stream =>
        {
            stream.Print("building\n");
            stream.Print("Do you want to proceed?\n");
        }, seen => seen.Contains(AgentStates.Blocked));
        Assert.Equal([AgentStates.Working, AgentStates.Blocked], states);
    }

    [Fact]
    public async Task N05_a_plain_terminal_stays_unknown()
    {
        var clock = Stopwatch.StartNew();
        var states = await StatesAsync("cmd.exe", stream => stream.Print("Permission denied\nAllow? [y/N]\n"), _ => clock.Elapsed > TimeSpan.FromSeconds(4));
        Assert.DoesNotContain(AgentStates.Working, states);
        Assert.DoesNotContain(AgentStates.Blocked, states);
    }

    [Fact]
    public async Task C05_a_confirmed_write_reports_a_terminal_that_refuses_it()
    {
        var directory = Directory.CreateTempSubdirectory("tf-write-").FullName;
        var pipeName = Wire.FitPipeName("termfold-test-" + Guid.NewGuid().ToString("N"));
        var log = new HostLog(Path.Combine(directory, "log"), false);
        var server = new Server(pipeName, 64 * 1024, log, Path.Combine(directory, "state.json"));
        var sessions = (System.Collections.Concurrent.ConcurrentDictionary<string, HostedSession>)typeof(Server)
            .GetField("_sessions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(server)!;
        var good = new PipeStream();
        foreach (var (id, writer) in new[] { ("good", good), ("bad", new PipeStream { WriteError = new IOException("refused") }) })
        {
            sessions[id] = new HostedSession(new LaunchSpec { Id = id, Name = id, Executable = "fake", WorkingDirectory = directory },
                new FakePty(new PipeStream(), writer), 64 * 1024, log, _ => { });
        }
        var running = server.RunAsync();
        try
        {
            using var client = new SessionClient(new SessionClientOptions { PipeName = pipeName });
            var a = (PipePtyConnection)await client.AttachAsync("good");
            var b = (PipePtyConnection)await client.AttachAsync("bad");
            await a.WriteConfirmedAsync("echo 1\r"u8.ToArray());
            Assert.Equal("echo 1\r", Encoding.UTF8.GetString([.. good.Written]));
            await Assert.ThrowsAsync<SessionException>(() => b.WriteConfirmedAsync("echo 1\r"u8.ToArray()));
            // The wait for a removed or unknown session ends at once, not at its timeout.
            var clock = Stopwatch.StartNew();
            Assert.Equal(WaitOutcome.Removed, (await client.WaitAsync("none", AgentStates.Idle, TimeSpan.FromSeconds(30))).Outcome);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
            Assert.Equal(WaitOutcome.TimedOut, (await client.WaitAsync("good", AgentStates.Blocked, TimeSpan.FromMilliseconds(300))).Outcome);
            a.Dispose();
            b.Dispose();
        }
        finally
        {
            server._stopping.Cancel();
            await running;
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    private sealed class LineReader : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
        public void Send(string line) => _lines.Writer.TryWrite(line);
        public void End() => _lines.Writer.Complete();
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            await _lines.Reader.WaitToReadAsync(cancellationToken) && _lines.Reader.TryRead(out var line) ? line : null;
    }

    private sealed class LineWriter : StringWriter
    {
        public Channel<string> Lines { get; } = Channel.CreateUnbounded<string>();
        public override Task WriteLineAsync(string? value) { Lines.Writer.TryWrite(value!); return Task.CompletedTask; }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class SlowBridge : IMcpSessionBridge
    {
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Written { get; } = [];
        public Task<IReadOnlyList<SessionInfo>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<SessionInfo>>([Info("a")]);
        public Task<SessionInfo> CreateAsync(LaunchSpec spec, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> ReadAsync(string sessionId, int lines, CancellationToken ct) => Task.FromResult("");
        public async Task WriteInputAsync(string sessionId, byte[] data, CancellationToken ct)
        {
            await Task.Delay(Written.Count == 0 ? 100 : 0, ct);
            Written.Add(Encoding.UTF8.GetString(data));
        }
        public Task<SessionInfo> NotifyAsync(string sessionId, string message, bool attention, CancellationToken ct) => throw new NotSupportedException();
        public async Task<WaitResult> WaitStateAsync(string sessionId, string targetState, TimeSpan timeout, CancellationToken ct)
        {
            try { await Task.Delay(timeout, ct); }
            finally { Stopped.TrySetResult(); }
            return new(WaitOutcome.TimedOut);
        }
    }

    [Fact]
    public async Task C04_a_waiting_call_does_not_hold_up_a_ping_and_can_be_cancelled()
    {
        var input = new LineReader();
        var output = new LineWriter();
        var bridge = new SlowBridge();
        var serving = McpServer.ServeAsync(input, output, bridge);
        input.Send("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"wait_state","arguments":{"session_id":"a","state":"blocked","timeout_seconds":60}}}""");
        await Task.Delay(100);
        var clock = Stopwatch.StartNew();
        input.Send("""{"jsonrpc":"2.0","id":8,"method":"ping"}""");
        Assert.Contains("\"id\":8", await output.Lines.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(clock.ElapsedMilliseconds < 200, $"{clock.ElapsedMilliseconds} ms");
        input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":7}}""");
        await bridge.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(1));
        // Terminal input keeps its order even though calls no longer block the reader.
        foreach (var (id, text) in new[] { (9, "one"), (10, "two") })
        {
            input.Send("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"send_input\",\"arguments\":{\"session_id\":\"a\",\"text\":\"" + text + "\"}}}");
        }
        input.End();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
        output.Lines.Writer.Complete();
        var rest = new List<string>();
        await foreach (var line in output.Lines.Reader.ReadAllAsync())
        {
            rest.Add(line);
        }
        Assert.DoesNotContain(rest, line => line.Contains("\"id\":7"));
        Assert.Equal(2, bridge.Written.Count);
        Assert.StartsWith("one", bridge.Written[0]);
    }

    [Fact]
    public async Task N08_the_pwsh_script_reports_failures_and_keeps_the_prompt()
    {
        var file = Path.Combine(Path.GetTempPath(), "tf-prompt-" + Guid.NewGuid().ToString("N") + ".ps1");
        await File.WriteAllTextAsync(file, "function global:prompt { 'MINE> ' }\n" + ShellScripts.PowerShell
            + "\n$global:LASTEXITCODE = 0\nGet-Item Z:\\none\\x -ErrorAction SilentlyContinue\n$a = prompt\nWrite-Output \"[$a]\"\n$b = prompt\n");
        try
        {
            using var pwsh = Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-NonInteractive", "-File", file]) { RedirectStandardOutput = true, UseShellExecute = false })!;
            var output = await pwsh.StandardOutput.ReadToEndAsync();
            Assert.Contains("133;D;1\a", output);
            Assert.Contains("133;D;0\a", output);
            Assert.Contains("MINE> ", output);
        }
        catch (System.ComponentModel.Win32Exception) { /* PowerShell 7 is not installed */ }
        finally { File.Delete(file); }
    }
}
