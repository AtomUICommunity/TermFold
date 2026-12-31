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
    /// <summary>Both zip and Windows setup packages are unpacked before requesting host shutdown.</summary>
    public string? StagedDigest { get; set; }
    public string Kind { get; set; } = "zip";
    public string InstallDirectory { get; set; } = "";
    public string StagingDirectory { get; set; } = "";
    public string BackupDirectory { get; set; } = "";
    public string ExecutableName { get; set; } = "TermFold.exe";
    public string? PayloadPath { get; set; }
    public string? InstallerPath { get; set; }
    /// <summary>Updater waits for this process (the running TermFold) before touching any file.</summary>
    public int ParentProcessId { get; set; }
    public bool Relaunch { get; set; } = true;
    public string LogPath { get; set; } = "";

    /// <summary>Rejects plans that could write outside the installation directory.</summary>
    public void Validate()
    {
        if (SchemaVersion != 1 || Kind is not ("zip" or "installer") || string.IsNullOrWhiteSpace(Version))
        {
            throw new InvalidDataException("Invalid update plan.");
        }
        var payload = Kind == "zip" ? PayloadPath : InstallerPath;
        string?[] paths = [InstallDirectory, StagingDirectory, BackupDirectory, payload];
        if (paths.Any(path => string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)))
        {
            throw new InvalidDataException("Expected absolute update paths.");
        }
        InstallFiles.RequireSeparate(InstallDirectory, StagingDirectory, BackupDirectory, payload!);
        if (string.IsNullOrWhiteSpace(ExecutableName) || ExecutableName != Path.GetFileName(ExecutableName) || ExecutableName is "." or "..")
        {
            throw new InvalidDataException("Invalid executable name.");
        }
    }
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
        if (archive.Entries.Count > MaxEntries) throw new InvalidDataException("Too many entries.");
        long total = 0;
        var extracted = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            var isDirectory = name.EndsWith('/');
            if (!TryResolve(root, name, out var target))
                throw new InvalidDataException($"Invalid archive entry: {entry.FullName}");
            if (isDirectory) { Directory.CreateDirectory(target); continue; }
            if (entry.Length > MaxEntryBytes) throw new InvalidDataException("Entry too large.");
            total += entry.Length;
            if (total > MaxTotalBytes) throw new InvalidDataException("Archive too large.");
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

    public static void Swap(string installDirectory, string stagingDirectory, string backupDirectory)
    {
        InstallFiles.RequireSeparate(installDirectory, stagingDirectory, backupDirectory);
        var digest = InstallFiles.Seal(stagingDirectory);
        InstallFiles.Preflight(installDirectory, stagingDirectory);
        InstallFiles.Replace(installDirectory, stagingDirectory, backupDirectory, digest);
        InstallFiles.RemoveOwned(stagingDirectory);
    }

    public static void Rollback(string installDirectory, string backupDirectory) =>
        InstallFiles.Rollback(installDirectory, backupDirectory);

    /// <summary>Prunes only obsolete empty update folders. Backups require an explicit readiness check.</summary>
    public static int Cleanup(string updatesRoot, string? keepDirectory = null)
    {
        if (!Directory.Exists(updatesRoot))
        {
            return 0;
        }
        var removed = 0;
        foreach (var directory in Directory.EnumerateDirectories(updatesRoot))
        {
            if (keepDirectory != null && Path.GetRelativePath(directory, keepDirectory) == ".")
            {
                continue;
            }
            try
            {
                InstallFiles.RequireUnlinked(directory);
                var runner = Path.Combine(directory, "runner");
                if (Directory.Exists(runner) && !Directory.EnumerateFileSystemEntries(runner).Any())
                {
                    Directory.Delete(runner);
                }
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return removed;
    }
}
