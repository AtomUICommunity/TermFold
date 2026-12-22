using System.Runtime.CompilerServices;
using System.Text;
using Porta.Pty;
using TermFold.Data;
using TermFold.Desktop;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

public sealed class HostedSessionWriteTests
{
    private sealed class FakePty : IPtyConnection
    {
        private readonly TaskCompletionSource<int> _readRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly MemoryStream _input = new();
        private readonly HangingStream _reader;
        private int _released;
        public FakePty(int pid = 4242) { Pid = pid; _reader = new HangingStream(_readRelease.Task); }
        public int Pid { get; }
        public Stream ReaderStream => _reader;
        public Stream WriterStream => _input;
        public bool SupportsCancellableRead => true;
        public bool HasExited => Volatile.Read(ref _released) != 0;
        public int ExitCode => 0;
        public int ExitSignal => 0;
        public event EventHandler<PtyExitedEventArgs>? ProcessExited;
        public bool WaitForExit(int milliseconds) => HasExited;
        public void Kill() => Release();
        public Task KillAsync(bool force = false, TimeSpan? timeout = null) { Release(); return Task.CompletedTask; }
        public void Resize(int columns, int rows) { }
        public void Dispose() => Release();
        public string Input => Encoding.UTF8.GetString(_input.ToArray());
        private void Release()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _readRelease.TrySetResult(0);
            ProcessExited?.Invoke(this, null!);
        }
    }

    private sealed class HangingStream(Task<int> release) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(release);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => release;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static LaunchSpec Launch() => new()
    {
        Id = "session-write", Name = "Shell", Executable = "bash", WorkingDirectory = ".",
        Arguments = [], Columns = 80, Rows = 24
    };

    [Fact]
    public async Task Write_after_attach_reaches_pty_without_already_attached()
    {
        var pty = new FakePty();
        var session = new HostedSession(Launch(), pty, 1024, new HostLog("test", enabled: false), _ => { });
        try
        {
            var (_, subscription) = session.Attach();
            var data = Encoding.UTF8.GetBytes("echo ok\r");
            await session.WriteAsync(data, default);
            Assert.Equal("echo ok\r", pty.Input);
            session.Detach(subscription);
        }
        finally
        {
            await session.ReleaseAsync();
        }
    }

    [Fact]
    public void WriteInputRequest_round_trips_through_protocol_json()
    {
        var request = new WriteInputRequest("s1", [1, 2, 3, 255]);
        var message = Message.Create("req", "write", request);
        var decoded = message.Get<WriteInputRequest>();
        Assert.Equal("s1", decoded.Id);
        Assert.Equal([1, 2, 3, 255], decoded.Data);
    }

    [Fact]
    public void ExpandCommandTemplate_uses_git_branch_without_status_label()
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var status = new GitStatusResult(true, "feat/a", false, [], 0, false, false, null);
        typeof(MainWindow).GetField("_gitStatus", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(window, status);
        Assert.Equal("git push origin feat/a", window.ExpandCommandTemplate("git push origin {branch}", null, null));
    }
}
