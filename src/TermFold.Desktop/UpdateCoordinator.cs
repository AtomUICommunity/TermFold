namespace TermFold.Desktop;

internal enum UpdateStage
{
    Idle,
    Checking,
    Available,
    ManualDownload,
    Downloading,
    Ready,
    Failed
}

/// <summary>
/// Owns the update lifecycle (check → download → verified → install) so the window, the status bar
/// entry and the tray can all observe one state instead of driving the network themselves.
/// </summary>
internal sealed class UpdateCoordinator
{
    private readonly UpdateService _service;
    private CancellationTokenSource? _downloadCancellation;
    private Task<bool>? _download;

    internal UpdateCoordinator(UpdateService? service = null, UpdateState? state = null)
    {
        _service = service ?? new UpdateService();
        State = state ?? UpdateState.Load();
    }

    public event Action? Changed;

    public UpdateState State { get; }
    public UpdateStage Stage { get; private set; } = UpdateStage.Idle;
    public AvailableUpdate? Available { get; private set; }
    public UpdateProgress? Progress { get; private set; }
    public string? Error { get; private set; }
    public static string CurrentVersion => AppVersion.Current;
    public bool IsDownloading => Stage == UpdateStage.Downloading;

    /// <summary>Restores a verified payload so "later" survives a restart.</summary>
    public async Task RestoreAsync()
    {
        // The payload's version is what is running now: the update finished, so reclaim the copy.
        State.ClearInstalled(CurrentVersion);
        if (State.Path is null || State.Manifest is null)
        {
            return;
        }
        try
        {
            var channel = UpdateSettings.Load().Channel;
            await Task.Run(() => State.VerifyForInstall(CurrentVersion, channel));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Ignoring invalid or stale cached update");
            return;
        }
        if (Stage != UpdateStage.Idle)
        {
            return;
        }
        Available = Rebuild();
        Progress = new UpdateProgress(State.Size, State.Size, 0, TimeSpan.Zero);
        Stage = UpdateStage.Ready;
    }

    private AvailableUpdate? Rebuild() => State is { Version: { } version, FileName: { } fileName, Url: { } url, Sha256: { } sha, Size: > 0 }
        ? new AvailableUpdate(
            State.Manifest!,
            new UpdateAsset { Runtime = Runtime(), FileName = fileName, Url = url, Sha256 = sha, Size = State.Size })
        : null;

    private static string Runtime() => UpdateService.RuntimeName();

    /// <summary>Checks the channel. A skipped version stays hidden until the user checks manually.</summary>
    public async Task<UpdateStage> CheckAsync(bool manual, CancellationToken cancellationToken = default)
    {
        if (Stage == UpdateStage.Downloading) return Stage;
        Stage = UpdateStage.Checking; Notify();
        try
        {
            var settings = UpdateSettings.Load();
            var update = await _service.CheckAsync(settings.Channel, cancellationToken);
            if (update is null)
            {
                Available = null;
                State.Version = null;
                State.Path = null;
                State.Manifest = null;
                State.SkipIfStale(CurrentVersion);
                State.Save();
                Stage = UpdateStage.Idle; Error = null; Notify();
                return Stage;
            }
            if (!manual && update.Manifest.Version == State.SkippedVersion)
            {
                Available = null; Stage = UpdateStage.Idle; Notify(); return Stage;
            }
            var samePendingPayload = State.Channel == settings.Channel && State.Version == update.Manifest.Version &&
                State.FileName == update.Asset.FileName && State.Sha256 == update.Asset.Sha256 && State.Size == update.Asset.Size &&
                await Task.Run(() => State.HasVerifiedPayload(CurrentVersion), cancellationToken);
            State.Channel = settings.Channel;
            State.Manifest = update.Manifest;
            State.Version = update.Manifest.Version;
            State.FileName = update.Asset.FileName;
            State.Url = update.Asset.Url;
            State.Sha256 = update.Asset.Sha256;
            State.Size = update.Asset.Size;
            State.Kind = update.Kind;
            Available = update;
            if (samePendingPayload)
            {
                Progress = new UpdateProgress(State.Size, State.Size, 0, TimeSpan.Zero);
                Stage = UpdateStage.Ready; Error = null; State.Save(); Notify(); return Stage;
            }
            // A newer version invalidates an older verified payload.
            State.Path = null; State.Directory = null; State.DownloadedAt = null;
            State.LastError = null; State.Save();
            Stage = update.ManualDownload ? UpdateStage.ManualDownload : UpdateStage.Available; Error = null; Notify();
            return Stage;
        }
        catch (OperationCanceledException) { Stage = UpdateStage.Idle; Notify(); return Stage; }
        catch (Exception ex)
        {
            Error = Localization.Strings.FormatError(ex); Stage = UpdateStage.Failed; Notify();
            return Stage;
        }
    }

