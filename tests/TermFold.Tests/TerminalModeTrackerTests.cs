using System.Text;
using System.Threading.Channels;
using Porta.Pty;
using TermFold.Protocol;
using TermFold.SessionHost;
using XT = global::XTerm;

namespace TermFold.Tests;

public sealed class TerminalModeTrackerTests
{
    private static string Preamble(params string[] chunks)
    {
        var tracker = new TerminalModeTracker();
        foreach (var chunk in chunks)
            tracker.Feed(Encoding.UTF8.GetBytes(chunk));
        return Encoding.ASCII.GetString(tracker.BuildPreamble());
    }

    [Fact]
    public void Empty_when_no_modes_enabled_or_all_restored()
    {
        Assert.Equal("", Preamble("hello world\r\n"));
        Assert.Equal("", Preamble("\u001b[?1049h\u001b[?1000h\u001b[?2004h\u001b[?2004l\u001b[?1000l\u001b[?1049l"));
    }

    [Fact]
    public void Tracks_alternate_screen_and_input_modes_across_split_chunks()
    {
        var seq = "\u001b[?1049;2004;1000;1006;9001h\u001b[?25l\u001b[?1007l\u001b[>5u\u001b[>4;2m";
        var tracker = new TerminalModeTracker();
        var bytes = Encoding.ASCII.GetBytes(seq);
        // Feed 1 byte at a time to exercise every streaming state transition.
        for (var i = 0; i < bytes.Length; i++)
            tracker.Feed(bytes.AsSpan(i, 1));

        var preamble = Encoding.ASCII.GetString(tracker.BuildPreamble());
        Assert.StartsWith("\u001b[?1049h", preamble);
        Assert.Contains("\u001b[?25l", preamble);
        Assert.Contains("\u001b[?1000h", preamble);
        Assert.Contains("\u001b[?1006h", preamble);
        Assert.Contains("\u001b[?1007l", preamble);
        Assert.Contains("\u001b[?2004h", preamble);
        Assert.Contains("\u001b[?9001h", preamble);
        Assert.Contains("\u001b[>4;2m", preamble);
        Assert.Contains("\u001b[>5u", preamble);
    }

    [Fact]
    public void Full_reset_clears_tracked_modes_and_osc_payloads_are_ignored()
    {
        // OSC title containing literal "[?1049h" must not be misparsed as CSI.
        Assert.Equal("", Preamble("\u001b]0;[?1049h\u0007"));
        Assert.Equal("", Preamble("\u001b[?1049h\u001b[?1000h\u001bc"));
    }

    [Fact]
    public void Announcement_mode_survives_trimmed_replay_until_disabled_or_reset()
    {
        const string enable = "\u001b[?5522h";
        var terminal = new XT.Terminal(new XT.Options.TerminalOptions());
        terminal.Write(Preamble("\u001b[?2004;55", "22h"));
        Assert.True(terminal.PasteNotificationMode);
        Assert.True(terminal.BracketedPasteMode);
        Assert.Empty(Preamble(enable, "\u001b[?5522l"));
        Assert.Empty(Preamble(enable, "\u001bc"));
    }

    [Fact]
    public void Kitty_stack_is_scoped_per_screen_buffer()
    {
        // Push Kitty flag 1 on main screen, switch to alt screen, push 5, leave alt screen: main keeps 1.
        Assert.Equal("\u001b[>1u", Preamble("\u001b[>1u\u001b[?1049h\u001b[>5u\u001b[?1049l"));
        // Stay on alt screen: preamble enters alt screen first, then pushes 5.
        Assert.Equal("\u001b[?1049h\u001b[>5u", Preamble("\u001b[>1u\u001b[?1049h\u001b[>5u"));
    }

    [Fact]
    public async Task Trimmed_replay_restores_alternate_screen_so_agent_exit_leaves_clean_screen()
    {
        using var pty = new ScriptedPty();
        var session = new HostedSession(Launch(), pty, replayLimit: 256, new HostLog("test", enabled: false), _ => { });
        try
        {
            // Agent enters alternate screen, then emits enough TUI redraws to evict ?1049h from the 256-byte replay.
            pty.Emit("\u001b[?1049h\u001b[?1000h\u001b[?1006h\u001b[?2004h\u001b[?9001h");
            for (var i = 0; i < 10; i++)
                pty.Emit($"\u001b[H\u001b[2JFrame {i} " + new string('x', 40) + "\r\n");
            pty.Emit("\u001b[1;50H/diff to close\u001b[24;1Hctrl+c again to exit");
            await WaitUntilAsync(() => session.SnapshotOutput(int.MaxValue).Offset > 500);

            // Simulate switching back to the tab: a fresh TerminalView attaches and replays.
            var (attach, sub) = session.Attach();
            var terminal = new XT.Terminal(new XT.Options.TerminalOptions { Cols = 80, Rows = 24 });

            await DrainReplayIntoAsync(sub, attach.ReplayEnd, terminal);

            // Replayed TUI landed in the alternate buffer, not the normal buffer.
            Assert.True(terminal.IsAlternateBufferActive);
            Assert.Contains("/diff to close", ReadVisibleScreen(terminal));

            // Now the agent exits on double Ctrl+C and PowerShell prints its prompt.
            pty.Emit("\u001b[<u\u001b[?1049l\u001b[>4m\u001b7\u001b[r\u001b8\r\nResume this session with:\r\nclaude --resume abc\r\nPS> ");
            await DrainUntilContainsAsync(sub, terminal, "PS>");

            Assert.False(terminal.IsAlternateBufferActive);
            var screen = ReadVisibleScreen(terminal);
            Assert.Contains("Resume this session with:", screen);
            Assert.Contains("PS>", screen);
            Assert.DoesNotContain("/diff to close", screen);
            Assert.DoesNotContain("ctrl+c again to exit", screen);

            session.Detach(sub);
        }
        finally
        {
            await session.ReleaseAsync();
        }
    }

