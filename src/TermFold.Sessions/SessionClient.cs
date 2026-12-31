using System.Diagnostics;
using System.IO.Pipes;
using Porta.Pty;
using TermFold.Protocol;

namespace TermFold.Sessions;

public sealed record SessionClientOptions
{
    public string PipeName { get; init; } = Wire.DefaultPipeName;
    public string? HostExecutablePath { get; init; }
    public string LogPath { get; init; } = Wire.DefaultLogPath;
    public string? StatePath { get; init; }
    public bool ReplayEnabled { get; set; } = true;
    public bool LogEnabled { get; set; } = true;
    /// <summary>Keep each terminal's newest output on disk so it comes back after a reboot.</summary>
    public bool PersistScrollback { get; set; } = true;
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(20);
}

public sealed class SessionException(string message, string? code = null) : IOException(message) { public string? Code { get; } = code; }

/// <summary>Management calls use independent short pipes; AttachAsync creates an independently owned streaming connection.</summary>
public sealed class SessionClient : IDisposable
{
    private readonly SessionClientOptions _options;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _startup = new(1);
    private bool _disposed;
    private Process? _hostProcess;
    public int? HostProcessId { get; private set; }
    public SessionClient(SessionClientOptions? options = null)
    {
        _options = options ?? new();
        // Both the connect calls and the host launch have to agree on the same, platform-safe name.
        _pipeName = Wire.FitPipeName(_options.PipeName);
    }

    public void UpdateHostFlags(bool replayEnabled, bool logEnabled, bool? persistScrollback = null)
    {
        _options.ReplayEnabled = replayEnabled;
        _options.LogEnabled = logEnabled;
        if (persistScrollback.HasValue) _options.PersistScrollback = persistScrollback.Value;
    }

    private volatile bool _startupSuspended;

    public async Task SuspendStartupAsync()
    {
        _startupSuspended = true;
        await _startup.WaitAsync().ConfigureAwait(false);
        _startup.Release();
    }

    public void ResumeStartup() => _startupSuspended = false;

    private void CheckStartup()
    {
        if (_startupSuspended)
        {
            throw new SessionException("Host shutdown in progress.", ErrorCodes.HostStopping);
        }
    }

    public async Task EnsureHostAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _startup.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CheckStartup();
            if (await ProbeAsync(cancellationToken).ConfigureAwait(false)) return;
            CheckStartup();
            var executable = _options.HostExecutablePath ?? Path.Combine(AppContext.BaseDirectory, "host",
                OperatingSystem.IsWindows() ? "TermFold.SessionHost.exe" : "TermFold.SessionHost");
            executable = Path.GetFullPath(executable);
            if (!File.Exists(executable)) throw new SessionException($"Session host executable was not found: {executable}", ErrorCodes.HostNotFound);
            var start = new ProcessStartInfo
            {
                FileName = executable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? "dotnet" : executable,
                WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false, CreateNoWindow = true
            };
            // The background host must not inherit a caller's redirected stdout or stderr. Otherwise
            // shell automation waiting for EOF blocks until the session host has shut down.
            if (!OperatingSystem.IsWindows())
                start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            if (executable.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(executable);
            start.ArgumentList.Add("--pipe"); start.ArgumentList.Add(_pipeName);
            start.ArgumentList.Add("--log"); start.ArgumentList.Add(_options.LogPath);
            start.ArgumentList.Add("--state"); start.ArgumentList.Add(_options.StatePath ?? Wire.DefaultStatePath(_pipeName));
            start.ArgumentList.Add("--replay-enabled"); start.ArgumentList.Add(_options.ReplayEnabled.ToString());
            start.ArgumentList.Add("--log-enabled"); start.ArgumentList.Add(_options.LogEnabled.ToString());
            start.ArgumentList.Add("--persist-scrollback"); start.ArgumentList.Add(_options.PersistScrollback.ToString());
            // Keep the handle: when a later request finds the pipe closed, the exit code is the only
            // evidence of what the host did, and it costs nothing to have it at hand.
            var process = Process.Start(start) ?? throw new SessionException("Host process did not start", ErrorCodes.HostStartFailed);
            if (start.RedirectStandardOutput)
            {
                process.StandardInput.Close();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            _hostProcess?.Dispose(); _hostProcess = process;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.StartupTimeout);
            try
            {
                while (!await ProbeAsync(timeout.Token).ConfigureAwait(false))
                    await Task.Delay(75, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new SessionException($"Session host did not become ready. See log: {_options.LogPath}", ErrorCodes.HostTimeout);
            }
        }
        finally { _startup.Release(); }
    }

