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
    /// <summary>The replay lost its start: an attach then gets only the tail of what drew the screen.</summary>
    private bool _replayTrimmed;
    private readonly TerminalModeTracker _evictedModes = new();
    private long _offset;
    private int? _exitCode;
    private DateTimeOffset? _exitedAt;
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
    private string? _agentSessionId;
    private string? _agentKind;
    private string? _notice;
    private DateTimeOffset? _noticeAt;
    private string? _usageLimit;
    private string? _detectedUrl;
    private string? _remoteDirectory;
    private int _progressState;
    private int _progressValue;
    private readonly TriggerMatcher? _triggerMatcher;
    /// <summary>The end of output that mentioned a limit without the rest of the message: a read may split it.</summary>
    private byte[] _limitTail = [];
    private readonly Task _pump;
    private int _ptyDisposed;
    private readonly OscDirectoryTracker _directories;
    private readonly AgentHeuristicTracker _heuristic = new();
    private readonly bool _startsAgent;
    private readonly CancellationTokenSource _heuristicStop = new();
    private readonly DateTimeOffset _createdAt = DateTimeOffset.UtcNow;
    public LaunchSpec Launch { get; private set; }

    /// <param name="previousOutput">
    /// Output kept from before a restart of the computer or the host. It is shown above the new output, so the
    /// pane does not come back empty.
    /// </param>
    /// <param name="carried">Agent identity carried over from the session this one replaces.</param>
    public HostedSession(LaunchSpec launch, IPtyConnection pty, int replayLimit, HostLog log, Action<SessionInfo> changed,
        byte[]? previousOutput = null, SessionInfo? carried = null)
    {
        Launch = launch;
        _directories = new OscDirectoryTracker(WslDistroOf(launch));
        _triggerMatcher = launch.Triggers is { Count: > 0 } triggerRules ? new TriggerMatcher(triggerRules) : null;
        _agentSessionId = carried?.AgentSessionId;
        _agentKind = carried?.AgentKind;
        if (previousOutput is { Length: > 0 } && replayLimit > 0) SeedReplay(previousOutput, replayLimit, launch.Rows);
        _startsAgent = KnownAgents.Starts(launch);
        _heuristic.Enabled = _startsAgent;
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
        _ = Task.Run(HeuristicLoopAsync);
    }

    private async Task HeuristicLoopAsync()
    {
        try
        {
            while (!_heuristicStop.IsCancellationRequested)
            {
                await Task.Delay(500, _heuristicStop.Token);
                var now = DateTimeOffset.UtcNow;
                lock (_gate)
                {
                    if (_exitCode.HasValue || _stateSource == "hook") continue;
                    var suggested = _heuristic.Evaluate(now);
                    if (suggested is null || suggested == _agentState) continue;
                    _agentState = suggested;
                    _stateSource = "heuristic";
                    if (suggested == AgentStates.Blocked) _attentionAt = now;
                    _changed(InfoLocked());
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.Write($"heuristic loop: {ex.GetType().Name}"); }
    }

    private static string? WslDistroOf(LaunchSpec launch)
    {
        // Linux hosts inside WSL already use native paths, even with WSL_DISTRO_NAME set.
        if (!OperatingSystem.IsWindows()) return null;
        if (Path.GetFileNameWithoutExtension(launch.Executable.Trim().Trim('"')).Equals("wsl", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < launch.Arguments.Count; i++)
            {
                var arg = launch.Arguments[i];
                if ((arg.Equals("-d", StringComparison.OrdinalIgnoreCase) || arg.Equals("--distribution", StringComparison.OrdinalIgnoreCase))
                    && i + 1 < launch.Arguments.Count) return launch.Arguments[i + 1];
                if (arg.StartsWith("--distribution=", StringComparison.OrdinalIgnoreCase)) return arg["--distribution=".Length..];
            }
        }
        return Environment.GetEnvironmentVariable("WSL_DISTRO_NAME");
    }

    public SessionInfo Info { get { lock (_gate) return InfoLocked(); } }
    private SessionInfo InfoLocked() => new()
    {
        Id = Launch.Id!, Name = _name, ProjectId = Launch.ProjectId, Executable = Launch.Executable,
        Arguments = Launch.Arguments, WorkingDirectory = Launch.WorkingDirectory, RemoteDirectory = _remoteDirectory, Pid = _pid,
        State = _exitCode.HasValue ? SessionStates.Exited : SessionStates.Running, ExitCode = _exitCode, ExitSignal = _exitSignal, ExitedAt = _exitedAt,
        Columns = _columns, Rows = _rows, CreatedAt = _createdAt, OscTitle = _oscTitle, TitleSource = _titleSource,
        AgentState = _agentState, AttentionAt = _attentionAt, StateSource = _stateSource, LastCommandExitCode = _lastCommandExitCode,
        AgentSessionId = _agentSessionId, AgentKind = _agentKind, Notice = _notice, NoticeAt = _noticeAt, UsageLimit = _usageLimit,
        DetectedUrl = _detectedUrl,
        ProgressState = _progressState,
        ProgressValue = _progressValue,
        Launch = Launch with { Name = _name, Columns = _columns, Rows = _rows }
    };

    public SessionInfo SetState(string agentState, string? stateSource = "hook", DateTimeOffset? attentionAt = null,
        string? agentSessionId = null, string? agentKind = null, string? notice = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentState);
        if (agentSessionId is { Length: > 256 } || agentSessionId?.Any(char.IsControl) == true)
            throw new ArgumentException("Invalid agent session id");
        lock (_gate)
        {
            // "keep" updates the agent identity or the notice without changing the state.
            if (agentState != "keep")
            {
                _heuristic.MarkHookState();
                _agentState = AgentStates.Parse(agentState) ?? agentState;
                _stateSource = stateSource ?? "hook";
                if (attentionAt.HasValue) _attentionAt = attentionAt;
                else if (_agentState == AgentStates.Blocked) _attentionAt = DateTimeOffset.UtcNow;
                if (_agentState == AgentStates.Working) { _lastCommandExitCode = null; _usageLimit = null; }
            }
            if (!string.IsNullOrWhiteSpace(agentSessionId)) _agentSessionId = agentSessionId.Trim();
            if (!string.IsNullOrWhiteSpace(agentKind)) _agentKind = agentKind.Trim().ToLowerInvariant();
            if (OscDirectoryTracker.CleanNotice(notice) is { } text) { _notice = text; _noticeAt = DateTimeOffset.UtcNow; }
            return InfoLocked();
        }
    }

    /// <summary>Finds a usage-limit message, also one a terminal read split in two. Runs on the pump only.</summary>
    private string? FindUsageLimit(ReadOnlySpan<byte> chunk)
    {
        if (_limitTail.Length == 0 && !TerminalText.MayMentionLimit(chunk)) return null;
        byte[] combined = [.. _limitTail, .. chunk];
        var limit = TerminalText.FindUsageLimit(combined);
        // Keep only a recent mention: one further back is not waiting for its second half, and an old
        // "ulimit" must not make every later read pay for the check.
        var recent = combined.AsSpan(Math.Max(0, combined.Length - 256));
        _limitTail = limit is null && TerminalText.MayMentionLimit(recent) ? recent.ToArray() : [];
        return limit;
    }

    /// <summary>A message for the user, from <c>termfold notify</c>; with attention it also marks the session blocked.</summary>
    public SessionInfo Notify(string message, bool attention)
    {
        var text = OscDirectoryTracker.CleanNotice(message) ?? throw new ArgumentException("The notification text is empty");
        lock (_gate)
        {
            _notice = text;
            _noticeAt = DateTimeOffset.UtcNow;
            if (attention)
            {
                _heuristic.MarkExternalState(_noticeAt ?? DateTimeOffset.UtcNow);
                _agentState = AgentStates.Blocked;
                _stateSource = "notify";
                _attentionAt = _noticeAt;
            }
            return InfoLocked();
        }
    }

    /// <summary>The last lines of output as plain text.</summary>
    public string ReadText(int lines)
    {
        byte[] data;
        lock (_gate) data = CopyReplayLocked(int.MaxValue);
        return string.Join('\n', TerminalText.Tail(data, lines));
    }

    /// <summary>The newest output, at most <paramref name="maxBytes"/>, and the offset it reaches.</summary>
    public (byte[] Data, long Offset) SnapshotOutput(int maxBytes)
    {
        lock (_gate) return (CopyReplayLocked(maxBytes), _offset);
    }

    private byte[] CopyReplayLocked(int maxBytes)
    {
        var length = Math.Min(_replayBytes, maxBytes);
        var result = new byte[length];
        var skip = _replayBytes - length;
        var at = 0;
        foreach (var frame in _replay)
        {
            var data = frame.Data.AsSpan();
            if (skip >= data.Length) { skip -= data.Length; continue; }
            data = data[skip..];
            skip = 0;
            data.CopyTo(result.AsSpan(at));
            at += data.Length;
        }
        return result;
    }

    /// <summary>
    /// Puts output saved before a restart at the start of the replay, so an attaching pane shows it first. The cut
    /// may fall inside a line or an escape sequence, so the saved text starts at its first full line, and modes a
    /// full-screen program left on (alternate screen, mouse reporting, hidden cursor) are reset after it.
    /// </summary>
    private void SeedReplay(byte[] previous, int replayLimit, int rows)
    {
        var seed = ReplaySeed.Build(previous, replayLimit, rows, DateTime.Now);
        _replay.AddLast(new OutputFrame(0, seed));
        _replayBytes = seed.Length;
        _offset = seed.Length;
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
            var replayStart = _offset - _replayBytes;
            var preamble = _replayTrimmed ? _evictedModes.BuildPreamble() : [];
            if (preamble.Length > replayStart) preamble = [];
            var attachStart = replayStart - preamble.Length;
            if (preamble.Length > 0)
                sub.Enqueue(Message.Create(null, "output", new OutputFrame(attachStart, preamble)));
            if (_replayBytes > 0)
            {
                var start = replayStart;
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
            if (_replayTrimmed && !_exitCode.HasValue) _ = RepaintAfterAttachAsync(sub);
            return (new AttachResult(InfoLocked(), attachStart, _offset), sub);
        }
    }

    /// <summary>
    /// A program that redraws only what changed (Codex, Claude Code, vim) drew its screen once, long before the
    /// bytes the replay still holds, so a pane attached later shows only the changes: numbers without their labels.
    /// Changing the size by a row and back makes the console host and the program draw the whole screen again.
    /// It waits for the pane to send its own size first, and is skipped if that client has gone.
    /// </summary>
    private async Task RepaintAfterAttachAsync(Subscription sub)
    {
        try
        {
            await Task.Delay(400);
            int columns, rows;
            lock (_gate)
            {
                if (!ReferenceEquals(_subscriber, sub) || _exitCode.HasValue) return;
                (columns, rows) = (_columns, _rows);
                _pty.Resize(columns, rows > 2 ? rows - 1 : rows + 1);
            }
            await Task.Delay(80);
            lock (_gate)
            {
                if (_exitCode.HasValue) return;
                // The pane may have resized meanwhile: put back whatever size it last asked for.
                _pty.Resize(_columns, _rows);
            }
        }
        catch (Exception ex) { _log.Write($"repaint after attach: {ex.GetType().Name}"); }
    }

    public void Detach(Subscription subscription)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_subscriber, subscription)) _subscriber = null;
            subscription.Complete();
        }
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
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

    public Task InputAsync(byte[] data, CancellationToken cancellationToken) => WriteAsync(data, cancellationToken);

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
        lock (_gate) { _subscriber?.CompleteAfterDrain(); _subscriber = null; }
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
                var limit = FindUsageLimit(buffer.AsSpan(0, read));
                var now = DateTimeOffset.UtcNow;
                if (reported.AgentKind is not null || KnownAgents.InTitle(reported.Title))
                {
                    _heuristic.Enabled = true;
                }
                var heuristicState = _heuristic.OnOutput(buffer.AsSpan(0, read), now);
                var triggerEvents = _triggerMatcher?.Observe(buffer.AsSpan(0, read), now);
                lock (_gate)
                {
                    var triggerChanged = false;
                    if (triggerEvents is { Count: > 0 })
                    {
                        foreach (var trigger in triggerEvents)
                        {
                            if (trigger.Url is { Length: > 0 } url)
                            {
                                _detectedUrl = url;
                                triggerChanged = true;
                            }
                            if (trigger.Attention)
                            {
                                _attentionAt = now;
                                _agentState = AgentStates.Blocked;
                                _stateSource = "trigger";
                                _notice = string.IsNullOrWhiteSpace(trigger.Name) ? trigger.Line : trigger.Name;
                                _noticeAt = now;
                                triggerChanged = true;
                            }
                        }
                    }
                    var frame = new OutputFrame(_offset, buffer.AsSpan(0, read).ToArray());
                    _offset += read;
                    _replay.AddLast(frame);
                    _replayBytes += read;
                    while (_replayBytes > _replayLimit && _replay.Count > 0)
                    {
                        _replayTrimmed = true;
                        var first = _replay.First!.Value;
                        var excess = _replayBytes - _replayLimit;
                        if (first.Data.Length <= excess)
                        {
                            _evictedModes.Feed(first.Data);
                            _replay.RemoveFirst();
                            _replayBytes -= first.Data.Length;
                        }
                        else
                        {
                            // Preserve the exact bounded suffix, even when the boundary splits UTF-8/escape bytes.
                            // LinkedList keeps this O(1) instead of rebuilding the whole queue per frame.
                            _evictedModes.Feed(first.Data.AsSpan(0, excess));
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
                        if (reported.AgentState == AgentStates.Working) { _lastCommandExitCode = null; _usageLimit = null; }
                        if (reported.AgentState == AgentStates.Idle)
                        {
                            _heuristic.OnPrompt(now);
                            // Back at the shell: an agent that was started from it has ended.
                            if (reported.AgentKind is null)
                            {
                                _heuristic.Enabled = _startsAgent;
                            }
                        }
                    }
                    var heuristicChanged = false;
                    if (reported.AgentState is null && heuristicState is not null && _stateSource != "hook" && heuristicState != _agentState)
                    {
                        _agentState = heuristicState;
                        _stateSource = "heuristic";
                        heuristicChanged = true;
                        if (heuristicState == AgentStates.Working) { _lastCommandExitCode = null; _usageLimit = null; }
                    }
                    if (reported.CommandExitCode.HasValue) _lastCommandExitCode = reported.CommandExitCode;
                    if (reported.Attention)
                    {
                        _attentionAt = DateTimeOffset.UtcNow;
                        _agentState = AgentStates.Blocked;
                        _stateSource = "osc";
                    }
                    if (reported.Notice is not null) { _notice = reported.Notice; _noticeAt = DateTimeOffset.UtcNow; }
                    if (reported.AgentKind is not null) _agentKind = reported.AgentKind;
                    var limitChanged = limit is not null && limit != _usageLimit;
                    if (limitChanged) _usageLimit = limit;
                    var remoteDirChanged = reported.RemoteDirectory is { Length: > 0 } remoteDir && remoteDir != _remoteDirectory;
                    if (remoteDirChanged) _remoteDirectory = reported.RemoteDirectory;
                    var progressChanged = false;
                    if (reported.ProgressState is { } progState)
                    {
                        var progVal = reported.ProgressValue ?? 0;
                        if (progState != _progressState || progVal != _progressValue)
                        {
                            _progressState = progState;
                            _progressValue = progVal;
                            progressChanged = true;
                        }
                    }
                    else if (reported.AgentState == AgentStates.Idle && _progressState != ProgressStates.None)
                    {
                        _progressState = ProgressStates.None;
                        _progressValue = 0;
                        progressChanged = true;
                    }
                    if (dirChanged || remoteDirChanged || reported.HasAny || limitChanged || triggerChanged || progressChanged || heuristicChanged)
                        _changed(InfoLocked());
                    if (_subscriber is not null) PublishLocked(Message.Create(null, "output", frame));
                }
            }
        }
        catch (Exception ex) { _log.Write($"PTY reader {Launch.Id}: {ex}"); }
        finally
        {
            _heuristicStop.Cancel();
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
                    _exitedAt = DateTimeOffset.UtcNow;
                    _exitSignal = reaped ? _pty.ExitSignal : 0;
                    _progressState = ProgressStates.None;
                    _progressValue = 0;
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

    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Takes no more messages but lets the queued ones go out. Cancelling at once dropped the exit frame of a
    /// restarted session, so its client saw a lost connection and failed to reconnect to the replaced session.
    /// The limit frees the pipe of a client that has stopped reading.
    /// </summary>
    public void CompleteAfterDrain()
    {
        _channel.Writer.TryComplete();
        Closed.CancelAfter(DrainLimit);
    }
}
