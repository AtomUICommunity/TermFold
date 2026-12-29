using System.IO.Compression;
using System.Runtime.Versioning;

namespace TermFold.Data;

/// <summary>
/// Instructions handed to the out-of-process updater. The updater runs from a copy of the app in a
/// temporary directory, so the files inside <see cref="InstallDirectory"/> are free to be replaced.
/// </summary>
public sealed class UpdateInstallPlan
{
    public int SchemaVersion { get; set; } = 1;
    public string Version { get; set; } = "";
    /// <summary>"zip" stages files itself; "installer" hands the payload to a silent setup executable.</summary>
    public string Kind { get; set; } = "zip";
    public string InstallDirectory { get; set; } = "";
    public string StagingDirectory { get; set; } = "";
    public string BackupDirectory { get; set; } = "";
    public string ExecutableName { get; set; } = "TermFold.exe";
    /// <summary>Verified zip handed to the updater; empty for the silent-installer fallback.</summary>
    public string? PayloadPath { get; set; }
    public string? InstallerPath { get; set; }
    public string? InstallerArguments { get; set; }
    /// <summary>Updater waits for this process (the running TermFold) before touching any file.</summary>
    public int ParentProcessId { get; set; }
    public bool Relaunch { get; set; } = true;
    public string LogPath { get; set; } = "";

    /// <summary>Rejects plans that could write outside the installation directory.</summary>
    public void Validate()
    {
        if (SchemaVersion != 1) throw new InvalidDataException("更新计划版本不支持。");
        if (Kind is not ("zip" or "installer")) throw new InvalidDataException("更新方式未知。");
        if (string.IsNullOrWhiteSpace(Version)) throw new InvalidDataException("更新计划缺少版本号。");
        RequireAbsolute(InstallDirectory, "安装目录");
        if (Kind == "zip")
        {
            RequireAbsolute(StagingDirectory, "暂存目录");
            RequireAbsolute(BackupDirectory, "备份目录");
            if (string.IsNullOrWhiteSpace(PayloadPath) || !Path.IsPathFullyQualified(PayloadPath))
                throw new InvalidDataException("更新计划缺少更新包路径。");
            if (SamePath(InstallDirectory, StagingDirectory) || SamePath(InstallDirectory, BackupDirectory) || SamePath(StagingDirectory, BackupDirectory))
                throw new InvalidDataException("更新计划的目录不能互相重叠。");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(InstallerPath) || !Path.IsPathFullyQualified(InstallerPath))
                throw new InvalidDataException("更新计划缺少安装包路径。");
        }
        if (string.IsNullOrWhiteSpace(ExecutableName) || ExecutableName != Path.GetFileName(ExecutableName))
            throw new InvalidDataException("更新计划的可执行文件名不合法。");
    }

    private static void RequireAbsolute(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
            throw new InvalidDataException($"更新计划缺少{label}。");
    }

    private static bool SamePath(string left, string right) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>File-level update operations, kept free of UI so the data verification runner can test them.</summary>
