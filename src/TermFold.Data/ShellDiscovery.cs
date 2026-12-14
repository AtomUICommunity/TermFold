using Microsoft.Win32;

namespace TermFold.Data;

/// <summary>A discovered local shell, WSL distribution, or SSH host profile.</summary>
public sealed record DiscoveredShellProfile(string Name, string Executable, List<string> Arguments, string Category);

/// <summary>
/// Discovers available shells (PowerShell 7, Windows PowerShell, cmd, Git Bash, zsh, bash, fish),
/// installed WSL distributions (via HKCU registry without spawning wsl.exe), and SSH hosts from ~/.ssh/config.
/// </summary>
public static class ShellDiscovery
{
    public static List<DiscoveredShellProfile> Discover()
    {
        var profiles = new List<DiscoveredShellProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddUnique(string name, string exe, List<string> args, string category)
        {
            var key = $"{name}|{exe}|{string.Join(' ', args)}";
            if (seen.Add(key)) profiles.Add(new DiscoveredShellProfile(name, exe, args, category));
        }

        if (OperatingSystem.IsWindows())
        {
            if (FindOnPath("pwsh.exe") is { } pwsh)
                AddUnique("PowerShell 7", pwsh, ["-NoLogo"], "shell");
            if (FindOnPath("powershell.exe") is { } winPs)
                AddUnique("Windows PowerShell", winPs, ["-NoLogo"], "shell");
            AddUnique("Command Prompt (cmd)", "cmd.exe", [], "shell");

            foreach (var gitBash in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "bash.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git", "bin", "bash.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "bin", "bash.exe")
            })
            {
                if (File.Exists(gitBash))
                {
                    AddUnique("Git Bash", gitBash, ["--login", "-i"], "shell");
                    break;
                }
            }

            if (FindOnPath("wsl.exe") is { } wslExe)
            {
                foreach (var distro in DiscoverWslDistros())
                    AddUnique($"WSL: {distro}", wslExe, ["-d", distro], "wsl");
            }
        }
        else
        {
            foreach (var (name, exe) in new[] { ("zsh", "zsh"), ("bash", "bash"), ("fish", "fish"), ("PowerShell", "pwsh") })
            {
                if (FindOnPath(exe) is { } full)
                    AddUnique(name, full, [], "shell");
            }
        }

        if (FindOnPath(OperatingSystem.IsWindows() ? "ssh.exe" : "ssh") is { } sshExe)
        {
            foreach (var host in DiscoverSshConfigHosts())
                AddUnique($"SSH: {host}", sshExe, [host], "ssh");
        }

        return profiles;
    }

    private static IEnumerable<string> DiscoverWslDistros()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        RegistryKey? lxss = null;
        try { lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss", writable: false); }
        catch { yield break; }
        if (lxss is null) yield break;
        using (lxss)
        {
            foreach (var subName in lxss.GetSubKeyNames())
            {
                string? distro = null;
                try
                {
                    using var sub = lxss.OpenSubKey(subName, writable: false);
                    distro = sub?.GetValue("DistributionName") as string;
                }
                catch { /* ignore unreadable subkey */ }
                if (!string.IsNullOrWhiteSpace(distro) && !distro.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                    yield return distro;
            }
        }
    }

    public static List<string> DiscoverSshConfigHosts()
    {
        var hosts = new List<string>();
        var configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");
        if (!File.Exists(configPath)) return hosts;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var raw in File.ReadLines(configPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (!line.StartsWith("Host ", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("Host\t", StringComparison.OrdinalIgnoreCase)) continue;
                var hash = line.IndexOf('#');
                if (hash >= 0) line = line[..hash].Trim();
                var parts = line[4..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                foreach (var p in parts)
                {
                    if (p.Contains('*') || p.Contains('?') || p.StartsWith('!')) continue;
                    if (seen.Add(p)) hosts.Add(p);
                }
            }
        }
        catch { /* best-effort */ }
        return hosts;
    }

    private static string? FindOnPath(string executable)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cleaned = dir.Trim().Trim('"');
                if (cleaned.Length == 0) continue;
                var candidate = Path.Combine(cleaned, executable);
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* invalid PATH segment */ }
        }
        return null;
    }
}
