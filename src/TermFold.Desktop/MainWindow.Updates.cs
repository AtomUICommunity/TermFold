using System.Diagnostics;
using System.Text.Json;
using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly UpdateCoordinator _updates = new();
    private UpdateDownloadWindow? _downloadWindow;
    private bool _installing;
    private bool _checkingUpdates;

    private static string UpdatesRoot => Path.Combine(Program.DataDirectory, "Updates");

    private void InitializeUpdates()
    {
        _updates.Changed += () => Dispatcher.UIThread.Post(() => { UpdateUpdateChip(); _downloadWindow?.Refresh(); });
        CleanupStaleUpdateFolders();
        UpdateUpdateChip();
        // The payload is hashed again before it is offered, off the UI thread.
        _ = Guard(async () => { await _updates.RestoreAsync(); UpdateUpdateChip(); });
    }

    /// <summary>Tells a waiting updater that this build works, and prunes the backup of the one before.</summary>
    private static async Task ReportUpdateReadyAsync()
    {
        try
        {
            await Task.Run(() => UpdateRunner.SignalReady(UpdatesRoot));
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Reporting update readiness failed");
        }
    }

    /// <summary>Deletes updater copies and installers from earlier runs; a verified payload is kept.</summary>
    private void CleanupStaleUpdateFolders()
    {
        try
        {
            if (!Directory.Exists(UpdatesRoot)) return;
            var keep = _updates.State.Directory;
            foreach (var directory in Directory.EnumerateDirectories(UpdatesRoot))
            {
                if (keep is not null && UpdatePathEquals(directory, keep)) continue;
                // Install folders of the current format hold the only backup of the previous build. They are
                // pruned after a later successful start; this limit catches the ones an aborted update left.
                var name = Path.GetFileName(directory);
                var holdsBackup = name.Length == 40 && name.StartsWith("install-", StringComparison.Ordinal);
                if (Directory.GetLastWriteTimeUtc(directory) > DateTime.UtcNow - (holdsBackup ? TimeSpan.FromDays(14) : TimeSpan.FromMinutes(10)))
                {
                    continue;
                }
                try
                {
                    InstallFiles.RequireUnlinked(directory);
                    Directory.Delete(directory, true);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Serilog.Log.Debug(ex, "A stale update directory stayed in place"); }
            }
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Cleaning update directories failed"); }
    }

    private static bool UpdatePathEquals(string left, string right) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // ---------------------------------------------------------------- status bar

    internal void UpdateUpdateChip()
    {
        SetUpdateIconSpinning("CheckUpdatesButton", _checkingUpdates || _updates.Stage == UpdateStage.Downloading);
        if (this.FindControl<Button>("UpdateChip") is not { } chip) return;
        var version = _updates.State.Version;
        switch (_updates.Stage)
        {
            case UpdateStage.Available:
                chip.Content = Localization.Strings.F("Updates.ChipAvailable", version ?? ""); chip.ButtonType = ButtonType.Primary;
                ToolTip.SetTip(chip, Localization.Strings.F("Updates.ChipAvailableTip", version ?? "", UpdateDownloadWindow.Size(_updates.State.Size)));
                break;
            case UpdateStage.ManualDownload:
                chip.Content = Localization.Strings.F("Updates.ChipAvailable", version ?? ""); chip.ButtonType = ButtonType.Primary;
                ToolTip.SetTip(chip, Localization.Strings.F("Updates.ManualNotice", version ?? ""));
                break;
            case UpdateStage.Downloading:
                var percent = (_updates.Progress?.Fraction ?? 0) * 100;
                chip.Content = Localization.Strings.F("Updates.ChipDownloading", percent); chip.ButtonType = ButtonType.Link;
                ToolTip.SetTip(chip, Localization.Strings.T("Updates.ChipDownloadingTip"));
                break;
            case UpdateStage.Ready:
                chip.Content = Localization.Strings.F("Updates.ChipReady", version ?? ""); chip.ButtonType = ButtonType.Primary;
                ToolTip.SetTip(chip, Localization.Strings.F("Updates.ChipReadyTip", version ?? ""));
                break;
            case UpdateStage.Failed:
                chip.Content = Localization.Strings.T("Updates.ChipFailed"); chip.ButtonType = ButtonType.Link; chip.IsDanger = true;
                ToolTip.SetTip(chip, _updates.Error ?? Localization.Strings.T("Updates.ChipFailedTip"));
                break;
            default:
                chip.IsVisible = false; return;
        }
        if (_updates.Stage != UpdateStage.Failed)
        {
            chip.IsDanger = false;
        }
        chip.IsVisible = true;
    }

    /// <summary>Spins a status-bar button's icon while the work it stands for is running.</summary>
    private void SetUpdateIconSpinning(string buttonName, bool spinning) =>
        Motion.Spin(this.FindControl<Button>(buttonName), AtomUI.Icons.AntDesign.AntDesignIconKind.SyncOutlined, spinning);

    private async void UpdateChipClick(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        switch (_updates.Stage)
        {
            case UpdateStage.Downloading:
                ShowDownloadWindow();
                break;
            case UpdateStage.Ready:
                await OfferInstallAsync();
                break;
            case UpdateStage.Available:
                StartBackgroundDownload();
                break;
            case UpdateStage.ManualDownload:
                await OpenReleasePageAsync();
                break;
            case UpdateStage.Failed:
                if (_updates.State.Version is not null && _updates.State.HasVerifiedPayload(AppVersion.Current)) await OfferInstallAsync();
                else if (await ConfirmAsync(Localization.Strings.T("Updates.ChipFailed"), Localization.Strings.F("Updates.RetryPrompt", _updates.Error ?? Localization.Strings.T("Updates.DownloadIncomplete")))) BeginDownload();
                break;
        }
    });

    // ---------------------------------------------------------------- check / download

    /// <summary>Startup checks only light up the status bar; manual checks open the dialog.</summary>
    private async Task CheckForUpdatesAsync(bool startup = true)
    {
        if (Program.VerifyMode || _checkingUpdates) return;
        var settings = UpdateSettings.Load();
        if (startup && !settings.CheckOnStartup) return;
        _checkingUpdates = true;
        SetUpdateIconSpinning("CheckUpdatesButton", true);
        try
        {
            var stage = await _updates.CheckAsync(manual: !startup);
            if (!startup)
            {
                if (stage == UpdateStage.Idle) Notice(Localization.Strings.F("Updates.NoUpdates", AppVersion.Current));
                else if (stage == UpdateStage.Failed) await ConfirmAsync(Localization.Strings.T("Updates.VersionTitle"), Localization.Strings.F("Updates.CheckFailed", _updates.Error ?? Localization.Strings.T("Updates.UnknownError")));
                else if (stage == UpdateStage.Available) StartBackgroundDownload();
                else if (stage == UpdateStage.ManualDownload)
                {
                    Notice(() => Localization.Strings.F("Updates.ManualNotice", _updates.State.Version ?? ""),
                        () => Localization.Strings.T("Updates.OpenReleasePage"), OpenReleasePageAsync, persist: true);
                }
                return;
            }
            if (stage == UpdateStage.Available)
            {
                // Auto-download stays silent: the status bar shows the progress.
                if (settings.AutoDownload) BeginDownload(showWindow: false);
                else UpdateUpdateChip();
            }
        }
        catch when (startup) { /* Startup checks are best-effort. */ }
        finally { _checkingUpdates = false; SetUpdateIconSpinning("CheckUpdatesButton", _updates.Stage == UpdateStage.Downloading); }
    }

    /// <summary>
    /// A click on the update icon or the status-bar chip already says "update": download in the background
    /// without asking. The status bar shows the progress; installing still asks first.
    /// </summary>
    private void StartBackgroundDownload()
    {
        if (_updates.State.Version is not { } version) return;
        BeginDownload(showWindow: false);
        Notice(() => Localization.Strings.F("Updates.DownloadingNotice", version, UpdateDownloadWindow.Size(_updates.State.Size)),
            () => Localization.Strings.T("Updates.ViewProgressBtn"), () => { ShowDownloadWindow(); return Task.CompletedTask; });
    }

    /// <summary>A newer version exists, but this copy cannot install it by itself (macOS, portable Linux).</summary>
    private async Task OpenReleasePageAsync()
    {
        if (_updates.Available is { } update)
        {
            await Launcher.LaunchUriAsync(new Uri(update.ReleasePage));
        }
    }

    private void BeginDownload(bool showWindow = true)
    {
        if (_updates.State.Version is not { } version) return;
        if (showWindow) ShowDownloadWindow();
        _ = DownloadAsync();
    }

    private async Task DownloadAsync()
    {
        var ready = await _updates.DownloadAsync();
        if (!ready) return;
        DownloadCompleted();
    }

    private void DownloadCompleted()
    {
        UpdateUpdateChip();
        if (_downloadWindow is { IsVisible: true } window)
        {
            window.Refresh();
            return;
        }
        if (_updates.State.Version is not { } version) return;
        Notice(() => Localization.Strings.F("Updates.VerifiedNotice", version), () => Localization.Strings.T("Updates.InstallBtn"), OfferInstallAsync, persist: true);
    }

    private void ShowDownloadWindow()
    {
        if (_downloadWindow is not null)
        {
            if (!_downloadWindow.IsVisible) _downloadWindow.Show(this);
            _downloadWindow.Refresh();
            _downloadWindow.Activate();
            return;
        }
        var window = _downloadWindow = new UpdateDownloadWindow(_updates);
        IReadOnlySet<RunningProcess>? reviewed = null;
        var revision = 0;
        async Task ReviewAsync(string? error = null)
        {
            var request = ++revision;
            reviewed = null;
            window.SetReview(error, false, skippable: !_installing);
            try
            {
                var snapshot = RunningProcess.Capture(await _client.ListAsync());
                if (request != revision || !window.IsVisible || _updates.Stage != UpdateStage.Ready) return;
                reviewed = snapshot;
                var warning = snapshot.Count == 0 ? null : Localization.Strings.F("Updates.InstallRunningNote", snapshot.Count);
                window.SetReview(string.Join("\n", new[] { error, warning }.Where(s => !string.IsNullOrEmpty(s))), true);
            }
            catch (Exception ex)
            {
                if (request == revision && window.IsVisible && _updates.Stage == UpdateStage.Ready)
                    window.SetReview(Localization.Strings.FormatError(ex), true, retry: true);
            }
        }
        window.ReviewRequested += () => _ = ReviewAsync();
        window.InstallRequested += async () =>
        {
            if (_installing || _updates.Stage != UpdateStage.Ready || !window.IsVisible) return;
            if (reviewed is not { } confirmed) { await ReviewAsync(); return; }
            if (!_updates.State.HasVerifiedPayload(AppVersion.Current)) { BeginDownload(); return; }
            _installing = true;
            window.SetReview(Localization.Strings.T("Updates.PreparingInstall"), false);
            try { await InstallAsync(confirmed); }
            catch (Exception ex)
            {
                if (window.IsVisible) await ReviewAsync(Localization.Strings.FormatError(ex));
                else ShowError(ex);
            }
            finally { _installing = false; }
        };
        _downloadWindow.Closed += (_, _) => _downloadWindow = null;
        _downloadWindow.Refresh();
        _downloadWindow.Show(this);
    }

    private void HideDownloadWindow()
    {
        _downloadWindow?.CloseForReal();
        _downloadWindow = null;
    }

    // ---------------------------------------------------------------- install

    private async Task OfferInstallAsync()
    {
        if (_installing) return;
        if (_downloadWindow is { IsVisible: true } window && _updates.Stage == UpdateStage.Ready)
        {
            window.Activate();
            return;
        }
        if (_updates.State.Version is null) { Notice(Localization.Strings.T("Updates.NoUpdateAvailable")); return; }
        if (!_updates.State.HasVerifiedPayload(AppVersion.Current)) { BeginDownload(); return; }
        var confirmed = RunningProcess.Capture(await _client.ListAsync());
        var running = confirmed.Count;
        if (running == 0)
        {
            await InstallAsync(confirmed);
            return;
        }
        var version = _updates.State.Version!;
        var dialog = new FormDialog(Localization.Strings.T("Updates.InstallConfirmTitle"));
        dialog.Note(Localization.Strings.F("Updates.InstallConfirmNote", version));
        dialog.Note(Localization.Strings.F("Updates.InstallRunningNote", running));
        var later = new Button { Content = Localization.Strings.T("Updates.Later"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        later.Click += (_, _) => dialog.Close(false);
        var skip = new Button { Content = Localization.Strings.T("Updates.Skip"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        skip.Click += (_, _) => { _updates.Skip(); dialog.Close(false); };
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(later); row.Children.Add(skip);
        dialog.Add(row);
        dialog.Actions(() => Task.CompletedTask, Localization.Strings.T("Updates.InstallBtn"));
        // Install after the dialog is closed, so no modal window is alive while the app exits.
        if (await dialog.ShowDialog<bool>(this)) await InstallAsync(confirmed);
    }

    /// <summary>Prepares the updater copy, then hands control to it and exits.</summary>
    private async Task InstallAsync(IReadOnlySet<RunningProcess> confirmed)
    {
        // Outside Windows the payload is a system package.
        if (!OperatingSystem.IsWindows() && _updates.State.Kind != "zip")
        {
            if (_updates.State.Path is not { } package || !File.Exists(package))
                throw new FileNotFoundException(Localization.Strings.T("Updates.PackageMissing"));
            var channel = UpdateSettings.Load().Channel;
            await Task.Run(() => _updates.State.VerifyForInstall(AppVersion.Current, channel));
            await InstallLinuxPackageAsync(package, confirmed);
            return;
        }
        Notice(Localization.Strings.T("Updates.PreparingInstall"));
        // Everything that can fail is done while the terminals still run.
        var prepared = await PrepareInstallAsync();
        try
        {
            var ownHost = (await _client.GetHostInfoAsync()).ProcessId;
            await Task.Run(() => UpdateRunner.RequireNoOccupants(prepared.Plan.InstallDirectory, ownHost));
            await RequireHostShutdownAsync(confirmed);
        }
        catch
        {
            DiscardInstallFolder(prepared);
            throw;
        }
        Process.Start(new ProcessStartInfo(prepared.RunnerPath)
        {
            WorkingDirectory = Path.GetDirectoryName(prepared.RunnerPath), UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "--apply-update", prepared.PlanFile }
        });
        _quitting = true; // Allow Close() even when close-to-tray is on.
        Close();
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime lifetime)
            lifetime.Shutdown();
    }

    private async Task InstallLinuxPackageAsync(string package, IReadOnlySet<RunningProcess> confirmed)
    {
        var (tool, args, manualCmd) = ResolveLinuxPackageInstallCommand(package);
        var progressDialog = new FormDialog(Localization.Strings.T("Updates.LinuxInstallingTitle"), 480);
        progressDialog.Note(Localization.Strings.F("Updates.LinuxInstallingNote", Path.GetFileName(package)));
        var bar = new Avalonia.Controls.ProgressBar { IsIndeterminate = true, Minimum = 0, Maximum = 100, Height = 6 };
        progressDialog.Add(bar);
        progressDialog.Show(this);

        string? errorDetail = null;
        try
        {
            var pkexecPath = File.Exists("/usr/bin/pkexec") ? "/usr/bin/pkexec" : "pkexec";
            var start = new ProcessStartInfo(pkexecPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add(tool);
            foreach (var arg in args) start.ArgumentList.Add(arg);

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Unable to start pkexec.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var stderr = (await stderrTask).Trim();
            var stdout = (await stdoutTask).Trim();
            if (process.ExitCode == 0)
            {
                progressDialog.Close(true);
                // Asked for only now: declining the password prompt must not cost any running task.
                if (await TryShutdownHostAsync(confirmed) is { } blocked)
                {
                    Notice(() => Localization.Strings.T("Updates.RestartLater") + " " + Localization.Strings.T(blocked), true);
                    return;
                }
                var relaunchPath = File.Exists("/opt/termfold/TermFold")
                    ? "/opt/termfold/TermFold"
                    : Environment.ProcessPath;
                _quitting = true;
                Close();
                // The new process exits at once if this one still holds the single-instance lock.
                SingleInstance.Release();
                if (!string.IsNullOrWhiteSpace(relaunchPath) && File.Exists(relaunchPath))
                {
                    Process.Start(new ProcessStartInfo(relaunchPath) { UseShellExecute = false });
                }
                if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime lifetime)
                    lifetime.Shutdown();
                return;
            }
            errorDetail = !string.IsNullOrWhiteSpace(stderr)
                ? stderr
                : (!string.IsNullOrWhiteSpace(stdout) ? stdout : $"exit code {process.ExitCode}");
        }
        catch (Exception ex)
        {
            errorDetail = ex.Message;
        }
        finally
        {
            if (progressDialog.IsVisible) progressDialog.Close(false);
        }

        // Fallback: keep the window open and show the exact manual install command + open folder button.
        var fallback = new FormDialog(Localization.Strings.T("Updates.LinuxInstallFailedTitle"), 540);
        fallback.Note(Localization.Strings.F("Updates.LinuxInstallFailedNote", errorDetail ?? ""));
        var cmdBox = fallback.Text(Localization.Strings.T("Updates.LinuxManualCmdLabel"), manualCmd);
        cmdBox.IsReadOnly = true;
        var copyBtn = new Button { Content = Localization.Strings.T("Updates.CopyCommand"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        copyBtn.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, manualCmd);
            Notice(Localization.Strings.T("Updates.CommandCopied"));
        };
        var openDirBtn = new Button { Content = Localization.Strings.T("Updates.OpenDownloadDir"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        openDirBtn.Click += (_, _) =>
        {
            var dir = Path.GetDirectoryName(package);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { dir } });
        };
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(copyBtn);
        row.Children.Add(openDirBtn);
        fallback.Add(row);
        fallback.Actions(() => Task.CompletedTask, Localization.Strings.T("Dialog.Close"));
        await fallback.ShowDialog<bool>(this);
    }

    private static (string Tool, string[] Args, string ManualCommand) ResolveLinuxPackageInstallCommand(string package)
    {
        var quoted = $"\"{package.Replace("\"", "\\\"")}\"";
        if (package.EndsWith(".pkg.tar.zst", StringComparison.OrdinalIgnoreCase))
            return ("/usr/bin/pacman", ["-U", "--noconfirm", package], $"sudo pacman -U {quoted}");
        if (package.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase))
        {
            return File.Exists("/usr/bin/dnf")
                ? ("/usr/bin/dnf", ["install", "-y", package], $"sudo dnf install -y {quoted}")
                : ("/usr/bin/rpm", ["-Uvh", package], $"sudo rpm -Uvh {quoted}");
        }
        return File.Exists("/usr/bin/apt-get")
            ? ("/usr/bin/apt-get", ["install", "-y", package], $"sudo apt install -y {quoted}")
            : ("/usr/bin/dpkg", ["-i", package], $"sudo dpkg -i {quoted}");
    }

    internal sealed record PreparedUpdate(UpdateInstallPlan Plan, string PlanFile, string RunnerPath);

    /// <summary>
    /// Writes the install plan and copies the app into the update directory so the updater can run
    /// while the installation is being replaced. Returns the plan; verification reuses it as a dry run.
    /// </summary>
    internal async Task<PreparedUpdate> PrepareInstallAsync(bool dryRun = false)
    {
        var version = _updates.State.Version ?? throw new InvalidOperationException(Localization.Strings.T("Updates.NoInstallable"));
        var kind = _updates.State.Kind ?? "zip";
        var payload = _updates.State.Path;
        if (payload is null || !File.Exists(payload)) throw new FileNotFoundException(Localization.Strings.T("Updates.PackageMissing"));
        var workRoot = Path.Combine(UpdatesRoot, $"install-{Guid.NewGuid():N}");
        var runnerDirectory = Path.Combine(workRoot, "runner");
        Directory.CreateDirectory(runnerDirectory);
        var plan = new UpdateInstallPlan
        {
            Version = version,
            Kind = kind,
            InstallDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
            PayloadPath = payload,
            InstallerPath = kind == "installer" ? payload : null,
            StagingDirectory = Path.Combine(workRoot, "staging"),
            BackupDirectory = Path.Combine(workRoot, "backup"),
            ExecutableName = OperatingSystem.IsWindows() ? "TermFold.exe" : "TermFold",
            ParentProcessId = Environment.ProcessId,
            LogPath = Path.Combine(Program.DataDirectory, "logs", "updater.log")
        };
        plan.Validate();
        var planFile = Path.Combine(workRoot, "plan.json");
        var runnerPath = Path.Combine(runnerDirectory, plan.ExecutableName);
        if (dryRun) { Directory.Delete(workRoot, true); return new(plan, planFile, runnerPath); }
        var prepared = new PreparedUpdate(plan, planFile, runnerPath);
        try
        {
            var channel = UpdateSettings.Load().Channel;
            await Task.Run(() =>
            {
                _updates.State.VerifyForInstall(AppVersion.Current, channel);
                UpdateRunner.PreparePayload(plan);
                InstallFiles.CopyOwned(plan.InstallDirectory, runnerDirectory);
                File.WriteAllText(planFile, System.Text.Json.JsonSerializer.Serialize(plan, DesktopJsonContext.Instance.UpdateInstallPlan));
            });
            return prepared;
        }
        catch (Exception ex)
        {
            DiscardInstallFolder(prepared);
            throw new InvalidOperationException(UpdateRunner.FormatError(ex), ex);
        }
    }

    /// <summary>Removes a prepared folder that was never handed to the updater. It holds copies only.</summary>
    private static void DiscardInstallFolder(PreparedUpdate prepared)
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(prepared.PlanFile)!, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Serilog.Log.Warning(ex, "A prepared update folder stayed in place");
        }
    }

    // ---------------------------------------------------------------- settings dialog

    private async void CheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        if (_updates.Stage is UpdateStage.Available or UpdateStage.Downloading or UpdateStage.Ready)
        {
            UpdateChipClick(sender, e);
            return;
        }
        await Guard(() => CheckForUpdatesAsync(false));
    }

    private async void UpdatesClick(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var settings = UpdateSettings.Load();
        var dialog = new FormDialog(Localization.Strings.T("Updates.VersionTitle"));
        dialog.Note(Localization.Strings.F("Updates.CurrentVerNote", AppVersion.Current));
        var channel = dialog.Select(Localization.Strings.T("Updates.ChannelLabel"), new[] { Localization.Strings.T("Updates.ChannelStable"), Localization.Strings.T("Updates.ChannelPreview") }, settings.Channel == "preview" ? 1 : 0);
        var startup = dialog.Check(Localization.Strings.T("Updates.CheckOnStartup"), settings.CheckOnStartup);
        var auto = dialog.Check(Localization.Strings.T("Updates.AutoDownload"), settings.AutoDownload);
        dialog.Note(Localization.Strings.T("Updates.DownloadPolicy"));
        dialog.Note(Localization.Strings.T("Updates.ChannelNote"));
        var check = new Button { Content = Localization.Strings.T("Updates.CheckNow"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        check.Click += async (_, _) => await Guard(async () =>
        {
            Apply(channel, startup, auto);
            dialog.Close(true); await CheckForUpdatesAsync(false);
        });
        var installNow = new Button { Content = Localization.Strings.T("Updates.InstallNow"), ButtonType = ButtonType.Primary, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, IsVisible = _updates.Stage == UpdateStage.Ready };
        installNow.Click += async (_, _) => { dialog.Close(true); await Guard(OfferInstallAsync); };
        dialog.Add(installNow);
        dialog.Add(check);
        dialog.Actions(() => { Apply(channel, startup, auto); return Task.CompletedTask; });
        await dialog.ShowDialog<bool>(this);

        void Apply(ChoiceField channelBox, CheckBox startupBox, CheckBox autoBox)
        {
            settings.Channel = channelBox.SelectedIndex == 1 ? "preview" : "stable";
            settings.CheckOnStartup = startupBox.IsChecked == true;
            settings.AutoDownload = autoBox.IsChecked == true;
            settings.Save();
        }
    });

    // ---------------------------------------------------------------- verification hooks

    /// <summary>
    /// Verification only: pretends a channel check found <paramref name="version"/> and, when a payload
    /// is supplied, that it already passed the SHA256 check. Never touches the network.
    /// </summary>
    internal void SimulateUpdate(string version, long size, string? payloadPath, UpdateStage stage = UpdateStage.Ready)
    {
        var asset = new UpdateAsset
        {
            Runtime = "win-x64", FileName = $"TermFold-{version}-win-x64.zip", Size = size,
            Url = $"https://github.com/{UpdateService.Repository}/releases/download/v{version}/TermFold-{version}-win-x64.zip",
            Sha256 = payloadPath is null ? new string('a', 64) : InstallFiles.Digest(payloadPath)
        };
        var update = new AvailableUpdate(new ChannelManifest { SchemaVersion = 1, Channel = "preview", Version = version }, asset);
        _updates.State.Channel = "preview";
        _updates.State.Kind = "zip";
        _updates.State.Path = payloadPath;
        _updates.State.Directory = payloadPath is null ? null : Path.GetDirectoryName(payloadPath);
        _updates.Simulate(update, stage, stage == UpdateStage.Downloading ? new UpdateProgress(size / 2, size, 1024 * 1024, TimeSpan.FromSeconds(30)) : null);
        UpdateUpdateChip();
    }

    internal UpdateStage UpdateStageForTest => _updates.Stage;
    internal UpdateDownloadWindow? DownloadWindowForTest => _downloadWindow;

    private async Task RequireHostShutdownAsync(IReadOnlySet<RunningProcess> confirmed)
    {
        if (await TryShutdownHostAsync(confirmed) is { } error)
            throw new InvalidOperationException(Localization.Strings.T(error));
    }

    /// <summary>Returns the localized error key, or null once the approved host has exited.</summary>
    private async Task<string?> TryShutdownHostAsync(IReadOnlySet<RunningProcess> confirmed)
    {
        await _refreshGate.WaitAsync();
        try
        {
            if (!await _client.ShutdownConfirmedAsync(confirmed)) return "Recovery.TasksChanged";
            _hostConnected = false;
            return null;
        }
        catch (TermFold.Sessions.SessionException ex) when (ex.Code == ErrorCodes.LegacyShutdown)
        {
            return "Recovery.LegacyShutdown";
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Shutting down the host failed");
            return "Recovery.ExitFailed";
        }
        finally { _refreshGate.Release(); }
    }
}