public static class UpdateInstaller
{
    public const int MaxEntries = 20000;
    public const long MaxEntryBytes = 512L * 1024 * 1024;
    public const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Extracts a payload zip, rejecting entries that escape the destination (rooted paths, drive
    /// letters, "..", empty names) and capping entry count and total size.
    /// </summary>
    public static int ExtractZip(string zipPath, string destination, Action<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxEntries) throw new InvalidDataException("更新包条目过多。");
        long total = 0;
        var extracted = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            var isDirectory = name.EndsWith('/');
            if (!TryResolve(root, name, out var target))
                throw new InvalidDataException($"更新包包含非法路径：{entry.FullName}");
            if (isDirectory) { Directory.CreateDirectory(target); continue; }
            if (entry.Length > MaxEntryBytes) throw new InvalidDataException("更新包内单个文件过大。");
            total += entry.Length;
            if (total > MaxTotalBytes) throw new InvalidDataException("更新包解压后过大。");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var source = entry.Open())
            using (var destinationFile = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, false))
                source.CopyTo(destinationFile);
            // ZipFile does not restore the Unix mode, and the Linux/macOS payloads must stay executable.
            if (!OperatingSystem.IsWindows()) ApplyUnixMode(target, entry.ExternalAttributes >> 16);
            extracted++;
            if (progress is not null && archive.Entries.Count > 0)
                progress((double)(extracted + 1) / archive.Entries.Count);
        }
        progress?.Invoke(1);
        return extracted;
    }

    /// <summary>Restores the Unix mode a zip entry recorded so the extracted payload stays executable.</summary>
    [UnsupportedOSPlatform("windows")]
    private static void ApplyUnixMode(string path, int mode)
    {
        var permissions = (UnixFileMode)(mode & 0xFFF);
        if (permissions == 0) return;
        try { File.SetUnixFileMode(path, permissions); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>Maps a zip entry to a path inside <paramref name="root"/>, refusing anything outside it.</summary>
    public static bool TryResolve(string root, string entryName, out string target)
    {
        target = "";
        if (string.IsNullOrWhiteSpace(entryName)) return false;
        var name = entryName.Replace('\\', '/');
        if (name.Contains(':') || name.Contains('\0')) return false;
        if (name.StartsWith('/')) return false;
        var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part is "." or "..")) return false;
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(prefix, string.Join(Path.DirectorySeparatorChar, parts)));
        if (!candidate.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return false;
        target = candidate;
        return true;
    }

    /// <summary>
    /// Swaps the staged build into place: the current installation is renamed aside, the staged build
    /// takes its place, and the uninstaller is carried over so the entry in "Apps" keeps
    /// working. Any failure restores the previous installation.
    /// </summary>
    public static void Swap(string installDirectory, string stagingDirectory, string backupDirectory)
    {
        var install = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory));
        var staging = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDirectory));
        var backup = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupDirectory));
        if (!Directory.Exists(install)) throw new DirectoryNotFoundException($"安装目录不存在：{install}");
        if (!Directory.Exists(staging)) throw new DirectoryNotFoundException($"暂存目录不存在：{staging}");
        if (Directory.Exists(backup)) RetryIo(() => Directory.Delete(backup, true));
        if (SameVolume(install, backup) && SameVolume(staging, install))
        {
            RetryIo(() => Directory.Move(install, backup));
            try
            {
                RetryIo(() => Directory.Move(staging, install));
                PreserveUninstaller(backup, install);
            }
            catch
            {
                if (Directory.Exists(install)) TryDeleteDirectory(install);
                RetryIo(() => Directory.Move(backup, install));
                throw;
            }
            return;
        }

        // Cross-volume update (for example app on D:\ while %LocalAppData% is on C:\):
        // Directory.Move fails across volumes, so back up via copy and replace in place.
        CopyDirectory(install, backup);
        try
        {
            ReplaceDirectoryContents(staging, install);
            PreserveUninstaller(backup, install);
            TryDeleteDirectory(staging);
        }
        catch
        {
            try { ReplaceDirectoryContents(backup, install); }
            catch { /* Best-effort restore when cross-volume replace fails mid-way. */ }
            throw;
        }
    }

    /// <summary>Puts the previous installation back after a failed start.</summary>
    public static void Rollback(string installDirectory, string backupDirectory)
    {
        var install = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory));
        var backup = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupDirectory));
        if (!Directory.Exists(backup)) throw new DirectoryNotFoundException($"没有可回滚的备份：{backup}");
        if (SameVolume(backup, install))
        {
            if (Directory.Exists(install))
            {
                var failed = install + ".failed-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                RetryIo(() => Directory.Move(install, failed));
            }
            RetryIo(() => Directory.Move(backup, install));
            return;
        }

        ReplaceDirectoryContents(backup, install);
        TryDeleteDirectory(backup);
    }

    private static bool SameVolume(string left, string right) => string.Equals(
        Path.GetPathRoot(Path.GetFullPath(left)),
        Path.GetPathRoot(Path.GetFullPath(right)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void RetryIo(Action action)
    {
        const int maxAttempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception ex) when (attempt < maxAttempts && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(200);
            }
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            RetryIo(() => File.Copy(file, target, overwrite: true));
        }
    }

    private static void ReplaceDirectoryContents(string source, string destination)
    {
        if (Directory.Exists(destination))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(destination))
            {
                if (Directory.Exists(entry)) RetryIo(() => Directory.Delete(entry, true));
                else RetryIo(() => File.Delete(entry));
            }
        }
        CopyDirectory(source, destination);
    }

    /// <summary>
    /// Copies uninstall.exe from the previous installation into the new one: TermFold.Setup writes it at
    /// install time, so an update payload does not contain it.
    /// </summary>
    private static void PreserveUninstaller(string backupDirectory, string installDirectory)
    {
        var uninstaller = Path.Combine(backupDirectory, "uninstall.exe");
        if (File.Exists(uninstaller))
        {
            File.Copy(uninstaller, Path.Combine(installDirectory, "uninstall.exe"), overwrite: true);
        }
    }

    /// <summary>Deletes staged/backup directories left behind by earlier updates, keeping the active one.</summary>
    public static int Cleanup(string updatesRoot, string? keepDirectory = null)
    {
        if (!Directory.Exists(updatesRoot)) return 0;
        var keep = keepDirectory is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(keepDirectory));
        var removed = 0;
        foreach (var directory in Directory.EnumerateDirectories(updatesRoot))
        {
            if (keep is not null && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), keep,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                continue;
            if (TryDeleteDirectory(directory)) removed++;
        }
        return removed;
    }

    private static bool TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
