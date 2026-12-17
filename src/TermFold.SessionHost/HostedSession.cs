using System.Threading.Channels;
using Porta.Pty;
using TermFold.Protocol;

namespace TermFold.SessionHost;

/// <summary>Exactly one PTY reader. Replay, live enqueue and subscribe share _gate, establishing one byte order.</summary>
internal sealed class HostedSession
{
    private readonly object _gate = new();
    private readonly IPtyConnection _pty;
    private readonly int _replayLimit;
    /// <summary>Base64 in JSON, a frame stays well under the 85 000-byte large-object threshold on both sides.</summary>
    internal const int ReplayFrameBytes = 16 * 1024;
    private readonly int _pid;
    private readonly LinkedList<OutputFrame> _replay = new();
    private readonly SemaphoreSlim _inputGate = new(1);
    private readonly HostLog _log;
    private readonly Action<SessionInfo> _changed;
    private Subscription? _subscriber;
    private int _replayBytes;
    private long _offset;
    private int? _exitCode;
    private int _exitSignal;
    private string _name;
    private int _columns;
    private int _rows;
    private string? _oscTitle;
    private string _titleSource = "osc";
    private string _agentState = "unknown";
    private DateTimeOffset? _attentionAt;
    private string? _stateSource;
    private int? _lastCommandExitCode;
    private readonly Task _pump;
    private int _ptyDisposed;
    private readonly OscDirectoryTracker _directories = new();
    private readonly DateTimeOffset _createdAt = DateTimeOffset.UtcNow;
    public LaunchSpec Launch { get; private set; }

    public HostedSession(LaunchSpec launch, IPtyConnection pty, int replayLimit, HostLog log, Action<SessionInfo> changed)
    {
        Launch = launch;
        _name = launch.Name;
        _columns = launch.Columns;
        _rows = launch.Rows;
        _pty = pty;
        _pid = pty.Pid;
        _replayLimit = replayLimit;
        _log = log;
        _changed = changed;
        // Subscribed before the pump starts, and checked once after, so an exit is never missed.
        _pty.ProcessExited += (_, _) => _processExited.TrySetResult();
        if (_pty.HasExited) _processExited.TrySetResult();
        _pump = Task.Run(PumpAsync);
    }

    public SessionInfo Info { get { lock (_gate) return InfoLocked(); } }
    private SessionInfo InfoLocked() => new()
    {
        Id = Launch.Id!, Name = _name, ProjectId = Launch.ProjectId, Executable = Launch.Executable,
        Arguments = Launch.Arguments, WorkingDirectory = Launch.WorkingDirectory, Pid = _pid,
        State = _exitCode.HasValue ? SessionStates.Exited : SessionStates.Running, ExitCode = _exitCode, ExitSignal = _exitSignal,
        Columns = _columns, Rows = _rows, CreatedAt = _createdAt, OscTitle = _oscTitle, TitleSource = _titleSource,
        AgentState = _agentState, AttentionAt = _attentionAt, StateSource = _stateSource, LastCommandExitCode = _lastCommandExitCode,
        Launch = Launch with { Name = _name, Columns = _columns, Rows = _rows }
    };

