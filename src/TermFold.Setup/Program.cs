namespace TermFold.Setup;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0].Equals("--pack", StringComparison.OrdinalIgnoreCase))
        {
            PayloadReader.CreateTarBrotli(args[1], args[2]);
            return 0;
        }

        var isUninstall = args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
            || string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "uninstall", StringComparison.OrdinalIgnoreCase);
        var isSilent = args.Any(a =>
            a.Equals("/VERYSILENT", StringComparison.OrdinalIgnoreCase)
            || a.Equals("/SILENT", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--silent", StringComparison.OrdinalIgnoreCase));

        var installDir = WindowsIntegration.DefaultInstallDirectory;
        foreach (var arg in args)
        {
            if (arg.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase))
                installDir = arg[5..].Trim('"');
            else if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                installDir = arg[6..].Trim('"');
        }

        var options = new SetupOptions(
            IsUninstall: isUninstall,
            IsSilent: isSilent,
            InstallDirectory: installDir,
            CreateDesktopIcon: false,
            AddCliToPath: true,
            AddContextMenu: true);

        var exePath = Environment.ProcessPath ?? "";
        PayloadReader.EmbeddedPayloadInfo? payload = null;
        if (!isUninstall)
            PayloadReader.TryReadInfo(exePath, out payload);

        if (args.Contains("--verify-payload", StringComparer.OrdinalIgnoreCase))
            return payload is not null ? 0 : 1;

        if (isSilent)
        {
            try
            {
                if (isUninstall)
                {
                    var dir = Path.GetDirectoryName(exePath) ?? installDir;
                    SetupEngine.RunUninstallAsync(dir).GetAwaiter().GetResult();
                    ScheduleUninstallerCleanup(exePath, dir);
                    return 0;
                }

                if (payload is null)
                {
                    Console.Error.WriteLine(SetupStrings.T("Error.NoPayload"));
                    return 1;
                }

                SetupEngine.RunInstallAsync(exePath, payload, options).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("TermFold.Setup UI is Windows-only.");
            return 1;
        }

        var window = new SetupWindow(options, payload);
        var exitCode = window.Run();
        if (window.UninstallCompleted)
            ScheduleUninstallerCleanup(exePath, Path.GetDirectoryName(exePath) ?? installDir);
        return exitCode;
    }

    private static void ScheduleUninstallerCleanup(string executable, string directory)
    {
        if (OperatingSystem.IsWindows() && File.Exists(executable))
            WindowsIntegration.ScheduleSelfDelete(executable, directory);
    }
}
