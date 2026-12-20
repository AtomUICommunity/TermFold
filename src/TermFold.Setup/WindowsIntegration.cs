using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TermFold.Setup;

/// <summary>
/// Windows-specific installation tasks: process shutdown, Start Menu / Desktop shortcuts,
/// user PATH registration, Uninstall registry entries, and legacy Inno Setup cleanup.
/// </summary>
internal static partial class WindowsIntegration
{
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TermFold";
    private const string LegacyInnoUninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{835876BA-1B12-47C3-9B25-CF20D9789251}_is1";
    private const string ExplorerFolderKey = @"Software\Classes\Directory\shell\TermFold";
    private const string ExplorerBackgroundKey = @"Software\Classes\Directory\Background\shell\TermFold";

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidShellLinkW = new("000214F9-0000-0000-C000-000000000046");

    private const uint ClsctxInprocServer = 1;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;
    private static readonly IntPtr HwndBroadcast = new(0xFFFF);

    [SupportedOSPlatform("windows")]
    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [SupportedOSPlatform("windows")]
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, in Guid riid, out IntPtr ppv);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [GeneratedComInterface]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        void GetPath(IntPtr pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription(IntPtr pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory(IntPtr pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments(IntPtr pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(IntPtr pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [GeneratedComInterface]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile(out IntPtr ppszFileName);
    }

    public static string DefaultInstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "TermFold");

    public static bool IsInUse(string installDir)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir)) + Path.DirectorySeparatorChar;
        var matches = FindProcessesInDirectory(prefix, StringComparison.OrdinalIgnoreCase);
        foreach (var process in matches) process.Dispose();
        return matches.Count != 0;
    }

    public static async Task WaitForExitAsync(string installDir, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (IsInUse(installDir))
        {
            if (watch.Elapsed >= TimeSpan.FromSeconds(5))
                throw new IOException(SetupStrings.T("Error.InUse"));
            await Task.Delay(200, cancellationToken);
        }
    }

    private static List<Process> FindProcessesInDirectory(string prefix, StringComparison comparison)
    {
        var matches = new List<Process>();
        foreach (var name in new[] { "TermFold", "TermFold.SessionHost", "Workbench.SessionHost", "termfold" })
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if (proc.Id != Environment.ProcessId && proc.MainModule?.FileName is { } exe
                        && Path.GetFullPath(exe).StartsWith(prefix, comparison))
                    {
                        matches.Add(proc);
                        continue;
                    }
                }
                catch { }
                proc.Dispose();
            }
        }
        return matches;
    }

    public static void CleanupLegacyInnoSetup(string installDir)
    {
        if (!OperatingSystem.IsWindows())
            return;

        foreach (var name in new[] { "unins000.exe", "unins000.dat", "unins000.msg" })
        {
            var path = Path.Combine(installDir, name);
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }

        try { Registry.CurrentUser.DeleteSubKeyTree(LegacyInnoUninstallKeyPath, throwOnMissingSubKey: false); }
        catch { }
    }

    public static void CreateShortcuts(string installDir, bool createDesktopIcon)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var targetExe = Path.Combine(installDir, "TermFold.exe");
        var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TermFold");
        Directory.CreateDirectory(startMenuDir);
        CreateShortcut(Path.Combine(startMenuDir, "TermFold.lnk"), targetExe, installDir);

        if (createDesktopIcon)
        {
            var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateShortcut(Path.Combine(desktopDir, "TermFold.lnk"), targetExe, installDir);
        }
    }

    public static void RemoveShortcuts()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "TermFold");
        if (Directory.Exists(startMenuDir))
        {
            try { Directory.Delete(startMenuDir, recursive: true); } catch { }
        }

        var desktopShortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "TermFold.lnk");
        if (File.Exists(desktopShortcut))
        {
            try { File.Delete(desktopShortcut); } catch { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CreateShortcut(string shortcutPath, string targetExe, string workingDir)
    {
        CoInitializeEx(IntPtr.Zero, 2); // COINIT_APARTMENTTHREADED
        var hr = CoCreateInstance(ClsidShellLink, IntPtr.Zero, ClsctxInprocServer, IidShellLinkW, out var ptr);
        if (hr < 0 || ptr == IntPtr.Zero)
            Marshal.ThrowExceptionForHR(hr);

        try
        {
            var wrappers = new StrategyBasedComWrappers();
            var link = (IShellLinkW)wrappers.GetOrCreateObjectForComInstance(ptr, CreateObjectFlags.UniqueInstance);
            link.SetPath(targetExe);
            link.SetWorkingDirectory(workingDir);
            link.SetIconLocation(targetExe, 0);
            link.SetDescription("TermFold");

            var persist = (IPersistFile)link;
            persist.Save(shortcutPath, true);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    public static void UpdateUserPath(string cliDir, bool add)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cliDir));
        using var envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
            ?? Registry.CurrentUser.CreateSubKey("Environment");
        var current = envKey.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        var parts = current.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        var existingIdx = parts.FindIndex(p =>
            string.Equals(Path.TrimEndingDirectorySeparator(p), normalized, StringComparison.OrdinalIgnoreCase));

        var changed = false;
        if (add && existingIdx < 0)
        {
            parts.Add(normalized);
            changed = true;
        }
        else if (!add && existingIdx >= 0)
        {
            parts.RemoveAll(p => string.Equals(Path.TrimEndingDirectorySeparator(p), normalized, StringComparison.OrdinalIgnoreCase));
            changed = true;
        }

        if (!changed)
            return;

        envKey.SetValue("Path", string.Join(";", parts), RegistryValueKind.ExpandString);
        SendMessageTimeoutW(HwndBroadcast, WmSettingChange, IntPtr.Zero, "Environment", SmtoAbortIfHung, 1000, out _);
    }

    public static void WriteUninstallRegistry(string installDir, string version, string uninstallerExe)
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath);
        key.SetValue("DisplayName", "TermFold");
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", "TermFold");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("DisplayIcon", Path.Combine(installDir, "TermFold.exe"));
        key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{uninstallerExe}\" --uninstall --silent");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    public static void RemoveUninstallRegistry()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, throwOnMissingSubKey: false); }
        catch { }
    }

    public static void InstallContextMenu(string installDir, string label)
    {
        if (!OperatingSystem.IsWindows())
            return;

        var exePath = Path.Combine(installDir, "TermFold.exe");
        WriteContextMenuEntry(ExplorerFolderKey, exePath, label, "\"%1\"");
        WriteContextMenuEntry(ExplorerBackgroundKey, exePath, label, "\"%V\"");
    }

    public static void RemoveContextMenu()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(ExplorerFolderKey, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(ExplorerBackgroundKey, throwOnMissingSubKey: false);
        }
        catch { }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteContextMenuEntry(string subKey, string exePath, string label, string arg)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        key.SetValue(null, label);
        key.SetValue("Icon", $"\"{exePath}\",0");
        using var cmd = key.CreateSubKey("command");
        cmd.SetValue(null, $"\"{exePath}\" {arg}");
    }

    public static void ScheduleSelfDelete(string uninstallerExe, string installDir)
    {
        if (!OperatingSystem.IsWindows())
            return;

        // A hidden process has no console for timeout.exe. Wait for the actual image lock instead.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory = Environment.SystemDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.Environment["TF_REMOVE_EXE"] = uninstallerExe;
        start.Environment["TF_REMOVE_DIR"] = installDir;
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add($$"""
            Wait-Process -Id {{Environment.ProcessId}} -Timeout 30 -ErrorAction SilentlyContinue
            for ($i = 0; $i -lt 20; $i++) {
                try { [IO.File]::Delete($env:TF_REMOVE_EXE); break }
                catch [IO.IOException] { Start-Sleep -Milliseconds 100 }
                catch [UnauthorizedAccessException] { Start-Sleep -Milliseconds 100 }
            }
            try { [IO.Directory]::Delete($env:TF_REMOVE_DIR, $false) } catch [IO.IOException] {}
            """);
        using var cleanup = Process.Start(start);
    }
}
