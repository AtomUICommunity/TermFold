using TermFold.Data;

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
        try
        {
            InstallFiles.ValidateSetupDirectory(installDir, WindowsIntegration.RegisteredDirectory());
        }
        catch (InvalidDataException ex)
        {
            throw new IOException(SetupStrings.T("Error.UnsafeDirectory") + Environment.NewLine + installDir, ex);
        }

        Report(SetupStrings.T("Step.Stopping"), 0.08);
        await WindowsIntegration.WaitForExitAsync(installDir, cancellationToken);

        Report(SetupStrings.T("Step.Preparing"), 0.14);

        Report(SetupStrings.T("Step.Extracting"), 0.20);
        var work = Directory.CreateTempSubdirectory("TermFold-setup-").FullName;
        var staging = Path.Combine(work, "staging");
        var backup = Path.Combine(work, "backup");
        InstallFiles.RequireSeparate(installDir, work);
        PayloadReader.ExtractTarBrotli(
            exePath, payload, staging,
            frac => Report(SetupStrings.T("Step.Extracting"), 0.20 + frac * 0.65),
            cancellationToken);
        PayloadReader.CopyStubExecutable(exePath, payload.PayloadOffset, Path.Combine(staging, "uninstall.exe"));
        var digest = InstallFiles.Seal(staging);
        InstallFiles.Preflight(installDir, staging);
        InstallFiles.Replace(installDir, staging, backup, digest);

        Report(SetupStrings.T("Step.Integrating"), 0.88);
        var uninstallerExe = Path.Combine(installDir, "uninstall.exe");
        WindowsIntegration.CreateShortcuts(installDir, options.CreateDesktopIcon);
        if (options.AddCliToPath)
            WindowsIntegration.UpdateUserPath(Path.Combine(installDir, "cli"), add: true);
        if (options.AddContextMenu)
            WindowsIntegration.InstallContextMenu(installDir, SetupStrings.T("Explorer.MenuLabel"));

        var version = string.IsNullOrWhiteSpace(payload.Version) ? "1.0.0" : payload.Version;
        WindowsIntegration.WriteUninstallRegistry(installDir, version, uninstallerExe);

        InstallFiles.RemoveOwned(staging);
        InstallFiles.RemoveOwned(backup);
        if (!Directory.EnumerateFileSystemEntries(work).Any())
        {
            Directory.Delete(work);
        }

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

        try
        {
            InstallFiles.ValidateUninstall(fullDir, WindowsIntegration.RegisteredDirectory(), selfExe);
        }
        catch (InvalidDataException ex)
        {
            throw new IOException(SetupStrings.T("Error.UnsafeDirectory") + Environment.NewLine + fullDir, ex);
        }

        Report(SetupStrings.T("Step.Stopping"), 0.15);
        await WindowsIntegration.WaitForExitAsync(fullDir, cancellationToken);

        Report(SetupStrings.T("Step.RemovingFiles"), 0.35);
        InstallFiles.RemoveOwned(fullDir, "uninstall.exe");

        Report(SetupStrings.T("Step.CleaningSystem"), 0.65);
        WindowsIntegration.RemoveShortcuts();
        WindowsIntegration.UpdateUserPath(Path.Combine(fullDir, "cli"), add: false);
        WindowsIntegration.RemoveContextMenu();
        WindowsIntegration.RemoveUninstallRegistry();

        Report(SetupStrings.T("Step.Uninstalled"), 1.0);
    }
}
