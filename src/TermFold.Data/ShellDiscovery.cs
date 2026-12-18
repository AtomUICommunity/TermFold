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

            if (FindGitBash() is { } gitBash)
                AddUnique("Git Bash", gitBash, ["--login", "-i"], "shell");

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

    /// <summary>
    /// The bash.exe of Git for Windows, found wherever Git is installed: the usual folders, the
    /// installer's registry entry (custom install paths) and whatever git.exe is on PATH (scoop,
    /// portable Git). bin\bash.exe runs inside the terminal; git-bash.exe would open its own window.
    /// </summary>
    public static string? FindGitBash()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var roots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git")
        };
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\GitForWindows", writable: false);
                if (key?.GetValue("InstallPath") is string install && install.Length > 0) roots.Add(install);
            }
            catch { /* no access */ }
        }
        if (FindOnPath("git.exe") is { } git && GitRootOf(git) is { } fromPath) roots.Add(fromPath);
        foreach (var root in roots)
        {
            var bash = Path.Combine(root, "bin", "bash.exe");
            if (File.Exists(bash)) return bash;
        }
        return null;
    }

    /// <summary>
    /// A launch of Git for Windows' git-bash.exe (or its usr\bin\bash) turned into bin\bash.exe --login -i,
    /// which runs inside the terminal instead of opening a window of its own. Anything else is returned as is.
    /// </summary>
    public static (string Executable, string[] Arguments) InTerminalGitBash(string executable, string[] arguments)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(executable)
            || !string.Equals(Path.GetFileNameWithoutExtension(executable.Trim().Trim('"')), "git-bash", StringComparison.OrdinalIgnoreCase))
            return (executable, arguments);
        try
        {
            var full = executable.Trim().Trim('"');
            var bash = Path.IsPathRooted(full) ? Path.Combine(Path.GetDirectoryName(full)!, "bin", "bash.exe") : FindGitBash();
            if (bash is null || !File.Exists(bash)) return (executable, arguments);
            // git-bash.exe's own switches (--cd-to-home, --cd=...) mean nothing to bash.
            var rest = arguments.Where(a => !a.StartsWith("--cd", StringComparison.OrdinalIgnoreCase)
                                            && a is not ("--login" or "-l" or "-i")).ToList();
            return (bash, ["--login", "-i", .. rest]);
        }
        catch { return (executable, arguments); }
    }

    private static string? GitRootOf(string gitExe)
    {
        // <root>\cmd\git.exe, <root>\bin\git.exe or <root>\mingw64\bin\git.exe
        var dir = Path.GetDirectoryName(gitExe);
        for (var i = 0; i < 3 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "bin", "bash.exe"))) return dir;
        return null;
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
