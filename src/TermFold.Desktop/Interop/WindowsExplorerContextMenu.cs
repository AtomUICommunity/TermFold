using Microsoft.Win32;

namespace TermFold.Desktop.Interop;

/// <summary>
/// Registers or removes the per-user "Open in TermFold" Windows Explorer context menu entries
/// under HKCU\Software\Classes (no administrator privileges required).
/// </summary>
internal static class WindowsExplorerContextMenu
{
    private const string FolderKey = @"Software\Classes\Directory\shell\TermFold";
    private const string BackgroundKey = @"Software\Classes\Directory\Background\shell\TermFold";

    public static bool IsSupported() => OperatingSystem.IsWindows();

    public static bool IsInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var key = Registry.CurrentUser.OpenSubKey($@"{BackgroundKey}\command", writable: false);
        return key is not null;
    }

    public static void Install(string exePath, string label)
    {
        if (!OperatingSystem.IsWindows()) return;
        WriteEntry(FolderKey, exePath, label, "\"%1\"");
        WriteEntry(BackgroundKey, exePath, label, "\"%V\"");
    }

    public static void Uninstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        Registry.CurrentUser.DeleteSubKeyTree(FolderKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(BackgroundKey, throwOnMissingSubKey: false);
    }

    private static void WriteEntry(string subKey, string exePath, string label, string arg)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        key.SetValue(null, label);
        key.SetValue("Icon", $"\"{exePath}\",0");
        using var cmd = key.CreateSubKey("command");
        cmd.SetValue(null, $"\"{exePath}\" {arg}");
    }
}
