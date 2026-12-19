using System.Diagnostics;
using System.Security;
using System.Text;

namespace TermFold.Desktop.Platform;

/// <summary>Best-effort native Windows toast notifications with a session activation argument.</summary>
internal static class WindowsToastNotifier
{
    public static bool TryShow(string title, string body, string? sessionId)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var launch = BuildLaunchArgument(sessionId);
            var toastXml =
                $"<toast launch=\"{SecurityElement.Escape(launch)}\"><visual><binding template=\"ToastGeneric\">" +
                $"<text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(body)}</text>" +
                "</binding></visual></toast>";
            var encodedXml = Convert.ToBase64String(Encoding.UTF8.GetBytes(toastXml));
            var script =
                "$ErrorActionPreference='Stop';" +
                "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType=WindowsRuntime] | Out-Null;" +
                "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType=WindowsRuntime] | Out-Null;" +
                $"$xml = New-Object Windows.Data.Xml.Dom.XmlDocument; $xml.LoadXml([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedXml}')));" +
                "$toast = New-Object Windows.UI.Notifications.ToastNotification $xml;" +
                "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('TermFold').Show($toast);";
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-WindowStyle");
            start.ArgumentList.Add("Hidden");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(script);
            using var process = Process.Start(start);
            if (process is null) return false;
            if (!process.WaitForExit(1500)) return true;
            return process.ExitCode == 0;
        }
        catch { return false; }
    }

    public static string BuildLaunchArgument(string? sessionId) =>
        string.IsNullOrWhiteSpace(sessionId) ? "termfold:activate" : "termfold:activate?session=" + Uri.EscapeDataString(sessionId);

    public static string? ParseSessionId(string? launchArgument)
    {
        if (string.IsNullOrWhiteSpace(launchArgument)) return null;
        var marker = "session=";
        var index = launchArgument.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        var value = launchArgument[(index + marker.Length)..];
        var end = value.IndexOf('&');
        if (end >= 0) value = value[..end];
        return string.IsNullOrWhiteSpace(value) ? null : Uri.UnescapeDataString(value);
    }
}
