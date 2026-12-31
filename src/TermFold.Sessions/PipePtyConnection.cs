using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Porta.Pty;
using TermFold.Protocol;

namespace TermFold.Sessions;

internal sealed record AttachmentTransport(NamedPipeClientStream Pipe, StreamReader Reader, StreamWriter Writer, AttachResult Attach);

/// <summary>Disposing detaches only. Kill/Stop are explicit management actions. One instance is one attachment.</summary>
public sealed class PipePtyConnection : IPtyConnection
{
    private NamedPipeClientStream _pipe;
    private StreamReader _reader;
    private StreamWriter _writer;
    private readonly SemaphoreSlim _writeGate = new(1);
    private readonly CancellationTokenSource _closed = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message>> _pending = new();
    private readonly Channel<byte[]> _output = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2048)
    { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly TaskCompletionSource<ExitFrame> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeSpan _requestTimeout;
    private long _expectedOffset;
    private long _deliveredBytes;
    private long _replayFinishedAt;
    private readonly Func<CancellationToken, Task<AttachmentTransport>> _reconnect;
    private readonly DateTimeOffset _createdAt;
    private int _reconnectCount;
    public int ReconnectCount => Volatile.Read(ref _reconnectCount);
    private int _disposed;
    private readonly object _resizeGate = new();
    private (int Columns, int Rows)? _pendingResize;
    private bool _resizeRunning;
    private readonly Task _receive;
    public string SessionId { get; }
    public long ReplayStart { get; }
    public long ReplayEnd { get; }
    /// <summary>Position in the session's output up to which it has been received: unchanged means nothing was printed.</summary>
    public long ReceivedOffset => Volatile.Read(ref _expectedOffset);
    public Exception? ConnectionError { get; private set; }
    public int Pid { get; }
    public bool SupportsCancellableRead => true;
    public Stream ReaderStream { get; }
    public Stream WriterStream { get; }
    public bool HasExited => _exit.Task.IsCompletedSuccessfully;
    public int ExitCode => HasExited ? _exit.Task.Result.ExitCode : throw new InvalidOperationException("Session has not exited");
    public int ExitSignal => HasExited ? _exit.Task.Result.ExitSignal : 0;
    public event EventHandler<PtyExitedEventArgs>? ProcessExited;

    internal PipePtyConnection(AttachmentTransport transport, TimeSpan timeout, Func<CancellationToken, Task<AttachmentTransport>> reconnect)
    {
        var attach = transport.Attach;
        _pipe = transport.Pipe; _reader = transport.Reader; _writer = transport.Writer; _requestTimeout = timeout;
        _reconnect = reconnect; _createdAt = attach.Session.CreatedAt;
        SessionId = attach.Session.Id; Pid = attach.Session.Pid;
        ReplayStart = attach.ReplayStart; ReplayEnd = attach.ReplayEnd; _expectedOffset = ReplayStart;
        ReaderStream = new ChannelReadStream(_output.Reader, this);
        WriterStream = new InputStream(this);
        _receive = Task.Run(ReceiveAsync);
    }

    // Porta.Pty 2.2.4 exposes the event type but its constructors are internal. UnsafeAccessor invokes
    // that exact constructor without reflection or uninitialized objects, and preserves exit signal too.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern PtyExitedEventArgs CreateExitedArgs(int exitCode, int exitSignal);

    private async Task ReceiveAsync()
    {
        Exception? failure = null;
        try
        {
            while (!_closed.IsCancellationRequested)
            {
                try
                {
                    while (await Wire.ReadAsync(_reader, _closed.Token).ConfigureAwait(false) is { } message)
                    {
                        if (message.Id is { } id)
                        {
                            if (_pending.TryRemove(id, out var completion)) completion.TrySetResult(message);
                            continue;
                        }
                        switch (message.Action)
                        {
                            case "output":
                                var frame = message.Get<OutputFrame>();
                                if (frame.Offset > _expectedOffset) throw new InvalidDataException($"Replay gap: expected {_expectedOffset}, oldest available {frame.Offset}");
                                var skip = _expectedOffset - frame.Offset;
                                if (skip >= frame.Data.Length) break;
                                var data = skip == 0 ? frame.Data : frame.Data.AsSpan((int)skip).ToArray();
                                // Backpressure stays local. Host drain remains bounded and may detach us;
                                // reconnect then resumes after the last byte accepted by this queue.
                                await _output.Writer.WriteAsync(data, _closed.Token).ConfigureAwait(false);
                                _expectedOffset += data.Length;
                                break;
                            case "exit":
                                var exit = message.Get<ExitFrame>();
                                _output.Writer.TryComplete();
                                if (_exit.TrySetResult(exit)) ProcessExited?.Invoke(this, CreateExitedArgs(exit.ExitCode, exit.ExitSignal));
                                break;
                            default: throw new InvalidDataException($"Unexpected event '{message.Action}'");
                        }
                    }
                    if (HasExited) return;
                    throw new EndOfStreamException("Session host disconnected");
                }
                catch (IOException ex) when (!_closed.IsCancellationRequested)
                {
                    // Commands have unknown acknowledgement status after loss: never replay input/stop.
                    FailPending(ex);
                    _pipe.Dispose();
                    await ReconnectAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            ConnectionError = failure;
            _output.Writer.TryComplete(failure);
            FailPending(failure ?? new ObjectDisposedException(nameof(PipePtyConnection)));
            _pipe.Dispose();
        }
    }

    private void FailPending(Exception error)
    {
        foreach (var (id, completion) in _pending)
            if (_pending.TryRemove(id, out _)) completion.TrySetException(error);
    }

    private async Task ReconnectAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        timeout.CancelAfter(_requestTimeout);
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            AttachmentTransport transport;
            try { transport = await _reconnect(timeout.Token).ConfigureAwait(false); }
            catch (IOException) { await Task.Delay(100, timeout.Token).ConfigureAwait(false); continue; }
            catch (OperationCanceledException) when (!_closed.IsCancellationRequested)
            {
                throw new TimeoutException("Terminal host did not accept a reconnect in time");
            }
            var attach = transport.Attach;
            if (attach.Session.Pid != Pid || attach.Session.CreatedAt != _createdAt || attach.Session.RestoredFromState
                || attach.ReplayStart > _expectedOffset || attach.ReplayEnd < _expectedOffset)
            {
                transport.Pipe.Dispose();
                throw new InvalidDataException($"Session changed or replay gap after disconnect (cursor {_expectedOffset}, available {attach.ReplayStart}..{attach.ReplayEnd}); restart or reopen this pane");
            }
            await _writeGate.WaitAsync(_closed.Token).ConfigureAwait(false);
            try
            {
                if (_closed.IsCancellationRequested) { transport.Pipe.Dispose(); _closed.Token.ThrowIfCancellationRequested(); }
                _reader.Dispose();
                try { _writer.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { }
                _pipe = transport.Pipe; _reader = transport.Reader; _writer = transport.Writer;
                Interlocked.Increment(ref _reconnectCount);
            }
            finally { _writeGate.Release(); }
            return;
        }
    }
    private async Task SendAsync(string action, object? payload, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        timeout.CancelAfter(_requestTimeout);
        await _writeGate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try { await Wire.WriteAsync(_writer, Message.Create(null, action, payload), timeout.Token).ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }

    private async Task RequestAsync(string action, object? payload, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        timeout.CancelAfter(_requestTimeout);
        var id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            await _writeGate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try { await Wire.WriteAsync(_writer, Message.Create(id, action, payload), timeout.Token).ConfigureAwait(false); }
            finally { _writeGate.Release(); }
            var reply = await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            SessionClient.CheckReply(reply, id);
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>
    /// Writes input and waits until the host has passed it to the terminal; throws when the terminal refused it.
    /// For pastes and commands. Single keys go through <see cref="WriterStream"/>, which does not wait.
    /// </summary>
    public Task WriteConfirmedAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
        ((InputStream)WriterStream).WriteConfirmedAsync(data, cancellationToken);

    public bool WaitForExit(int milliseconds)
    {
        if (milliseconds < -1) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        return _exit.Task.Wait(milliseconds);
    }
    /// <summary>
    /// Called by the terminal control on the UI thread during layout, so it must never wait for the host:
    /// a slow or reconnecting host would otherwise freeze the window for up to the request timeout.
    /// Sizes are coalesced and sent in the background; only the latest pending size is delivered.
    /// Resizing is best-effort (a final layout pass can arrive after the shell exits); use
    /// <see cref="ResizeAsync"/> to observe host errors.
    /// </summary>
    public void Resize(int cols, int rows)
    {
        if (Volatile.Read(ref _disposed) != 0 || HasExited) return;
        lock (_resizeGate)
        {
            _pendingResize = (cols, rows);
            if (_resizeRunning) return;
            _resizeRunning = true;
        }
        _ = Task.Run(FlushResizesAsync);
    }

    private async Task FlushResizesAsync()
    {
        while (true)
        {
            (int Columns, int Rows) size;
            lock (_resizeGate)
            {
                if (_pendingResize is not { } next || Volatile.Read(ref _disposed) != 0 || HasExited)
                {
                    _pendingResize = null;
                    _resizeRunning = false;
                    return;
                }
                size = next;
                _pendingResize = null;
            }
            try { await ResizeAsync(size.Columns, size.Rows).ConfigureAwait(false); }
            catch (Exception ex) when (ex is SessionException or IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException) { }
        }
    }
    public Task ResizeAsync(int columns, int rows, CancellationToken cancellationToken = default) => RequestAsync("resize", new ResizeRequest(columns, rows), cancellationToken);
    public void Kill() => KillAsync().GetAwaiter().GetResult();
    public Task KillAsync(bool entireProcessTree = true, TimeSpan? grace = null) => RequestAsync("stop", null, default);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _closed.Cancel();
        _pipe.Dispose();
        _output.Writer.TryComplete();
        // Do not synchronously wait on a receive callback: a UI may dispose in ProcessExited.
    }

    private sealed class InputStream(PipePtyConnection connection) : Stream
    {
        private readonly SemaphoreSlim _gate = new(1);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public Task WriteConfirmedAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) =>
            WriteAsync(buffer, confirmed: true, cancellationToken);
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (connection.IsReplaying && IsTerminalQueryReply(buffer.Span))
                return;
            await WriteAsync(buffer, confirmed: false, cancellationToken).ConfigureAwait(false);
        }
        private async Task WriteAsync(ReadOnlyMemory<byte> buffer, bool confirmed, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                while (!buffer.IsEmpty)
                {
                    var count = Math.Min(buffer.Length, 64 * 1024);
                    var input = new InputRequest(buffer[..count].ToArray());
                    await (confirmed ? connection.RequestAsync("input", input, cancellationToken) : connection.SendAsync("input", input, cancellationToken))
                        .ConfigureAwait(false);
                    buffer = buffer[count..];
                }
            }
            finally { _gate.Release(); }
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private bool IsReplaying
    {
        get
        {
            var replayLength = ReplayEnd - ReplayStart;
            if (replayLength <= 0) return false;
            if (Volatile.Read(ref _deliveredBytes) < replayLength) return true;
            var finishedAt = Volatile.Read(ref _replayFinishedAt);
            return finishedAt != 0 && Environment.TickCount64 - finishedAt < 500;
        }
    }

    private void NoteDelivered(int count)
    {
        var replayLength = ReplayEnd - ReplayStart;
        if (replayLength <= 0) return;
        var total = Interlocked.Add(ref _deliveredBytes, count);
        if (total >= replayLength)
            Interlocked.CompareExchange(ref _replayFinishedAt, Environment.TickCount64, 0);
    }

    private static bool IsTerminalQueryReply(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0x1B) return false;
        // CSI replies: DA1/DA2/DA3 (ESC[?...c / ESC[>...c), CPR (ESC[row;colR), DSR (ESC[0n),
        // XTWINOPS (ESC[6;h;wt / ESC[4;h;wt / ESC[8;r;ct), Kitty flags (ESC[?Nu),
        // XTSMGRAPHICS (ESC[?...S), XTQMODKEYS (ESC[>...m), XTVERSION (ESC[>...q),
        // DECRPM (ESC[?...$y), Locator (ESC[?...&w)
        if (bytes[1] == (byte)'[')
        {
            var last = bytes[^1];
            if (last == (byte)'c' && bytes[2] is (byte)'?' or (byte)'>' or (byte)'=') return true;
            if (last is (byte)'R' or (byte)'n' or (byte)'t')
                return IsCsiParamBytes(bytes[2..^1]);
            if (last == (byte)'u' && bytes[2] == (byte)'?')
                return IsCsiParamBytes(bytes[3..^1]);
            if (last == (byte)'S' && bytes[2] == (byte)'?')
                return IsCsiParamBytes(bytes[3..^1]);
            if (last is (byte)'m' or (byte)'q' && bytes[2] == (byte)'>')
                return IsCsiParamBytes(bytes[3..^1]);
            if (last == (byte)'y' && bytes[^2] == (byte)'$') return true;
            if (last == (byte)'w' && bytes[^2] == (byte)'&') return true;
            return false;
        }
        // OSC query replies: ESC]<digits>;... (OSC 4, 10, 11, 12, 52, 104, 110, 111, 112, etc.)
        if (bytes[1] == (byte)']')
        {
            var i = 2;
            while (i < bytes.Length && bytes[i] is >= (byte)'0' and <= (byte)'9') i++;
            return i > 2 && i < bytes.Length && bytes[i] == (byte)';';
        }
        // DCS replies: XTVERSION (ESC P > |), DECRQSS (ESC P 0/1 $ r), XTGETTCAP (ESC P 0/1 + r)
        if (bytes[1] == (byte)'P')
        {
            if (bytes[2] == (byte)'>' && bytes[3] == (byte)'|') return true;
            if (bytes.Length >= 5 && bytes[2] is (byte)'0' or (byte)'1' && bytes[3] is (byte)'$' or (byte)'+' && bytes[4] == (byte)'r')
                return true;
            return false;
        }
        // APC Kitty graphics reply: ESC _ G
        if (bytes[1] == (byte)'_' && bytes[2] == (byte)'G')
            return true;
        return false;
    }

    private static bool IsCsiParamBytes(ReadOnlySpan<byte> span)
    {
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] is not ((>= (byte)'0' and <= (byte)'9') or (byte)';' or (byte)'?'))
                return false;
        }
        return true;
    }

    /// <summary>Cancellation while awaiting bytes does not consume them; serializes readers during UI handover.</summary>
    private sealed class ChannelReadStream(ChannelReader<byte[]> channel, PipePtyConnection connection) : Stream
    {
        private readonly SemaphoreSlim _gate = new(1);
        private byte[]? _current;
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty) return 0;
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                while (_current is null || _position == _current.Length)
                {
                    if (!await channel.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return 0;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!channel.TryRead(out _current)) continue;
                    _position = 0;
                }
                var count = Math.Min(buffer.Length, _current.Length - _position);
                _current.AsMemory(_position, count).CopyTo(buffer);
                _position += count;
                connection.NoteDelivered(count);
                return count;
            }
            finally { _gate.Release(); }
        }
        public override void Flush() { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
