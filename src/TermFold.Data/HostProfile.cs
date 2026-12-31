using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using TermFold.Protocol;

namespace TermFold.Data;

public sealed record HostProfile(string PipeName, string StatePath, string LogPath, bool ReplayEnabled, bool LogEnabled, bool PersistScrollback)
{
    public static HostProfile Resolve(string directory, bool verification = false, bool reattach = false)
    {
        var canonical = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) canonical = canonical.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..20];
        var customData = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TERMFOLD_DATA"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUPWORKBENCH_DATA"));
        var explicitPipe = Environment.GetEnvironmentVariable("TERMFOLD_PIPE");
        var pipe = reattach ? "termfold-reattach-" + hash : verification ? "termfold-ui-verify-" + Environment.ProcessId : !string.IsNullOrWhiteSpace(explicitPipe) ? explicitPipe : customData ? "termfold-v1-" + hash : Wire.DefaultPipeName;
        var statePath = Path.Combine(directory, verification ? "verification-host-state.json" : "session-host-state.json");
        if (!verification && !customData && !File.Exists(statePath))
        {
            var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Wire.DefaultPipeName)))[..20];
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Workbench", $"sessions-{legacyHash}.json");
            if (File.Exists(legacy))
            {
                Directory.CreateDirectory(directory);
                File.Copy(legacy, statePath, overwrite: false);
            }
        }
        var store = new TermFoldStore(directory);
        var settings = store.LoadSettings();
        return new HostProfile(pipe, statePath, Path.Combine(directory, "logs", verification ? "verification-host.log" : "session-host.log"),
            settings.ReplayEnabled, settings.LogEnabled, settings.PersistScrollback && !verification);
    }

    public static bool BackupUnmatchedLayout(SavedLayout layout, IEnumerable<SessionInfo> sessions, string directory)
    {
        var ids = layout.WorkspaceTabs.Concat(layout.Workspaces.Values).SelectMany(w => PaneLayout.SessionIds(w.Panes))
            .Concat(PaneLayout.SessionIds(layout.Panes)).Append(layout.SelectedSessionId).Append(layout.SecondarySessionId)
            .Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0 || sessions.Any(s => ids.Contains(s.Id)))
        {
            return false;
        }
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(layout, DataJsonContext.Default.SavedLayout);
        var file = Path.Combine(directory, $"layout-unmatched-{Convert.ToHexString(SHA256.HashData(bytes))[..16]}.json");
        if (!File.Exists(file))
        {
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
        }
        return true;
    }

    public static string ResolveDataDirectory()
    {
        // Explicit paths never trigger migration; keep existing automation compatible.
        foreach (var name in new[] { "TERMFOLD_DATA", "GROUPWORKBENCH_DATA" })
        {
            var configured = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var target = Path.Combine(local, "TermFold");
        if (File.Exists(Path.Combine(target, "workbench.db"))) return target;

        foreach (var legacyName in new[] { "GroupWorkbench", "Workbench" })
        {
            var legacy = Path.Combine(local, legacyName);
            var sourceDatabase = Path.Combine(legacy, "workbench.db");
            if (!File.Exists(sourceDatabase)) continue;
            try
            {
                Directory.CreateDirectory(target);
                CopyLegacyFiles(legacy, target);
                // SQLite's backup API includes committed WAL pages even if an old host is running.
                // Publish the database last so an interrupted copy is retried on the next launch.
                var stagingDatabase = Path.Combine(target, "workbench.migration.db");
                using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = sourceDatabase, Mode = SqliteOpenMode.ReadOnly, Pooling = false
                }.ToString()))
                using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = stagingDatabase, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false
                }.ToString()))
                {
                    source.Open();
                    destination.Open();
                    source.BackupDatabase(destination);
                }
                File.Move(stagingDatabase, Path.Combine(target, "workbench.db"), overwrite: false);
                return target;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
            {
                // Preserve access to the original configuration if migration cannot finish.
                Console.Error.WriteLine($"TermFold data migration deferred; using {legacy}: {ex.Message}");
                return legacy;
            }
        }
        return target;
    }

    private static void CopyLegacyFiles(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            if (name is "workbench.db" or "workbench.db-wal" or "workbench.db-shm" or "workbench.db-journal"
                or "workbench.migration.db" or "workbench.migration.db-wal" or "workbench.migration.db-shm") continue;
            var target = Path.Combine(destination, name);
            if (!File.Exists(target)) File.Copy(file, target, overwrite: false);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            // Avoid following junctions/symlinks outside the user's application data.
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            var target = Path.Combine(destination, Path.GetFileName(directory));
            Directory.CreateDirectory(target);
            CopyLegacyFiles(directory, target);
        }
    }
}
