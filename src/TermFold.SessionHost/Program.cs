using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Porta.Pty;
using TermFold.Protocol;

namespace TermFold.SessionHost;

internal static class Program
{
    // Keep mutex ownership on this OS thread for the complete host lifetime (async continuations may move threads).
    public static int Main(string[] args)
    {
        string Option(string key, string fallback) { var i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback; }
        var pipe = Option("--pipe", Wire.DefaultPipeName);
        var logEnabled = !bool.TryParse(Option("--log-enabled", "true"), out var parsedLogEnabled) || parsedLogEnabled;
        var log = new HostLog(Option("--log", Wire.DefaultLogPath), logEnabled);
        if (!int.TryParse(Option("--replay-bytes", "1048576"), out var replay) || replay is < 0 or > 1048576)
        {
            log.Write("invalid --replay-bytes; expected 0..1048576");
            return 2;
        }
        if (!bool.TryParse(Option("--replay-enabled", "true"), out var replayEnabled))
        {
            log.Write("invalid --replay-enabled; expected true or false");
            return 2;
        }
        if (!replayEnabled) replay = 0;
        if (!bool.TryParse(Option("--persist-scrollback", "true"), out var persistScrollback))
        {
            log.Write("invalid --persist-scrollback; expected true or false");
            return 2;
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pipe)));
        using var mutex = new Mutex(true, "TermFold.SessionHost." + hash, out var owned);
        if (!owned) return 0;
        try
        {
            log.Write($"host starting pid={System.Environment.ProcessId} pipe={pipe} replay={replay}");
            var state = Option("--state", Wire.DefaultStatePath(pipe));
            new Server(pipe, replay, log, state, persistScrollback && replay > 0).RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { log.Write(ex.ToString()); return 1; }
        finally { mutex.ReleaseMutex(); }
    }
}

internal sealed class HostLog(string path, bool enabled = true)
{
    private readonly object _gate = new();
    public void Write(string message)
    {
        if (!enabled) return;
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                // Bound diagnostics independently of session replay. Never log input, output or environment values.
                if (File.Exists(path) && new FileInfo(path).Length > 4 * 1024 * 1024) File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{System.Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }
}

internal sealed class HostCodedException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

internal sealed class Server(string pipeName, int replayLimit, HostLog log, string statePath, bool persistScrollback = false)
{
    /// <summary>Newest output kept on disk per session, shown again after the computer or the host restarts.</summary>
    internal const int ScrollbackBytes = 256 * 1024;
    private readonly ConcurrentDictionary<string, long> _savedScrollback = new(StringComparer.Ordinal);
    private string ScrollbackDirectory => Path.GetFullPath(statePath) + ".scrollback";
    private string ScrollbackPath(string id) => Path.Combine(ScrollbackDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32] + ".bin");

    /// <summary>Writes the newest output of every session whose output moved since the last save.</summary>
    private void SaveScrollback(bool all = false)
    {
        if (!persistScrollback) return;
        foreach (var session in _sessions.Values)
        {
            var id = session.Launch.Id!;
            try
            {
                var (data, offset) = session.SnapshotOutput(ScrollbackBytes);
                if (!all && _savedScrollback.TryGetValue(id, out var saved) && saved == offset) continue;
                if (data.Length == 0) continue;
                Directory.CreateDirectory(ScrollbackDirectory);
                var target = ScrollbackPath(id);
                File.WriteAllBytes(target + ".tmp", data);
                File.Move(target + ".tmp", target, overwrite: true);
                _savedScrollback[id] = offset;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write($"scrollback save {id}: {ex.GetType().Name}"); }
        }
    }