    [Fact]
    public async Task Trimmed_replay_with_exit_still_in_buffer_also_ends_on_clean_normal_screen()
    {
        using var pty = new ScriptedPty();
        var session = new HostedSession(Launch(), pty, replayLimit: 256, new HostLog("test", enabled: false), _ => { });
        try
        {
            pty.Emit("\u001b[?1049h");
            for (var i = 0; i < 8; i++)
                pty.Emit("\u001b[H" + new string('A', 40) + "\r\n");
            pty.Emit("\u001b[1;50H/diff to close");
            // Agent exits before the user switches back to this tab.
            pty.Emit("\u001b[?1049l\r\nResume this session with:\r\nPS> ");
            await WaitUntilAsync(() =>
                Encoding.UTF8.GetString(session.SnapshotOutput(int.MaxValue).Data).Contains("PS> ", StringComparison.Ordinal));

            var (attach, sub) = session.Attach();
            var terminal = new XT.Terminal(new XT.Options.TerminalOptions { Cols = 80, Rows = 24 });
            await DrainReplayIntoAsync(sub, attach.ReplayEnd, terminal);

            Assert.False(terminal.IsAlternateBufferActive);
            var screen = ReadVisibleScreen(terminal);
            Assert.Contains("Resume this session with:", screen);
            Assert.DoesNotContain("/diff to close", screen);

            session.Detach(sub);
        }
        finally
        {
            await session.ReleaseAsync();
        }
    }

    [Fact]
    public async Task Untrimmed_replay_does_not_inject_preamble()
    {
        using var pty = new ScriptedPty();
        var session = new HostedSession(Launch(), pty, replayLimit: 4096, new HostLog("test", enabled: false), _ => { });
        try
        {
            pty.Emit("\u001b[?1049hhello");
            await WaitUntilAsync(() => session.SnapshotOutput(int.MaxValue).Offset >= 13);

            var (attach, sub) = session.Attach();
            Assert.Equal(0, attach.ReplayStart);
            session.Detach(sub);
        }
        finally
        {
            await session.ReleaseAsync();
        }
    }

    private static LaunchSpec Launch() => new()
    {
        Id = "session-mode", Name = "Shell", Executable = "pwsh", WorkingDirectory = ".",
        Arguments = [], Columns = 80, Rows = 24
    };

    private static async Task DrainReplayIntoAsync(Subscription sub, long replayEnd, XT.Terminal terminal)
    {
        long offset = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (offset < replayEnd)
        {
            var msg = await sub.Reader.ReadAsync(cts.Token);
            if (msg.Action != "output") continue;
            var frame = msg.Get<OutputFrame>();
            terminal.Write(Encoding.UTF8.GetString(frame.Data));
            offset = frame.Offset + frame.Data.Length;
        }
    }

    private static async Task DrainUntilContainsAsync(Subscription sub, XT.Terminal terminal, string expected)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ReadVisibleScreen(terminal).Contains(expected, StringComparison.Ordinal))
        {
            var msg = await sub.Reader.ReadAsync(cts.Token);
            if (msg.Action != "output") continue;
            var frame = msg.Get<OutputFrame>();
            terminal.Write(Encoding.UTF8.GetString(frame.Data));
        }
    }

    private static string ReadVisibleScreen(XT.Terminal terminal)
    {
        var sb = new StringBuilder();
        var buffer = terminal.Buffer;
        for (var y = 0; y < terminal.Rows; y++)
        {
            var line = buffer.Lines[buffer.YBase + y];
            if (line is not null) sb.AppendLine(line.TranslateToString(trimRight: true));
        }
        return sb.ToString();
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(10);
        }
    }

    private sealed class ScriptedPty : IPtyConnection
    {
        private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
        private readonly ScriptedReadStream _reader;
        private readonly MemoryStream _writer = new();
        private int _released;

        public ScriptedPty(int pid = 4243) { Pid = pid; _reader = new ScriptedReadStream(_output.Reader); }
        public int Pid { get; }
        public Stream ReaderStream => _reader;
        public Stream WriterStream => _writer;
        public bool SupportsCancellableRead => true;
        public bool HasExited => Volatile.Read(ref _released) != 0;
        public int ExitCode => 0;
        public int ExitSignal => 0;
        public event EventHandler<PtyExitedEventArgs>? ProcessExited;

        public void Emit(string text) => _output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
        public bool WaitForExit(int milliseconds) => HasExited;
        public void Kill() => Release();
        public Task KillAsync(bool force = false, TimeSpan? timeout = null) { Release(); return Task.CompletedTask; }
        public void Resize(int columns, int rows) { }
        public void Dispose() => Release();

        private void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _output.Writer.TryComplete();
            ProcessExited?.Invoke(this, null!);
        }
    }

    private sealed class ScriptedReadStream(ChannelReader<byte[]> reader) : Stream
    {
        private byte[]? _current;
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_current is null || _pos >= _current.Length)
            {
                if (!await reader.WaitToReadAsync(cancellationToken)) return 0;
                if (reader.TryRead(out var next) && next.Length > 0) { _current = next; _pos = 0; }
            }
            var n = Math.Min(buffer.Length, _current.Length - _pos);
            _current.AsSpan(_pos, n).CopyTo(buffer.Span);
            _pos += n;
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