    public async Task<bool> ProbeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(250));
            var info = await RequestAsync<HostInfo>("ping", null, timeout.Token).ConfigureAwait(false);
            if (info.ProtocolVersion != Wire.ProtocolVersion) throw new SessionException($"Unsupported host protocol {info.ProtocolVersion}; expected {Wire.ProtocolVersion}", ErrorCodes.ProtocolMismatch);
            HostProcessId = info.ProcessId;
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        catch (TimeoutException) { return false; }
        catch (Exception ex) when (IsConnectionLoss(ex) && !cancellationToken.IsCancellationRequested) { return false; }
    }

    public Task<HostInfo> GetHostInfoAsync(CancellationToken cancellationToken = default) => RequestAsync<HostInfo>("ping", null, cancellationToken);

    /// <summary>Shuts down an older-protocol host without failing the protocol-version check.</summary>
    public async Task ShutdownIncompatibleHostAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var info = await RequestAsync<HostInfo>("ping", null, cancellationToken).ConfigureAwait(false);
        using var process = Process.GetProcessById(info.ProcessId);
        await RequestAsync<bool>("shutdown", null, cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.RequestTimeout);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        HostProcessId = null;
    }

    /// <summary>Does not start a host. Saves history, stops PTYs and waits for the existing process to exit.</summary>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (!await ProbeAsync(cancellationToken).ConfigureAwait(false)) return;
        await ShutdownCoreAsync(null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns false if a new or restarted process was not approved. Never downgrade to unconditional shutdown.</summary>
    public Task<bool> ShutdownConfirmedAsync(IReadOnlySet<RunningProcess> confirmed, CancellationToken cancellationToken = default) =>
        ShutdownCoreAsync(confirmed ?? throw new ArgumentNullException(nameof(confirmed)), cancellationToken);

    private async Task<bool> ShutdownCoreAsync(IReadOnlySet<RunningProcess>? confirmed, CancellationToken cancellationToken)
    {
        var info = await GetHostInfoAsync(cancellationToken).ConfigureAwait(false);
        if (confirmed is not null && !info.SupportsConfirmedShutdown)
            throw new SessionException("The running host cannot verify shutdown approval.", ErrorCodes.LegacyShutdown);
        using var process = Process.GetProcessById(info.ProcessId);
        if (confirmed is null)
            await RequestAsync<bool>("shutdown", null, cancellationToken).ConfigureAwait(false);
        else if (!await RequestAsync<bool>("shutdown-confirmed", new ShutdownRequest(info.ProcessId, confirmed.ToArray()), cancellationToken).ConfigureAwait(false))
            return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.RequestTimeout);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        HostProcessId = null;
        return true;
    }

    public async Task<IReadOnlyList<SessionInfo>> ListAsync(CancellationToken cancellationToken = default) =>
        await RequestAsync<SessionInfo[]>("list", null, cancellationToken).ConfigureAwait(false);
    /// <summary>
    /// Creates a session. A reset connection is recovered by looking the id up first: the request may have
    /// been applied even when the reply was lost, and resending blindly would report "already exists".
    /// </summary>
    public async Task<SessionInfo> CreateAsync(LaunchSpec spec, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(spec.Id)) spec = spec with { Id = Guid.NewGuid().ToString("N") };
        try { return await RequestAsync<SessionInfo>("create", spec, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (IsConnectionLoss(ex) && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            var existing = (await RequestAsync<SessionInfo[]>("list", null, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(session => session.Id == spec.Id);
            if (existing is not null) return existing;
            return await RequestAsync<SessionInfo>("create", spec, cancellationToken).ConfigureAwait(false);
        }
    }
    public Task<SessionInfo> StopAsync(string id, CancellationToken cancellationToken = default) => RequestAsync<SessionInfo>("stop", new SessionId(id), cancellationToken);
    public Task<SessionInfo> RestartExitedAsync(SessionInfo exited, CancellationToken cancellationToken = default) =>
        RequestAsync<SessionInfo>("restart-exited", new RestartRequest(exited.Id,
            ExpectedExit: new RunningProcess(exited.Id, exited.Pid, exited.CreatedAt)), cancellationToken);

    public Task<SessionInfo> RestartAsync(string id, string? mode = null, CancellationToken cancellationToken = default, RunningProcess? expected = null) => RequestAsync<SessionInfo>("restart", new RestartRequest(id, mode, expected), cancellationToken);
    public Task<SessionInfo> RenameAsync(string id, string name, string? titleSource = null, CancellationToken cancellationToken = default) => RequestAsync<SessionInfo>("rename", new RenameRequest(id, name, titleSource), cancellationToken);
    public Task<SessionInfo> SetStateAsync(string id, string agentState, string? stateSource = "hook", DateTimeOffset? attentionAt = null, CancellationToken cancellationToken = default) => RequestAsync<SessionInfo>("set-state", new SetStateRequest(id, agentState, stateSource, attentionAt), cancellationToken);
    /// <summary>Reports an agent's state together with its own session id and an optional message.</summary>
    public Task<SessionInfo> ReportAgentAsync(SetStateRequest report, CancellationToken cancellationToken = default) => RequestAsync<SessionInfo>("set-state", report, cancellationToken);
    public Task<SessionInfo> NotifyAsync(string id, string message, bool attention = false, CancellationToken cancellationToken = default) => RequestAsync<SessionInfo>("notify", new NotifyRequest(id, message, attention), cancellationToken);
    /// <summary>The last lines of a session's output as plain text.</summary>
    public Task<string> ReadAsync(string id, int lines = 50, CancellationToken cancellationToken = default) => RequestAsync<string>("read", new ReadRequest(id, lines), cancellationToken);
    /// <summary>Writes to a session's stdin without taking its single attachment slot.</summary>
    public Task<bool> WriteInputAsync(string id, byte[] data, CancellationToken cancellationToken = default) =>
        RequestAsync<bool>("write", new WriteInputRequest(id, data), cancellationToken);
    public Task<bool> CloseConfirmedAsync(string id, SessionInfo? expected, CancellationToken cancellationToken = default) =>
        RequestAsync<bool>("close-confirmed", new CloseRequest(id, expected is null ? null :
            new RunningProcess(expected.Id, expected.Pid, expected.CreatedAt), expected?.State == SessionStates.Running), cancellationToken);

    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => RequestAsync<bool>("delete", new SessionId(id), cancellationToken);

    public async Task<IPtyConnection> AttachAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        // Closing a previous pipe and the server observing EOF are concurrent. Absorb that small detach race.
        for (var attempt = 0; ; attempt++)
        {
            try { return await AttachCoreAsync(sessionId, cancellationToken).ConfigureAwait(false); }
            catch (SessionException ex) when (attempt < 20 && (ex.Code == ErrorCodes.AlreadyAttached || ex.Message == "Session already has an attached client"))
            { await Task.Delay(25, cancellationToken).ConfigureAwait(false); }
        }
    }

    private async Task<IPtyConnection> AttachCoreAsync(string sessionId, CancellationToken cancellationToken)
    {
        var transport = await OpenAttachmentAsync(sessionId, cancellationToken).ConfigureAwait(false);
        return new PipePtyConnection(transport, _options.RequestTimeout, token => OpenAttachmentAsync(sessionId, token));
    }

    private async Task<AttachmentTransport> OpenAttachmentAsync(string sessionId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pipe = NewPipe();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.RequestTimeout);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var reader = Wire.Reader(pipe);
            var writer = Wire.Writer(pipe);
            var id = Guid.NewGuid().ToString("N");
            await Wire.WriteAsync(writer, Message.Create(id, "attach", new SessionId(sessionId)), timeout.Token).ConfigureAwait(false);
            var reply = await Wire.ReadAsync(reader, timeout.Token).ConfigureAwait(false) ?? throw new SessionException("Host disconnected during attach", ErrorCodes.HostDisconnected);
            CheckReply(reply, id);
            return new AttachmentTransport(pipe, reader, writer, reply.Get<AttachResult>());
        }
        catch { pipe.Dispose(); throw; }
    }

    public async Task SubscribeEventsAsync(Func<SessionEvent, Task> onEvent, CancellationToken cancellationToken = default, bool summarySnapshot = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var (pipe, reader, writer) = await OpenEventSubscriptionAsync(summarySnapshot, cancellationToken).ConfigureAwait(false);
        using (pipe)
        using (reader)
        using (writer)
        {
            while (await Wire.ReadAsync(reader, cancellationToken).ConfigureAwait(false) is { } msg)
            {
                if (msg.Action != "event") throw new SessionException($"Unexpected event action '{msg.Action}'", ErrorCodes.UnexpectedResponse);
                await onEvent(msg.Get<SessionEvent>()).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Waits until the session reaches <paramref name="target"/>, ends, is removed, or the time is up.</summary>
    public async Task<WaitResult> WaitAsync(string id, string target, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout is { } limit)
        {
            stop.CancelAfter(limit);
        }
        WaitResult? result = null;
        try
        {
            await SubscribeEventsAsync(ev =>
            {
                result ??= SessionWait.Evaluate(ev, id, target);
                if (result is not null)
                {
                    stop.Cancel();
                }
                return Task.CompletedTask;
            }, stop.Token, summarySnapshot: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return result ?? new(WaitOutcome.TimedOut);
        }
        return result ?? new(WaitOutcome.Disconnected);
    }

    private async Task<(NamedPipeClientStream Pipe, StreamReader Reader, StreamWriter Writer)> OpenEventSubscriptionAsync(bool summarySnapshot, CancellationToken cancellationToken)
    {
        try { return await OpenEventSubscriptionOnceAsync(summarySnapshot, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (IsConnectionLoss(ex) && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            return await OpenEventSubscriptionOnceAsync(summarySnapshot, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<(NamedPipeClientStream Pipe, StreamReader Reader, StreamWriter Writer)> OpenEventSubscriptionOnceAsync(bool summarySnapshot, CancellationToken cancellationToken)
    {
        var pipe = NewPipe();
        try
        {
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectTimeout.CancelAfter(_options.RequestTimeout);
            await pipe.ConnectAsync(connectTimeout.Token).ConfigureAwait(false);
            var reader = Wire.Reader(pipe);
            var writer = Wire.Writer(pipe);
            var id = Guid.NewGuid().ToString("N");
            await Wire.WriteAsync(writer, Message.Create(id, "subscribe-events", new EventsRequest(summarySnapshot)), connectTimeout.Token).ConfigureAwait(false);
            var reply = await Wire.ReadAsync(reader, connectTimeout.Token).ConfigureAwait(false) ?? throw new SessionException($"Host disconnected during subscribe-events{HostState()}", ErrorCodes.HostDisconnected);
            CheckReply(reply, id);
            return (pipe, reader, writer);
        }
        catch { pipe.Dispose(); throw; }
    }

    private NamedPipeClientStream NewPipe() => new(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    /// <summary>Liveness of the host this client started, appended to connection failures as evidence.</summary>
    private string HostState()
    {
        var process = _hostProcess;
        if (process is null) return "";
        try
        {
            if (process.HasExited) return $"; host pid {process.Id} exited with code {process.ExitCode}";
            return $"; host pid {process.Id} is still running";
        }
        catch (Exception) { return ""; }
    }
    /// <summary>
    /// A dropped connection is not a coded failure: on Unix a management connect can land in the window
    /// where the host has just accepted and closed the previous socket (the host replaces its listener for
    /// every accept), and on any platform the host can go away mid-request. Callers recover by re-reading
    /// (reads) or by looking the id up before resending (create), so these are worth one more attempt.
    /// Coded errors - a real "already exists", a protocol mismatch - must never be retried.
    /// </summary>
    private static bool IsConnectionLoss(Exception ex) => ex switch
    {
        SessionException coded => coded.Code == ErrorCodes.HostDisconnected,
        IOException => true,
        _ => false
    };
    /// <summary>
    /// Read-only calls retry once on a reset connection: the host replaces its listener for every accepted
    /// connection, and on Unix a connect can land in the short window where the previous socket is being
    /// replaced (ECONNRESET). Repeating a read is always safe.
    /// </summary>
    private async Task<T> RequestAsync<T>(string action, object? payload, CancellationToken cancellationToken)
    {
        if (action is "create" or "restart" or "restart-exited")
        {
            CheckStartup();
        }
        try { return await RequestOnceAsync<T>(action, payload, cancellationToken).ConfigureAwait(false); }
        // A confirmed close is idempotent. The host accepts an absent ID and refuses a replacement
        // process under its management lock. Replay the original identity once after a lost reply.
        catch (Exception ex) when (action is "ping" or "list" or "read" or "close-confirmed" && IsConnectionLoss(ex) && !cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            return await RequestOnceAsync<T>(action, payload, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<T> RequestOnceAsync<T>(string action, object? payload, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.RequestTimeout);
        using var pipe = NewPipe();
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        using var reader = Wire.Reader(pipe);
        using var writer = Wire.Writer(pipe);
        var id = Guid.NewGuid().ToString("N");
        await Wire.WriteAsync(writer, Message.Create(id, action, payload), timeout.Token).ConfigureAwait(false);
        var reply = await Wire.ReadAsync(reader, timeout.Token).ConfigureAwait(false) ?? throw new SessionException($"Host disconnected before responding ({action}{HostState()})", ErrorCodes.HostDisconnected);
        CheckReply(reply, id);
        return reply.Get<T>();
    }

    internal static void CheckReply(Message reply, string id)
    {
        if (reply.Id != id) throw new SessionException("Response id does not match request", ErrorCodes.UnexpectedResponse);
        if (reply.Action == "error") throw new SessionException(reply.Error ?? "Host request failed", reply.Code);
        if (reply.Action != "ok") throw new SessionException($"Unexpected response '{reply.Action}'", ErrorCodes.UnexpectedResponse);
    }

    // Attachments own their own lifetime; disposing this management object never kills sessions or attachments.
    public void Dispose()
    {
        _disposed = true;
        _hostProcess?.Dispose();
        _hostProcess = null;
    }
}
