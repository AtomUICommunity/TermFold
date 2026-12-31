using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace TermFold.Desktop;

/// <summary>
/// Exports a privacy-safe diagnostic zip bundle (<c>logs/*.log</c> and a sanitized environment summary)
/// without including databases, session state files, <c>*.invalid-*</c> backups, or environment variables.
/// </summary>
internal static class DiagnosticsExporter
{
    public static Task<int> ExportAsync(
        string destinationZipPath,
        string dataDirectory,
        string appVersion,
        string hostStatus,
        int sessionCount,
        UpdateState? updateState = null) =>
        Task.Run(() =>
        {
            var target = Path.GetFullPath(destinationZipPath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            var logCount = 0;
            try
            {
                using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    var summaryEntry = archive.CreateEntry("diagnostics-summary.txt", CompressionLevel.Optimal);
                    using (var writer = new StreamWriter(summaryEntry.Open(), new UTF8Encoding(false)))
                    {
                        writer.WriteLine($"TermFoldVersion: {appVersion}");
                        writer.WriteLine($"TimestampUtc: {DateTimeOffset.UtcNow:O}");
                        writer.WriteLine($"OS: {RuntimeInformation.OSDescription}");
                        writer.WriteLine($"Architecture: {RuntimeInformation.ProcessArchitecture}");
                        writer.WriteLine($"Framework: {RuntimeInformation.FrameworkDescription}");
                        writer.WriteLine($"HostStatus: {hostStatus}");
                        writer.WriteLine($"SessionCount: {sessionCount}");
                        if (updateState is not null)
                        {
                            writer.WriteLine($"UpdateChannel: {updateState.Channel}");
                            writer.WriteLine($"PendingUpdateVersion: {updateState.Version ?? "none"}");
                            writer.WriteLine($"PendingUpdateFile: {updateState.FileName ?? "none"}");
                            writer.WriteLine($"PendingUpdateKind: {updateState.Kind ?? "none"}");
                            writer.WriteLine($"PendingUpdateDownloadedAt: {updateState.DownloadedAt?.ToString("O") ?? "none"}");
                            writer.WriteLine($"UpdateLastError: {TermFold.Data.AddressRedactor.Redact(updateState.LastError ?? "none")}");
                        }
                        writer.WriteLine("Excluded: workbench.db, session-host-state.json, *.invalid-* backups, environment variables");
                    }

                    var logsDir = Path.Combine(dataDirectory, "logs");
                    if (Directory.Exists(logsDir))
                    {
                        foreach (var logFile in Directory.EnumerateFiles(logsDir, "*.log", SearchOption.TopDirectoryOnly)
                            .OrderByDescending(File.GetLastWriteTimeUtc))
                        {
                            var name = Path.GetFileName(logFile);
                            var entry = archive.CreateEntry($"logs/{name}", CompressionLevel.Optimal);
                            using var source = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            using var reader = new StreamReader(source, Encoding.UTF8);
                            using var dest = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                            // Logs written before credentials were hidden at the source are cleaned here.
                            while (reader.ReadLine() is { } line)
                            {
                                dest.WriteLine(TermFold.Data.SecretRedactor.Redact(TermFold.Data.AddressRedactor.Redact(line)));
                            }
                            logCount++;
                        }
                    }
                }
                File.Move(temp, target, overwrite: true);
                return logCount;
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
        });
}
