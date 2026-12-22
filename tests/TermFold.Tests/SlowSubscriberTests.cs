using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using Porta.Pty;
using TermFold.Protocol;
using TermFold.SessionHost;

namespace TermFold.Tests;

public sealed class SlowSubscriberTests
{
    /// <summary>Prints as fast as it is read once started, then stays open like an idle shell.</summary>
    private sealed class FloodStream(int chunks, Task start) : Stream
    {
        private int _left = chunks;
        public TaskCompletionSource Drained { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await start;
            if (_left-- > 0) { buffer.Span[..64].Fill((byte)'x'); return 64; }
            Drained.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FloodPty(Stream reader) : IPtyConnection
    {
        public int Pid => 4242;
        public Stream ReaderStream { get; } = reader;
        public Stream WriterStream { get; } = new MemoryStream();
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

    [Fact]
    public async Task A_dropped_subscriber_sees_its_pipe_close_so_it_can_reconnect()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var pipeName = Wire.FitPipeName("termfold-test-" + Guid.NewGuid().ToString("N"));
        var directory = Directory.CreateTempSubdirectory("termfold-test-").FullName;
        var log = new HostLog(Path.Combine(directory, "host.log"), enabled: false);
        var server = new Server(pipeName, 1024 * 1024, log, Path.Combine(directory, "state.json"));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flood = new FloodStream(20_000, start.Task);
        var session = new HostedSession(new LaunchSpec { Id = "s1", Name = "s1", Executable = "fake", WorkingDirectory = directory },
            new FloodPty(flood), 1024 * 1024, log, _ => { });
        ((ConcurrentDictionary<string, HostedSession>)typeof(Server).GetField("_sessions", hidden)!.GetValue(server)!)["s1"] = session;
        var stopping = (CancellationTokenSource)typeof(Server).GetField("_stopping", hidden)!.GetValue(server)!;
        var running = server.RunAsync();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(limit.Token);
            using var reader = Wire.Reader(pipe);
            await Wire.WriteAsync(Wire.Writer(pipe), Message.Create("a", "attach", new SessionId("s1")), limit.Token);
            Assert.Equal("ok", (await Wire.ReadAsync(reader, limit.Token))!.Action);

            // Nothing is read while the program prints far more than the pipe and the queue hold.
            start.SetResult();
            await flood.Drained.Task.WaitAsync(limit.Token);

            var closed = false;
            try { while (await Wire.ReadAsync(reader, limit.Token) is not null) { } closed = true; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { closed = true; } // cut inside a frame
            catch (OperationCanceledException) { }
            Assert.True(closed, "The host dropped the subscriber but left its pipe open.");
        }
        finally
        {
            stopping.Cancel();
            await running;
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }
}
