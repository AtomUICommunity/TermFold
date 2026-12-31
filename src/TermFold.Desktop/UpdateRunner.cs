using System.Diagnostics;
using TermFold.Data;

namespace TermFold.Desktop;

/// <summary>
/// Executes an <see cref="UpdateInstallPlan"/> from the throwaway copy of the app in the update
/// directory. The real installation is only touched after the running app has exited.
/// </summary>
internal static class UpdateRunner
{
    private const string ReadyVariable = "TERMFOLD_UPDATE_READY_ID";

    internal static void PreparePayload(UpdateInstallPlan plan, CancellationToken cancellationToken = default)
    {
        plan.Validate();
        if (Directory.Exists(plan.StagingDirectory) || Directory.Exists(plan.BackupDirectory))
        {
            throw new InvalidDataException("install-path-overlap");
        }
        if (plan.Kind == "zip")
        {
            UpdateInstaller.ExtractZip(plan.PayloadPath!, plan.StagingDirectory, cancellationToken: cancellationToken);
        }
        else
        {
            if (!TermFold.Setup.PayloadReader.TryReadInfo(plan.InstallerPath!, out var info) || info == null || info.Version != plan.Version)
            {
                throw new UpdateException(UpdateErrorCodes.PackageMetadataInvalid, "Invalid installer.");
            }
            TermFold.Setup.PayloadReader.ExtractTarBrotli(plan.InstallerPath!, info, plan.StagingDirectory, cancellationToken: cancellationToken);
            TermFold.Setup.PayloadReader.CopyStubExecutable(plan.InstallerPath!, info.PayloadOffset, Path.Combine(plan.StagingDirectory, "uninstall.exe"));
        }
        if (!File.Exists(Path.Combine(plan.StagingDirectory, plan.ExecutableName)))
        {
            throw new UpdateException(UpdateErrorCodes.PackageIncomplete, "Missing executable.");
        }
        plan.StagedDigest = InstallFiles.Seal(plan.StagingDirectory);
        InstallFiles.Preflight(plan.InstallDirectory, plan.StagingDirectory);
    }

    internal static async Task<bool> ApplyAsync(UpdateInstallPlan plan, IProgress<(string Step, double Value)>? progress,
        CancellationToken cancellationToken = default) => (await ApplyDetailedAsync(plan, progress, cancellationToken)).Success;

    internal static async Task<(bool Success, string? Error)> ApplyDetailedAsync(UpdateInstallPlan plan,
        IProgress<(string Step, double Value)>? progress, CancellationToken cancellationToken = default)
    {
        plan.Validate();
        void Report(string step, double value) => progress?.Report((step, value));

        Report(Localization.Strings.T("Updates.PreparingInstall"), 0.05);
        if (plan.ParentProcessId > 0 && !await WaitForExitAsync(plan.ParentProcessId, TimeSpan.FromSeconds(90), cancellationToken))
        {
            return (false, Localization.Strings.F("Updates.Occupied", plan.ParentProcessId));
        }
        var swapped = false;
        try
        {
            if (plan.StagedDigest == null)
            {
                // In-process verification fixtures have no desktop to pre-stage their payload.
                if (plan.ParentProcessId > 0)
                {
                    throw new UpdateException(UpdateErrorCodes.PackageIncomplete, "No staged build.");
                }
                PreparePayload(plan, cancellationToken);
            }
            Report(Localization.Strings.T("Updates.InstallTitle"), 0.65);
            await WaitForOccupantsAsync(plan.InstallDirectory, cancellationToken);
            InstallFiles.Replace(plan.InstallDirectory, plan.StagingDirectory, plan.BackupDirectory, plan.StagedDigest!);
            swapped = true;
            TryRemoveOwned(plan.StagingDirectory);
            if (!plan.Relaunch)
            {
                TryRemoveOwned(plan.BackupDirectory);
                return (true, null);
            }
            var work = Path.GetDirectoryName(plan.BackupDirectory)!;
            var executable = Path.Combine(plan.InstallDirectory, plan.ExecutableName);
            var start = new ProcessStartInfo(executable) { WorkingDirectory = plan.InstallDirectory, UseShellExecute = false };
            start.Environment[ReadyVariable] = Path.GetFileName(work);
            using var launched = Process.Start(start) ?? throw new IOException(executable);
            Report(Localization.Strings.T("Updates.AwaitReady"), 0.9);
            var marker = Path.Combine(work, $"ready-{launched.Id}");
            var ready = await WaitForReadyAsync(() => launched.HasExited, () => File.Exists(marker), Task.Delay);
            if (!ready)
            {
                if (launched.HasExited)
                {
                    Rollback(plan);
                    return (false, Localization.Strings.T("Updates.StartFailed"));
                }
                return (false, Localization.Strings.F("Updates.Unconfirmed", plan.BackupDirectory));
            }
            // Only a subsequent successful boot is allowed to prune this backup.
            swapped = false;
            File.WriteAllText(Path.Combine(work, "accepted"), plan.InstallDirectory);
            Report(Localization.Strings.T("Updates.InstallDone"), 1);
            return (true, null);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[update] Applying the update failed");
            if (swapped)
            {
                Rollback(plan);
            }
            return (false, FormatError(ex));
        }
    }