    private byte[]? LoadScrollback(string id)
    {
        if (!persistScrollback) return null;
        try
        {
            var data = File.ReadAllBytes(ScrollbackPath(id));
            // A full file was cut from longer output: start at its first whole line.
            return data.Length >= ScrollbackBytes ? ReplaySeed.FromFirstFullLine(data).ToArray() : data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void DeleteScrollback(string id)
    {
        _savedScrollback.TryRemove(id, out _);
        try { File.Delete(ScrollbackPath(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Removes saved output of sessions the host no longer knows, and all of it when saving is off.</summary>
    private void PruneScrollback()
    {
        try
        {
            if (!Directory.Exists(ScrollbackDirectory)) return;
            var known = persistScrollback
                ? _history.Keys.Select(ScrollbackPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(ScrollbackDirectory))
                if (!known.Contains(Path.GetFullPath(file))) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Write($"scrollback prune: {ex.GetType().Name}"); }
    }
    private readonly ConcurrentDictionary<string, HostedSession> _sessions = new(StringComparer.Ordinal);
    internal readonly ConcurrentDictionary<string, SessionInfo> _history = new(StringComparer.Ordinal);
    internal readonly ConcurrentDictionary<string, EventMailbox> _eventSubscribers = new(StringComparer.Ordinal);
    private volatile bool _shutdownAccepted; // Protected by _management until the pipe reply has flushed.
    private readonly SemaphoreSlim _management = new(1);
    private readonly object _stateGate = new();
    internal readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, byte> _restarting = new(StringComparer.Ordinal);
    private long _revision;
    private long _savedRevision;
    private bool _preserveOriginal;
    private string? _backupPath;
    internal void MarkDirty() => Interlocked.Increment(ref _revision);

    // Only the sender takes snapshots. A stalled pipe retains at most 128 pending deltas,
    // never blocks publishers and collapses overflow into one full refresh on resume.
    internal sealed class EventMailbox
    {
        internal readonly Channel<SessionEvent> _queue = Channel.CreateBounded<SessionEvent>(128);
        private bool _refresh;

        public void Publish(SessionEvent ev)
        {
            lock (_queue)
                if (!_refresh && !_queue.Writer.TryWrite(ev)) _refresh = true;
        }

        public async ValueTask<SessionEvent?> NextAsync(CancellationToken ct)
        {
            await _queue.Reader.WaitToReadAsync(ct);
            lock (_queue)
            {
                // Clear only deltas preceding the snapshot. New arrivals during Snapshot()
                // must remain queued. Never acquire a session lock under the mailbox lock.
                if (_refresh)
                {
                    while (_queue.Reader.TryRead(out _)) { }
                    _refresh = false;
                    return null;
                }
                return _queue.Reader.TryRead(out var ev) ? ev : null;
            }
        }
    }

    internal void BroadcastEvent(SessionEvent ev)
    {
        foreach (var (_, mailbox) in _eventSubscribers) mailbox.Publish(ev);
    }

    private void OnSessionChanged(SessionInfo info)
    {
        if (_sessions.TryGetValue(info.Id, out var active) && active.Info.Pid != info.Pid) return;
        MarkDirty();
        // Exit is reported outside the session lock. Persist it before notifying observers.
        if (info.State == SessionStates.Exited && _sessions.ContainsKey(info.Id))
        {
            SaveState();
        }
        BroadcastEvent(new SessionEvent("upsert", Session: info));
    }

    private static string? ErrorCodeFor(Exception ex) => ex switch
    {
        HostCodedException coded => coded.Code,
        KeyNotFoundException => ErrorCodes.NotFound,
        DirectoryNotFoundException => ErrorCodes.InvalidDirectory,
        ArgumentException => ErrorCodes.InvalidArgument,
        _ => null
    };

    private SessionInfo[] Snapshot() => _sessions.Values.Select(s => s.Info)
        .Concat(_history.Values.Where(s => !_sessions.ContainsKey(s.Id))).OrderBy(s => s.CreatedAt).ToArray();
    internal bool LoadState()
    {
        try
        {
            var processEnvironment = System.Environment.GetEnvironmentVariables();
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(statePath));
            foreach (var row in document.RootElement.EnumerateArray())
            {
                SessionInfo? info;
                try { info = System.Text.Json.JsonSerializer.Deserialize(row, ProtocolJsonContext.TypeInfo<SessionInfo>()); }
                catch (System.Text.Json.JsonException) { _preserveOriginal = true; continue; }
                if (info?.Launch?.Environment is null || string.IsNullOrWhiteSpace(info.Id) || _history.ContainsKey(info.Id))
                {
                    _preserveOriginal = true;
                    continue;
                }
                // Legacy files do not distinguish inherited values from explicit overrides.
                // Preserve the existing matching rule until migration can ask for confirmation.
                var launch = info.Launch;
                if (launch.Environment.Count != 0)
                {
                    var kept = launch.Environment
                        .Where(pair => !(processEnvironment[pair.Key] is string inherited && inherited == pair.Value))
                        .ToDictionary(pair => pair.Key, pair => pair.Value);
                    launch = launch with { Environment = kept };
                }
                _history[info.Id] = info with
                {
                    State = SessionStates.Exited, Pid = 0, ExitCode = info.ExitCode ?? -1, RestoredFromState = true,
                    WasRunning = false,
                    TerminationReason = info.WasRunning && info.State == SessionStates.Running &&
                        info.ExitCode is null && info.TerminationReason is null ? "interrupted" :
                        info.TerminationReason == "shutdown" ? "shutdown" : "exited",
                    Launch = launch
                };
            }
            if (_preserveOriginal)
            {
                log.Write("state load: skipped invalid or duplicate records");
            }
            return !_preserveOriginal;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception ex)
        {
            _preserveOriginal = true;
            log.Write($"state load: {ex.GetType().Name}");
            return false;
        }
    }

    private void BackupOriginal(string target)
    {
        // Retry in the same directory on I/O failure. Do not replace the original until both parts are safe.
        _backupPath ??= target + ".invalid-" + Guid.NewGuid().ToString("N");
        File.Copy(target, _backupPath, overwrite: true);
        string[] files;
        try
        {
            files = Directory.GetFiles(ScrollbackDirectory, "*.bin");
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }
        var backupDirectory = _backupPath + ".scrollback";
        foreach (var file in files)
        {
            Directory.CreateDirectory(backupDirectory);
            File.Copy(file, Path.Combine(backupDirectory, Path.GetFileName(file)), overwrite: true);
        }
    }

    private SessionInfo Persisted(SessionInfo info)
    {
        var running = info.State == SessionStates.Running;
        if (_shutdownAccepted && (running || info.CanRecover || info.TerminationReason == "shutdown"))
        {
            return info with { WasRunning = false, TerminationReason = "shutdown" };
        }
        return info with { WasRunning = running, TerminationReason = running ? null : info.TerminationReason ?? "exited" };
    }

    internal void SaveState()
    {
        try
        {
            lock (_stateGate)
            {
                var revision = Interlocked.Read(ref _revision);
                if (revision == _savedRevision) return;
                var target = Path.GetFullPath(statePath);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (_preserveOriginal)
                {
                    BackupOriginal(target);
                    _preserveOriginal = false;
                    log.Write("state save: preserved original state before replacement");
                }
                using (var output = File.Create(target + ".tmp"))
                    System.Text.Json.JsonSerializer.Serialize(output, Snapshot().Select(Persisted).ToArray(), ProtocolJsonContext.TypeInfo<SessionInfo[]>());
                File.Move(target + ".tmp", target, overwrite: true);
                _savedRevision = revision;
            }
        }
        catch (Exception ex) { log.Write($"state save: {ex.Message}"); }
    }

    public async Task RunAsync()
    {
        // Only a complete snapshot can tell us which output files are orphans.
        if (LoadState())
        {
            PruneScrollback();
        }
        var persistence = Task.Run(async () =>
        {
            var ticks = 0;
            try
            {
                while (true)
                {
                    await Task.Delay(500, _stopping.Token);
                    SaveState();
                    // Output is saved every 10 seconds: a reboot does not ask the host to stop first.
                    if (++ticks % 20 == 0) SaveScrollback();
                }
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        });
        // Keep a standby listener constructed while accepting so Unix NamedPipeServerStream never drops
        // its shared socket refcount to zero and unlinks the socket between consecutive client connects.
        var nextPipe = CreateServerPipe();
        try
        {
            while (!_stopping.IsCancellationRequested)
            {
                var standby = CreateServerPipe();
                var pipe = nextPipe;
                nextPipe = standby;
                try { await pipe.WaitForConnectionAsync(_stopping.Token); }
                catch (IOException ex) when (!_stopping.IsCancellationRequested)
                {
                    // A client that connected and closed before this accept completed -- a readiness probe
                    // giving up at its timeout -- fails only this accept ("The pipe is being closed"). Thrown on,
                    // it ended the host and every session in it. The standby pipe is already listening.
                    pipe.Dispose();
                    log.Write($"accept: client left before the connection completed ({ex.Message})");
                    continue;
                }
                catch { pipe.Dispose(); throw; }
                _ = ServeAsync(pipe);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        finally { nextPipe.Dispose(); _stopping.Cancel(); await persistence; SaveState(); }
    }

    private NamedPipeServerStream CreateServerPipe() => new(pipeName, PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private HostedSession Get(string id) => _sessions.TryGetValue(id, out var session) ? session : throw new KeyNotFoundException($"Session '{id}' does not exist");

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        using (var reader = Wire.Reader(pipe))
        using (var writer = Wire.Writer(pipe))
        using (var writeGate = new SemaphoreSlim(1))
        {
            async Task Send(Message message, CancellationToken ct = default)
            {
                await writeGate.WaitAsync(ct);
                try { await Wire.WriteAsync(writer, message, ct); }
                finally { writeGate.Release(); }
            }
            try
            {
                while (await Wire.ReadAsync(reader, default) is { } request)
                {
                    try
                    {
                        if (string.IsNullOrEmpty(request.Id)) throw new InvalidDataException("Requests require an id");
                        if (request.Action == "attach")
                        {
                            var attachId = request.Get<SessionId>().Id;
                            if (_restarting.ContainsKey(attachId)) throw new HostCodedException(ErrorCodes.Restarting, "Session is restarting; retry shortly");
                            var session = Get(attachId);
                            var (result, subscription) = session.Attach();
                            try
                            {
                                await Send(Message.Create(request.Id, "ok", result));
                                await ServeAttachedAsync(reader, Send, session, subscription);
                            }
                            // A subscriber too slow for its queue is dropped by cancelling it. The pipe must close with
                            // it: answered as a failed request below, it stayed open, and the pane waited forever for
                            // output instead of reconnecting where it had stopped.
                            catch (OperationCanceledException) { }
                            finally { session.Detach(subscription); }
                            return;
                        }
                        if (request.Action == "subscribe-events")
                        {
                            // Older clients send no payload and get everything.
                            var events = request.Payload.ValueKind == System.Text.Json.JsonValueKind.Object ? request.Get<EventsRequest>() : new EventsRequest();
                            await ServeEventsAsync(request.Id, reader, Send, events.SummarySnapshot);
                            return;
                        }
                        var resultObject = await ControlAsync(request);
#if TERMFOLD_VERIFY
                        // Hold only the reply, allowing another window to observe the new process.
                        if (request.Action == "restart-exited" && pipeName.StartsWith("termfold-ui-verify-", StringComparison.Ordinal))
                        {
                            var marker = statePath + ".hold-restart";
                            if (File.Exists(marker) && File.ReadAllText(marker) == request.Get<RestartRequest>().Id)
                            {
                                File.Move(marker, marker + ".waiting");
                                for (var i = 0; i < 400 && File.Exists(marker + ".waiting"); i++)
                                    await Task.Delay(25, _stopping.Token);
                            }
                        }
                        // Drop the transport after the real deletion, before acknowledging it.
                        if (request.Action == "close-confirmed" && resultObject is true &&
                            pipeName.StartsWith("termfold-ui-verify-", StringComparison.Ordinal))
                        {
                            var marker = statePath + ".drop-close";
                            if (File.Exists(marker) && File.ReadAllText(marker) == request.Get<CloseRequest>().Id)
                            {
                                File.Move(marker, marker + ".consumed");
                                return;
                            }
                        }
#endif
                        if (request.Action is "shutdown" or "shutdown-confirmed" && resultObject is true)
                        {
                            try { await Send(Message.Create(request.Id, "ok", true)); }
                            finally { _stopping.Cancel(); }
                            return;
                        }
                        await Send(Message.Create(request.Id, "ok", resultObject));
                    }
                    catch (Exception ex)
                    {
                        log.Write($"request action={request.Action}: {ex.GetType().Name}: {ex.Message}");
                        await Send(Message.Create(request.Id, "error", error: ex.Message, code: ErrorCodeFor(ex)));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            catch (Exception ex) { log.Write($"connection: {ex}"); }
        }
    }

    private async Task ServeAttachedAsync(StreamReader reader, Func<Message, CancellationToken, Task> send, HostedSession session, Subscription subscription)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(subscription.Closed.Token);
        var ct = ended.Token;
        var output = Task.Run(async () =>
        {
            try { await foreach (var item in subscription.Reader.ReadAllAsync(ct)) await send(item, ct); }
            finally { ended.Cancel(); }
        });
        try
        {
            while (await Wire.ReadAsync(reader, ct) is { } request)
            {
                try
                {
                    if (string.IsNullOrEmpty(request.Id) && request.Action != "input") throw new InvalidDataException("Requests require an id");
                    switch (request.Action)
                    {
                        case "input":
                            await ProxyGuard.VerifyAsync(session.Launch, ct);
                            await session.InputAsync(request.Get<InputRequest>().Data, ct);
                            break;
                        case "resize": var size = request.Get<ResizeRequest>(); session.Resize(size.Columns, size.Rows); break;
                        case "stop": await session.StopAsync(); break;
                        default: throw new InvalidOperationException($"Unknown attached action '{request.Action}'");
                    }
                    if (!string.IsNullOrEmpty(request.Id))
                    {
                        await send(Message.Create(request.Id, "ok"), ct);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (!string.IsNullOrEmpty(request.Id))
                    {
                        await send(Message.Create(request.Id, "error", error: ex.Message, code: ErrorCodeFor(ex)), ct);
                    }
                    else
                    {
                        log.Write($"attached action={request.Action}: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }
        finally
        {
            ended.Cancel();
            try { await output; } catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    private async Task<object?> ControlAsync(Message request)
    {
        if (request.Action == "ping") return new HostInfo(System.Environment.ProcessId, Wire.ProtocolVersion, System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Program).Assembly)?.InformationalVersion?.Split('+' )[0], SupportsConfirmedShutdown: true, SupportsConfirmedClose: true);
        if (request.Action == "list") return Snapshot();
        if (request.Action == "read")
        {
            var read = request.Get<ReadRequest>();
            if (_sessions.TryGetValue(read.Id, out var live)) return live.ReadText(read.Lines);
            if (_history.ContainsKey(read.Id))
                return LoadScrollback(read.Id) is { } saved ? string.Join('\n', TerminalText.Tail(saved, read.Lines)) : "";
            throw new KeyNotFoundException($"Session '{read.Id}' does not exist");
        }
        if (request.Action == "write")
        {
            var write = request.Get<WriteInputRequest>();
            var session = Get(write.Id);
            await ProxyGuard.VerifyAsync(session.Launch, _stopping.Token);
            await session.WriteAsync(write.Data, _stopping.Token);
            return true;
        }
        await _management.WaitAsync();
        try
        {
            if (_shutdownAccepted || _stopping.IsCancellationRequested) throw new HostCodedException(ErrorCodes.HostStopping, "Host is stopping");
            switch (request.Action)
            {
                case "shutdown-confirmed":
                    var approval = request.Get<ShutdownRequest>();
                    if (approval.HostPid != Environment.ProcessId ||
                        !RunningProcess.Capture(_sessions.Values.Select(s => s.Info)).IsSubsetOf(approval.Confirmed))
                        return false;
                    goto case "shutdown";
                case "shutdown":
                    _shutdownAccepted = true;
                    MarkDirty();
                    SaveState();
                    SaveScrollback(all: true);
                    // ReleaseAsync does not throw for a stuck session; guard anyway so one failure cannot
                    // leave the remaining sessions running and the host alive after a shutdown request.
                    foreach (var session in _sessions.Values)
                    {
                        try { await session.ReleaseAsync(); }
                        catch (Exception ex) { log.Write($"shutdown release {session.Launch.Id}: {ex.GetType().Name}: {ex.Message}"); }
                    }
                    MarkDirty();
                    SaveState();
                    return true;
                case "create":
                {
                    var spec = Validate(request.Get<LaunchSpec>());
                    if (_sessions.ContainsKey(spec.Id!) || _history.ContainsKey(spec.Id!)) throw new HostCodedException(ErrorCodes.AlreadyExists, $"Session '{spec.Id}' already exists");
                    await ProxyGuard.VerifyAsync(spec, _stopping.Token);
                    var session = await SpawnAsync(spec);
                    _sessions[spec.Id!] = session;
                    BroadcastEvent(new SessionEvent("upsert", Session: session.Info));
                    return session.Info;
                }
                case "stop":
                {
                    var id = request.Get<SessionId>().Id;
                    if (_sessions.TryGetValue(id, out var session)) { await session.StopAsync(); return session.Info; }
                    return _history.TryGetValue(id, out var historic) ? historic : throw new KeyNotFoundException($"Session '{id}' does not exist");
                }
                case "close-confirmed":
                case "delete":
                {
                    // Check identity, stop and delete under one management lock, even across a CLI restart.
                    var close = request.Action == "close-confirmed" ? request.Get<CloseRequest>() : null;
                    var id = close?.Id ?? request.Get<SessionId>().Id;
                    if (close is not null)
                    {
                        _sessions.TryGetValue(id, out var live);
                        var current = live?.Info ?? _history.GetValueOrDefault(id);
                        if (current is not null && (close.Expected != new RunningProcess(id, current.Pid, current.CreatedAt) ||
                            (current.State == SessionStates.Running && !close.AllowStop)))
                            throw new HostCodedException(ErrorCodes.SessionChanged, "The session changed before close.");
                        if (live?.Info.State == SessionStates.Running) await live.StopAsync();
                    }
                    if (_sessions.TryGetValue(id, out var old))
                    {
                        if (old.Info.State == SessionStates.Running) throw new InvalidOperationException("A running session cannot be deleted.");
                        await old.ReleaseAsync();
                        _sessions.TryRemove(id, out _);
                    }
                    _history.TryRemove(id, out _);
                    DeleteScrollback(id);
                    BroadcastEvent(new SessionEvent("removed", SessionId: id));
                    return true;
                }
                case "rename":
                {
                    var rename = request.Get<RenameRequest>();
                    ArgumentException.ThrowIfNullOrWhiteSpace(rename.Name);
                    SessionInfo renamed;
                    if (_sessions.TryGetValue(rename.Id, out var active)) { renamed = active.Rename(rename.Name, rename.TitleSource); }
                    else if (_history.TryGetValue(rename.Id, out var historic)) { renamed = _history[rename.Id] = historic with { Name = rename.Name, TitleSource = rename.TitleSource == "osc" ? "osc" : "manual", Launch = historic.Launch with { Name = rename.Name } }; }
                    else { throw new KeyNotFoundException($"Session '{rename.Id}' does not exist"); }
                    BroadcastEvent(new SessionEvent("upsert", Session: renamed));
                    return renamed;
                }
                case "set-state":
                {
                    var req = request.Get<SetStateRequest>();
                    var session = Get(req.Id);
                    var updated = session.SetState(req.AgentState, req.StateSource, req.AttentionAt, req.AgentSessionId, req.AgentKind, req.Notice);
                    BroadcastEvent(new SessionEvent("upsert", Session: updated));
                    return updated;
                }
                case "notify":
                {
                    var req = request.Get<NotifyRequest>();
                    var updated = Get(req.Id).Notify(req.Message, req.Attention);
                    BroadcastEvent(new SessionEvent("upsert", Session: updated));
                    return updated;
                }
                case "restart-exited":
                case "restart":
                {
                    var restart = request.Get<RestartRequest>();
                    var id = restart.Id;
                    _restarting[id] = 0;
                    try
                    {
                        _sessions.TryGetValue(id, out var old);
                        _history.TryGetValue(id, out var historic);
                        var previousInfo = old?.Info ?? historic ?? throw new KeyNotFoundException($"Session '{id}' does not exist");
                        var expected = restart.ExpectedExit;
                        if ((request.Action == "restart-exited" && (old is null || previousInfo.State != SessionStates.Exited || expected is null))
                            || (expected is not null && expected != new RunningProcess(id, previousInfo.Pid, previousInfo.CreatedAt)))
                        {
                            throw new HostCodedException(ErrorCodes.SessionChanged, "The selected process was replaced.");
                        }
                        var validSpec = Validate(previousInfo.Launch);
                        var resumeArguments = string.Equals(restart.Mode, "resume", StringComparison.OrdinalIgnoreCase)
                            ? AgentResume.Arguments(validSpec.ResumeArguments, previousInfo.AgentSessionId) : null;
                        var spawnSpec = resumeArguments is not null ? validSpec with { Arguments = resumeArguments } : validSpec;
                        await ProxyGuard.VerifyAsync(spawnSpec, _stopping.Token);
                        // Output saved before a reboot or a host restart comes back above the new output.
                        var previousOutput = old is null && historic?.RestoredFromState == true ? LoadScrollback(id) : null;
                        if (old is not null) await old.ReleaseAsync();
                        var replacement = await SpawnAsync(spawnSpec, validSpec, previousOutput, previousInfo);
                        _sessions[id] = replacement;
                        _history.TryRemove(id, out _);
                        BroadcastEvent(new SessionEvent("upsert", Session: replacement.Info));
                        return replacement.Info;
                    }
                    finally { _restarting.TryRemove(id, out _); }
                }
                default: throw new InvalidOperationException($"Unknown action '{request.Action}'");
            }
        }
        finally { MarkDirty(); SaveState(); _management.Release(); }
    }

    private async Task<HostedSession> SpawnAsync(LaunchSpec spec, LaunchSpec? persistedSpec = null, byte[]? previousOutput = null, SessionInfo? carried = null)
    {
        // Unix fork succeeds before exec reports a missing program. Resolve and check before creating a PTY
        // so create/restart return an error rather than a misleading successful session.
        var executable = OperatingSystem.IsWindows() ? spec.Executable : ResolveUnixExecutable(spec);
        var spawnEnv = BuildSpawnEnvironment(spec, pipeName);
        var (spawnArgs, preparedEnv) = ShellIntegration.Prepare(executable, spec.Arguments.ToArray(), spawnEnv);
        // Porta.Pty's spawn executes native setup synchronously. Keep it off the accept/read continuation.
        var pty = await Task.Run(() => PtyProvider.SpawnAsync(new PtyOptions
        {
            App = executable, CommandLine = spawnArgs, Cwd = spec.WorkingDirectory,
            Environment = preparedEnv,
            Cols = spec.Columns, Rows = spec.Rows, Name = "xterm-256color", UseAsyncIo = true, VerbatimCommandLine = false
        }, default));
        var stored = persistedSpec ?? spec;
        log.Write($"created {stored.Id} pid={pty.Pid} executable={stored.Executable}");
        return new HostedSession(stored, pty, replayLimit, log, OnSessionChanged, previousOutput, carried);
    }

    private static Dictionary<string, string> BuildSpawnEnvironment(LaunchSpec spec, string pipeName)
    {
        var env = new Dictionary<string, string>(spec.Environment, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        ProxyGuard.Apply(env);
        if (!string.IsNullOrWhiteSpace(spec.Id) && !env.ContainsKey("TERMFOLD_SESSION_ID"))
        {
            env["TERMFOLD_SESSION_ID"] = spec.Id;
        }
        if (!env.ContainsKey("TERMFOLD_PIPE"))
        {
            env["TERMFOLD_PIPE"] = pipeName;
        }
        // Antigravity CLI recognises terminals by name and takes this one for the legacy console, so it prints
        // its file links as plain text. This is its own switch: the generic FORCE_HYPERLINK would also put
        // escape sequences into output that other tools write to files and pipes.
        const string agyLinks = "AGY_CLI_FORCE_OSC8";
        if (!env.ContainsKey(agyLinks) && System.Environment.GetEnvironmentVariable(agyLinks) is null)
        {
            env[agyLinks] = "1";
        }
        // Agent hooks call "termfold": make the CLI next to this host reachable even where the installer's
        // PATH entry is missing (portable copies, a PATH change the parent process has not seen yet).
        if (CliDirectory is { } cli && !env.ContainsKey("PATH"))
        {
            var inherited = System.Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!inherited.Split(Path.PathSeparator).Any(entry => PathEquals(entry, cli)))
                env["PATH"] = cli + Path.PathSeparator + inherited;
        }
        return env;
    }

    private static readonly string? CliDirectory = FindCliDirectory();
    private static string? FindCliDirectory()
    {
        try
        {
            var cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cli"));
            return File.Exists(Path.Combine(cli, OperatingSystem.IsWindows() ? "termfold.exe" : "termfold")) ? cli : null;
        }
        catch (Exception) { return null; }
    }
    private static bool PathEquals(string a, string b)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a.Trim())), Path.TrimEndingDirectorySeparator(b),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }

    private async Task ServeEventsAsync(string requestId, StreamReader reader, Func<Message, CancellationToken, Task> send, bool summary)
    {
        SessionEvent Current() => new("snapshot", Sessions: summary ? Snapshot().Select(Summary).ToArray() : Snapshot());
        var subscriberId = Guid.NewGuid().ToString("N");
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        // Subscription pipes are one-way after the handshake. Notice EOF even when idle.
        async Task WatchDisconnectAsync()
        {
            try { await reader.ReadAsync(new char[1].AsMemory(), ended.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            finally { ended.Cancel(); }
        }
        var mailbox = new EventMailbox();
        _eventSubscribers[subscriberId] = mailbox;
        var watch = WatchDisconnectAsync();
        try
        {
            await send(Message.Create(requestId, "ok", true), ended.Token);
            await send(Message.Create(null, "event", Current()), ended.Token);
            while (!ended.IsCancellationRequested)
            {
                var ev = await mailbox.NextAsync(ended.Token) ?? Current();
                await send(Message.Create(null, "event", ev), ended.Token);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is OperationCanceledException && ended.IsCancellationRequested) { }
        finally
        {
            _eventSubscribers.TryRemove(subscriberId, out _);
            ended.Cancel();
            await watch;
        }
    }

    /// <summary>What a list shows: no arguments, environment or launch details, which also keeps a large snapshot small.</summary>
    internal static SessionInfo Summary(SessionInfo info) => info with
    {
        Arguments = [],
        OscTitle = Shorten(info.OscTitle),
        Notice = Shorten(info.Notice),
        Launch = new LaunchSpec { Id = info.Id, Name = "", Executable = "", WorkingDirectory = "" }
    };

    private static string? Shorten(string? text) => text is { Length: > 80 } ? text[..79] + "…" : text;

    private static string ResolveUnixExecutable(LaunchSpec spec)
    {
        if (OperatingSystem.IsWindows()) return spec.Executable;
        var cwd = Path.GetFullPath(spec.WorkingDirectory);
        var hasSeparator = spec.Executable.Contains('/');
        // An explicit empty PATH is meaningful: its empty entry searches the child's working directory.
        // Missing PATH inherits the host, as do the other unspecified environment variables in Porta.Pty.
        var path = spec.Environment.TryGetValue("PATH", out var suppliedPath)
            ? suppliedPath : System.Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin";
        var candidates = hasSeparator
            ? new[] { Path.GetFullPath(spec.Executable, cwd) }
            : path.Split(':').Select(entry => Path.GetFullPath(Path.Combine(entry, spec.Executable), cwd));
        string? denied = null;
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate)) continue;
            var mode = File.GetUnixFileMode(candidate);
            if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                return candidate;
            denied ??= candidate;
        }
        if (denied is not null) throw new UnauthorizedAccessException($"Executable '{denied}' has no execute permission.");
        throw new FileNotFoundException($"Executable '{spec.Executable}' was not found in the launch working directory or PATH.", spec.Executable);
    }

    private static LaunchSpec Validate(LaunchSpec spec)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.Executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.WorkingDirectory);
        if (!Directory.Exists(spec.WorkingDirectory)) throw new DirectoryNotFoundException($"Working directory '{spec.WorkingDirectory}' does not exist");
        HostedSession.ValidateSize(spec.Columns, spec.Rows);
        if (spec.Arguments is null || spec.Environment is null) throw new ArgumentException("Arguments and Environment must be supplied");
        if (spec.Arguments.Any(a => a is null || a.Contains('\0')) || spec.Executable.Contains('\0')) throw new ArgumentException("Arguments/executable contain null characters");
        if (spec.ResumeArguments?.Any(a => a is null || a.Contains('\0')) == true) throw new ArgumentException("Resume arguments contain null characters");
        if (spec.Environment.Any(e => string.IsNullOrEmpty(e.Key) || e.Key.Contains('=') || e.Key.Contains('\0') || e.Value is null || e.Value.Contains('\0')))
            throw new ArgumentException("Invalid environment entry");
        return spec with { Id = string.IsNullOrWhiteSpace(spec.Id) ? Guid.NewGuid().ToString("N") : spec.Id, WorkingDirectory = Path.GetFullPath(spec.WorkingDirectory) };
    }
}