    public SessionInfo SetState(string agentState, string? stateSource = "hook", DateTimeOffset? attentionAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentState);
        lock (_gate)
        {
            _agentState = agentState;
            _stateSource = stateSource ?? "hook";
            if (attentionAt.HasValue) _attentionAt = attentionAt;
            else if (agentState == AgentStates.Blocked) _attentionAt = DateTimeOffset.UtcNow;
            if (agentState == AgentStates.Working) _lastCommandExitCode = null;
            return InfoLocked();
        }
    }
    public SessionInfo Rename(string name, string? titleSource = "manual")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_gate)
        {
            _name = name;
            _titleSource = titleSource == "osc" ? "osc" : "manual";
            return InfoLocked();
        }
    }

    public (AttachResult Result, Subscription Subscription) Attach()
    {
        lock (_gate)
        {
            if (_subscriber is not null) throw new HostCodedException(ErrorCodes.AlreadyAttached, "Session already has an attached client");
            var sub = new Subscription();
            // Coalesce the snapshot so many tiny PTY reads cannot exhaust the subscriber queue during attach,
            // into frames of ReplayFrameBytes: one 1 MiB frame became ~10 MB of large objects in the desktop
            // (its base64 text, JSON copy and decoded bytes), and every reopened pane left more of them behind.
            if (_replayBytes > 0)
            {
                var start = _offset - _replayBytes;
                var chunk = new byte[Math.Min(ReplayFrameBytes, _replayBytes)];
                var filled = 0;
                foreach (var frame in _replay)
                {
                    var data = frame.Data.AsSpan();
                    while (!data.IsEmpty)
                    {
                        var count = Math.Min(data.Length, chunk.Length - filled);
                        data[..count].CopyTo(chunk.AsSpan(filled));
                        data = data[count..];
                        filled += count;
                        if (filled < chunk.Length) continue;
                        sub.Enqueue(Message.Create(null, "output", new OutputFrame(start, chunk)));
                        start += filled;
                        var left = (int)(_offset - start);
                        chunk = left > 0 ? new byte[Math.Min(ReplayFrameBytes, left)] : [];
                        filled = 0;
                    }
                }
            }
            if (_exitCode.HasValue) sub.Enqueue(Message.Create(null, "exit", new ExitFrame(_exitCode.Value, _exitSignal)));
            _subscriber = sub;
            return (new AttachResult(InfoLocked(), _offset - _replayBytes, _offset), sub);
        }
    }

    public void Detach(Subscription subscription)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_subscriber, subscription)) _subscriber = null;
            subscription.Complete();
        }
    }

    public async Task InputAsync(byte[] data, CancellationToken cancellationToken)
    {
        if (data.Length > 256 * 1024) throw new ArgumentException("Input exceeds 256 KiB");
        await _inputGate.WaitAsync(cancellationToken);
        try
        {
            lock (_gate) if (_exitCode.HasValue) throw new HostCodedException(ErrorCodes.Exited, "Session has exited");
            await _pty.WriterStream.WriteAsync(data, cancellationToken);
            await _pty.WriterStream.FlushAsync(cancellationToken);
        }
        finally { _inputGate.Release(); }
    }

    public void Resize(int columns, int rows)
    {
        ValidateSize(columns, rows);
        lock (_gate)
        {
            if (_exitCode.HasValue) throw new HostCodedException(ErrorCodes.Exited, "Session has exited");
            _pty.Resize(columns, rows);
            _columns = columns;
            _rows = rows;
            _changed(InfoLocked());
        }
    }
    public static void ValidateSize(int columns, int rows)
    {
        if (columns is < 1 or > 32767 || rows is < 1 or > 32767) throw new ArgumentOutOfRangeException(nameof(columns), "Terminal size must be between 1 and 32767");
    }

    public async Task StopAsync()
    {
        lock (_gate) if (_exitCode.HasValue) return;
        await _pty.KillAsync();
        // The drain remains active during kill, so ConPTY teardown cannot deadlock on a full output pipe.
        await _pump.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// Never throws for a stuck reader: a detached grandchild can hold the PTY open past the stop deadline,
    /// and shutdown/delete must still release every other session. Disposing the PTY unblocks the reader.
    /// </summary>
    public async Task ReleaseAsync()
    {
        try { await StopAsync(); }
        catch (Exception ex) { _log.Write($"release {Launch.Id}: stop did not complete: {ex.GetType().Name}: {ex.Message}"); }
        lock (_gate) { _subscriber?.Complete(); _subscriber = null; }
        DisposePty();
    }

    private void DisposePty()
    {
        if (Interlocked.Exchange(ref _ptyDisposed, 1) != 0) return;
        try { _pty.Dispose(); } catch (Exception ex) { _log.Write($"pty dispose {Launch.Id}: {ex.Message}"); }
    }

    private readonly TaskCompletionSource _processExited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How long output may still arrive after the process exits before the pump stops.</summary>
    private static readonly TimeSpan ExitDrainWindow = TimeSpan.FromMilliseconds(500);

    private async Task PumpAsync()
    {
        try
        {
            var buffer = new byte[8192];
            while (true)
            {
                // EOF alone is not enough to notice an exit. On Linux and macOS a background process
                // the shell started (ssh-agent, gpg-agent, a daemon) inherits the PTY slave and keeps
                // it open, so "exit" left the session running forever. Once the process has exited,
                // keep reading only while output still arrives within the drain window.
                var readTask = _pty.ReaderStream.ReadAsync(buffer).AsTask();
                if (!readTask.IsCompleted)
                {
                    await Task.WhenAny(readTask, _processExited.Task);
                    if (!readTask.IsCompleted)
                    {
                        await Task.WhenAny(readTask, Task.Delay(ExitDrainWindow));
                        if (!readTask.IsCompleted)
                        {
                            _log.Write($"PTY {Launch.Id}: process exited, slave still held open; not waiting for EOF");
                            // Disposing the PTY in finally ends the abandoned read; observe its fault.
                            _ = readTask.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
                            break;
                        }
                    }
                }
                var read = await readTask;
                if (read == 0) break;
                // OSC 7 is observed before publishing so restart and restore use the latest directory.
                var reported = _directories.FeedAll(buffer.AsSpan(0, read));
                lock (_gate)
                {
                    var frame = new OutputFrame(_offset, buffer.AsSpan(0, read).ToArray());
                    _offset += read;
                    _replay.AddLast(frame);
                    _replayBytes += read;
                    while (_replayBytes > _replayLimit && _replay.Count > 0)
                    {
                        var first = _replay.First!.Value;
                        var excess = _replayBytes - _replayLimit;
                        if (first.Data.Length <= excess)
                        {
                            _replay.RemoveFirst();
                            _replayBytes -= first.Data.Length;
                        }
                        else
                        {
                            // Preserve the exact bounded suffix, even when the boundary splits UTF-8/escape bytes.
                            // LinkedList keeps this O(1) instead of rebuilding the whole queue per frame.
                            _replay.RemoveFirst();
                            _replay.AddFirst(new OutputFrame(first.Offset + excess, first.Data[excess..]));
                            _replayBytes -= excess;
                        }
                    }
                    var dirChanged = reported.Directory is not null
                        && !string.Equals(Launch.WorkingDirectory, reported.Directory,
                            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                    if (dirChanged) Launch = Launch with { WorkingDirectory = reported.Directory! };
                    if (reported.Title is not null) _oscTitle = reported.Title;
                    if (reported.AgentState is not null)
                    {
                        _agentState = reported.AgentState;
                        _stateSource = "osc";
                        if (reported.AgentState == AgentStates.Working) _lastCommandExitCode = null;
                    }
                    if (reported.CommandExitCode.HasValue) _lastCommandExitCode = reported.CommandExitCode;
                    if (reported.Attention)
                    {
                        _attentionAt = DateTimeOffset.UtcNow;
                        _agentState = AgentStates.Blocked;
                        _stateSource = "osc";
                    }
                    if (dirChanged || reported.Title is not null || reported.AgentState is not null
                        || reported.CommandExitCode.HasValue || reported.Attention)
                        _changed(InfoLocked());
                    if (_subscriber is not null) PublishLocked(Message.Create(null, "output", frame));
                }
            }
        }
        catch (Exception ex) { _log.Write($"PTY reader {Launch.Id}: {ex}"); }
        finally
        {
            // EOF is not itself exit. Reap with a deadline: a detached grandchild may keep the PTY
            // slave open forever, and the session must still become "exited" instead of staying running.
            try
            {
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                while (!_pty.WaitForExit(0) && deadline.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
                var reaped = _pty.WaitForExit(0);
                lock (_gate)
                {
                    _exitCode = reaped ? _pty.ExitCode : -1;
                    _exitSignal = reaped ? _pty.ExitSignal : 0;
                    if (_subscriber is not null) PublishLocked(Message.Create(null, "exit", new ExitFrame(_exitCode.Value, _exitSignal)));
                }
                _changed(InfoLocked());
                _log.Write($"exited {Launch.Id} code={_exitCode} signal={_exitSignal} reaped={reaped}");
            }
            catch (Exception ex) { _log.Write($"exited {Launch.Id} reap failed: {ex.Message}"); }
            finally { DisposePty(); }
        }
    }
    private void PublishLocked(Message message)
    {
        if (_subscriber is not null && !_subscriber.Enqueue(message))
        {
            _log.Write($"slow subscriber disconnected {Launch.Id}; replay retained");
            _subscriber = null;
        }
    }
}

internal sealed class Subscription
{
    // 2048 * 8KiB maximum live queue; never block the PTY drain for a disconnected/slow UI.
    private readonly Channel<Message> _channel = Channel.CreateBounded<Message>(new BoundedChannelOptions(2048)
    { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    public ChannelReader<Message> Reader => _channel.Reader;
    public CancellationTokenSource Closed { get; } = new();
    public bool Enqueue(Message message)
    {
        if (_channel.Writer.TryWrite(message)) return true;
        Complete();
        return false;
    }
    public void Complete() { _channel.Writer.TryComplete(); Closed.Cancel(); }
}