    internal static string FormatError(Exception ex)
    {
        if (ex is InstallFileConflictException conflict)
        {
            return Localization.Strings.F("Updates.FileConflict", conflict.Path);
        }
        if (ex is InvalidDataException invalid)
        {
            var code = invalid.Message is "install-path-overlap" or "install-path-linked" ? invalid.Message : UpdateErrorCodes.PackageMetadataInvalid;
            return Localization.Strings.T("Error.Update." + code);
        }
        return Localization.Strings.FormatError(ex);
    }

    internal static async Task<bool> WaitForReadyAsync(Func<bool> exited, Func<bool> ready, Func<TimeSpan, Task> delay)
    {
        // A window may become responsive just before a late startup fault.
        for (var tick = 0; tick < 240; tick++)
        {
            if (exited())
            {
                return false;
            }
            if (tick >= 48 && ready())
            {
                return true;
            }
            await delay(TimeSpan.FromMilliseconds(250));
        }
        return false;
    }

    private static string? _readyToken;

    /// <summary>Taken at startup, before the session host and its terminals could inherit the variable.</summary>
    internal static void CaptureReadyToken()
    {
        _readyToken = Environment.GetEnvironmentVariable(ReadyVariable);
        Environment.SetEnvironmentVariable(ReadyVariable, null);
    }

    internal static void SignalReady(string root)
    {
        var token = _readyToken;
        _readyToken = null;
        if (token is { Length: 40 } && token.StartsWith("install-", StringComparison.Ordinal) &&
            Guid.TryParseExact(token[8..], "N", out _))
        {
            var work = Path.Combine(root, token);
            InstallFiles.RequireUnlinked(work);
            using var marker = new FileStream(Path.Combine(work, $"ready-{Environment.ProcessId}"), FileMode.CreateNew);
        }
        if (!Directory.Exists(root))
        {
            return;
        }
        foreach (var folder in Directory.EnumerateDirectories(root, "install-*"))
        {
            if (Path.GetFileName(folder) == token || !Guid.TryParseExact(Path.GetFileName(folder)[8..], "N", out _))
            {
                continue;
            }
            var accepted = Path.Combine(folder, "accepted");
            InstallFiles.RequireUnlinked(accepted);
            if (!File.Exists(accepted) || File.ReadAllText(accepted) != Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)))
            {
                continue;
            }
            foreach (var name in new[] { "backup", "runner", "staging" })
            {
                TryRemoveOwned(Path.Combine(folder, name));
            }
            if (Directory.Exists(Path.Combine(folder, "backup")) || Directory.Exists(Path.Combine(folder, "runner")))
            {
                continue;
            }
            File.Delete(accepted);
            File.Delete(Path.Combine(folder, "plan.json"));
            foreach (var marker in Directory.EnumerateFiles(folder, "ready-*"))
            {
                if (int.TryParse(Path.GetFileName(marker)[6..], out _) && new FileInfo(marker).Length == 0)
                {
                    File.Delete(marker);
                }
            }
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
    }

    private static void TryRemoveOwned(string folder)
    {
        try
        {
            if (File.Exists(Path.Combine(folder, InstallFiles.Marker)))
            {
                InstallFiles.RemoveOwned(folder);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Keeping update files at {Folder}", folder);
        }
    }

    private static async Task WaitForOccupantsAsync(string installDirectory, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (Occupants(installDirectory).Count == 0)
            {
                return;
            }
            await Task.Delay(200, cancellationToken);
        }
        RequireNoOccupants(installDirectory);
    }

    internal static void RequireNoOccupants(string installDirectory, int ownHost = 0)
    {
        var occupants = Occupants(installDirectory, ownHost);
        if (occupants.Count > 0)
        {
            throw new IOException(Localization.Strings.F("Updates.Occupied", string.Join(Environment.NewLine, occupants)));
        }
    }

    internal static List<string> Occupants(string installDirectory, int ownHost = 0)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var matches = new List<string>();
        foreach (var name in new[] { "TermFold.SessionHost", "Workbench.SessionHost", "TermFold", "termfold" }.Distinct(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id != Environment.ProcessId && process.Id != ownHost && process.MainModule?.FileName is { } exe &&
                            Path.GetFullPath(exe).StartsWith(root, comparison))
                        {
                            matches.Add($"{exe} (PID {process.Id})");
                        }
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        // The process may have exited during enumeration.
                    }
                }
            }
        }
        return matches;
    }

    private static async Task<bool> WaitForExitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsRunning(processId)) return true;
            await Task.Delay(150, cancellationToken);
        }
        return !IsRunning(processId);
    }

    private static bool IsRunning(int processId)
    {
        try { using var process = Process.GetProcessById(processId); return !process.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Puts the previous build back and starts it, so the user is never left without a UI.</summary>
    private static void Rollback(UpdateInstallPlan plan)
    {
        try
        {
            UpdateInstaller.Rollback(plan.InstallDirectory, plan.BackupDirectory);
            var exe = Path.Combine(plan.InstallDirectory, plan.ExecutableName);
            if (File.Exists(exe))
            {
                using var launched = Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = plan.InstallDirectory });
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "[update] Rolling back failed"); }
    }

}
