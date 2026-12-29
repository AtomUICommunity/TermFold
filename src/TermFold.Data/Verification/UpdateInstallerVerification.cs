using System.IO.Compression;
using TermFold.Data;

/// <summary>Covers the file-level self-update steps: safe extraction, directory swap and rollback.</summary>
internal static class UpdateInstallerVerification
{
    internal static Task RunAsync(string root, Action<bool, string> check)
    {
        var workspace = Path.Combine(root, "update-installer");
        var install = Path.Combine(workspace, "install");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "TermFold.exe"), "old-build");
        File.WriteAllText(Path.Combine(install, "uninstall.exe"), "uninstaller");

        var payload = Path.Combine(workspace, "payload.zip");
        using (var archive = ZipFile.Open(payload, ZipArchiveMode.Create))
        {
            Write(archive, "TermFold.exe", "new-build");
            Write(archive, "host/TermFold.SessionHost.exe", "new-host");
            Write(archive, "licenses/AtomUI-LICENSE.txt", "license");
        }

        var staging = Path.Combine(workspace, "staging");
        var extracted = UpdateInstaller.ExtractZip(payload, staging);
        check(extracted == 3, "update zip extracts every entry");
        check(File.ReadAllText(Path.Combine(staging, "host", "TermFold.SessionHost.exe")) == "new-host",
            "update zip keeps the nested host directory");

        // Path traversal entries must be rejected before anything is written outside the target.
        var evil = Path.Combine(workspace, "evil.zip");
        using (var archive = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            Write(archive, "../escape.txt", "escape");
            Write(archive, "fine.txt", "fine");
        }
        var escapeTarget = Path.Combine(workspace, "escape.txt");
        var rejected = false;
        try { UpdateInstaller.ExtractZip(evil, Path.Combine(workspace, "evil-out")); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && !File.Exists(escapeTarget) && !File.Exists(Path.Combine(root, "escape.txt")),
            "update zip rejects path traversal entries");

        check(!UpdateInstaller.TryResolve(workspace, "C:/Windows/system32/x.dll", out _)
              && !UpdateInstaller.TryResolve(workspace, "/etc/passwd", out _)
              && !UpdateInstaller.TryResolve(workspace, "a/../../b", out _)
              && !UpdateInstaller.TryResolve(workspace, "a/./b", out _)
              && UpdateInstaller.TryResolve(workspace, "host/TermFold.SessionHost.exe", out var resolved)
              && resolved.StartsWith(Path.GetFullPath(workspace), StringComparison.OrdinalIgnoreCase),
            "update zip entry names resolve only inside the destination");

        var backup = Path.Combine(workspace, "backup");
        UpdateInstaller.Swap(install, staging, backup);
        check(File.ReadAllText(Path.Combine(install, "TermFold.exe")) == "new-build", "update swap installs the staged build");
        check(File.ReadAllText(Path.Combine(install, "uninstall.exe")) == "uninstaller",
            "update swap preserves the uninstaller");
        check(File.ReadAllText(Path.Combine(backup, "TermFold.exe")) == "old-build",
            "update swap keeps the previous build for rollback");

        UpdateInstaller.Rollback(install, backup);
        check(File.ReadAllText(Path.Combine(install, "TermFold.exe")) == "old-build" && !Directory.Exists(backup),
            "update rollback restores the previous build");

        var work = Path.Combine(workspace, "work");
        var plan = new UpdateInstallPlan
        {
            Version = "9.9.9", Kind = "zip", InstallDirectory = install, PayloadPath = payload,
            StagingDirectory = Path.Combine(work, "staging"), BackupDirectory = Path.Combine(work, "backup"),
            ExecutableName = "TermFold.exe"
        };
        plan.Validate();
        var invalid = false;
        try
        {
            new UpdateInstallPlan
            {
                Version = "9.9.9", Kind = "zip", InstallDirectory = install, PayloadPath = payload,
                StagingDirectory = install, BackupDirectory = Path.Combine(work, "backup"), ExecutableName = "TermFold.exe"
            }.Validate();
        }
        catch (InvalidDataException) { invalid = true; }
        check(invalid, "update plan refuses overlapping directories");

        Directory.CreateDirectory(Path.Combine(workspace, "stale", "runner"));
        var removed = UpdateInstaller.Cleanup(workspace, keepDirectory: Path.Combine(workspace, "install"));
        check(removed >= 1 && Directory.Exists(install), "update cleanup deletes stale folders but keeps the installation");
        return Task.CompletedTask;
    }

    private static void Write(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
