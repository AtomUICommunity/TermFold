namespace TermFold.Setup;

internal sealed record SetupOptions(
    bool IsUninstall,
    bool IsSilent,
    string InstallDirectory,
    bool CreateDesktopIcon,
    bool AddCliToPath,
    bool AddContextMenu);

internal static class SetupEngine
{
    public static async Task RunInstallAsync(
        string exePath,
        PayloadReader.EmbeddedPayloadInfo payload,
        SetupOptions options,
        IProgress<(string Message, double Progress)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        void Report(string msg, double p) => progress?.Report((msg, p));

        var installDir = Path.GetFullPath(options.InstallDirectory);
        Directory.CreateDirectory(installDir);

        Report(SetupStrings.T("Step.Stopping"), 0.08);
        await WindowsIntegration.StopProcessesInDirectoryAsync(installDir, cancellationToken);

        Report(SetupStrings.T("Step.Preparing"), 0.14);
        WindowsIntegration.CleanupLegacyInnoSetup(installDir);

        Report(SetupStrings.T("Step.Extracting"), 0.20);
        PayloadReader.ExtractTarBrotli(
            exePath,
            payload,
            installDir,
            frac => Report(SetupStrings.T("Step.Extracting"), 0.20 + frac * 0.65),
            cancellationToken);

        Report(SetupStrings.T("Step.Integrating"), 0.88);
        var uninstallerExe = Path.Combine(installDir, "uninstall.exe");
        PayloadReader.CopyStubExecutable(exePath, payload.PayloadOffset, uninstallerExe);

        WindowsIntegration.CreateShortcuts(installDir, options.CreateDesktopIcon);
        if (options.AddCliToPath)
            WindowsIntegration.UpdateUserPath(Path.Combine(installDir, "cli"), add: true);
        if (options.AddContextMenu)
            WindowsIntegration.InstallContextMenu(installDir, SetupStrings.T("Explorer.MenuLabel"));

        var version = string.IsNullOrWhiteSpace(payload.Version) ? "1.0.0" : payload.Version;
        WindowsIntegration.WriteUninstallRegistry(installDir, version, uninstallerExe);

        Report(SetupStrings.T("Step.Done"), 1.0);
    }

    public static async Task RunUninstallAsync(
        string installDir,
        IProgress<(string Message, double Progress)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        void Report(string msg, double p) => progress?.Report((msg, p));

        var fullDir = Path.GetFullPath(installDir);
        var selfExe = Path.GetFullPath(Environment.ProcessPath ?? "");

        Report(SetupStrings.T("Step.Stopping"), 0.15);
        await WindowsIntegration.StopProcessesInDirectoryAsync(fullDir, cancellationToken);

        Report(SetupStrings.T("Step.CleaningSystem"), 0.35);
        WindowsIntegration.RemoveShortcuts();
        WindowsIntegration.UpdateUserPath(Path.Combine(fullDir, "cli"), add: false);
        WindowsIntegration.RemoveContextMenu();
        WindowsIntegration.RemoveUninstallRegistry();

        Report(SetupStrings.T("Step.RemovingFiles"), 0.65);
        if (Directory.Exists(fullDir))
        {
            foreach (var entry in Directory.GetFileSystemEntries(fullDir))
            {
                if (string.Equals(Path.GetFullPath(entry), selfExe, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                    else File.Delete(entry);
                }
                catch { }
            }
        }

        if (OperatingSystem.IsWindows() && !string.IsNullOrEmpty(selfExe) && File.Exists(selfExe))
            WindowsIntegration.ScheduleSelfDelete(selfExe, fullDir);

        Report(SetupStrings.T("Step.Uninstalled"), 1.0);
    }
}