    /// <summary>Starts (or joins) the background download. Returns true when the payload is verified.</summary>
    public Task<bool> DownloadAsync()
    {
        if (_download is { IsCompleted: false }) return _download;
        if (Available is null || Available.ManualDownload) { return Task.FromResult(false); }
        if (Stage == UpdateStage.Ready && State.HasVerifiedPayload(CurrentVersion)) return Task.FromResult(true);
        Progress = null;
        _downloadCancellation = new CancellationTokenSource();
        Stage = UpdateStage.Downloading; Error = null;
        // Persist the target folder so an interrupted transfer resumes and stale-folder cleanup keeps it.
        State.Directory = UpdateService.DownloadDirectory(Available!.Manifest.Version, Available.Asset.FileName);
        State.Save();
        Notify();
        var progress = new Progress<UpdateProgress>(value => { Progress = value; Notify(); });
        _download = DownloadCoreAsync(progress, _downloadCancellation.Token);
        return _download;
    }

    private async Task<bool> DownloadCoreAsync(IProgress<UpdateProgress> progress, CancellationToken cancellationToken)
    {
        try
        {
            var path = await _service.DownloadAsync(Available!, progress, cancellationToken, State.Directory);
            State.Path = path;
            State.Directory = Path.GetDirectoryName(path);
            State.DownloadedAt = DateTimeOffset.Now;
            State.Kind = Available!.Kind;
            State.LastError = null;
            State.Save();
            Progress = new UpdateProgress(State.Size, State.Size, 0, TimeSpan.Zero);
            Stage = UpdateStage.Ready; Notify();
            return true;
        }
        catch (OperationCanceledException)
        {
            Stage = UpdateStage.Available; Progress = null; Notify(); return false;
        }
        catch (Exception ex)
        {
            Error = Localization.Strings.FormatError(ex); State.LastError = Error; State.Save();
            Stage = UpdateStage.Failed; Notify(); return false;
        }
    }

    public void CancelDownload()
    {
        _downloadCancellation?.Cancel();
        _downloadCancellation = null;
    }

    /// <summary>Hides the version from automatic checks; a manual check still offers it.</summary>
    public void Skip()
    {
        if (Available is { } update) State.SkippedVersion = update.Manifest.Version;
        else if (State.Version is { } version) State.SkippedVersion = version;
        Discard();
    }

    /// <summary>Forgets the downloaded payload (for example after the user deletes it).</summary>
    public void Discard()
    {
        CancelDownload();
        State.RemoveDownload();
        State.Path = null; State.Directory = null; State.DownloadedAt = null; State.Save();
        Stage = UpdateStage.Idle; Progress = null; Available = null; Notify();
    }

    public void SetError(string message)
    {
        Error = message;
        State.LastError = message; State.Save();
        Stage = UpdateStage.Failed; Notify();
    }

    public void ClearError()
    {
        Error = null;
        if (Stage == UpdateStage.Failed) Stage = State.HasVerifiedPayload(CurrentVersion) ? UpdateStage.Ready : UpdateStage.Idle;
        Notify();
    }

    private void Notify() => Changed?.Invoke();

    /// <summary>Verification only: forces a stage so the UI can be exercised without the network.</summary>
    internal void Simulate(AvailableUpdate update, UpdateStage stage, UpdateProgress? progress)
    {
        Available = update;
        State.Version = update.Manifest.Version;
        State.FileName = update.Asset.FileName;
        State.Url = update.Asset.Url;
        State.Sha256 = update.Asset.Sha256;
        State.Size = update.Asset.Size;
        Progress = progress;
        Stage = stage;
        Notify();
    }
}
