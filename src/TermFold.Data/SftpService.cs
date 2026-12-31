using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TermFold.Data;

public sealed record SftpEntry(string Name, bool IsDirectory, long Size, string Permissions);

/// <summary>Lightweight SFTP support built on the system OpenSSH sftp client in batch mode.</summary>
public static class SftpService
{
    public static string BuildHostSpec(string? user, string host, int port = 22)
    {
        var target = string.IsNullOrWhiteSpace(user) ? host.Trim() : $"{user.Trim()}@{host.Trim()}";
        return port is > 0 and <= 65535 && port != 22 ? $"-P {port} {target}" : target;
    }

    public static IReadOnlyList<SftpEntry> ParseList(string output)
    {
        var result = new List<SftpEntry>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimStart();
            if (line.Length == 0 || line.StartsWith("sftp>", StringComparison.Ordinal)) continue;
            // ls -la: drwxr-xr-x    2 user group   4096 Jan 01 12:00 name
            var match = Regex.Match(line, @"^([\-dl])([rwxstST\-\*]{9})[+@.]?\s+\S+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\S+\s+(?:\d{1,2}:\d{2}|\d{4})\s(.+)$");
            if (!match.Success) match = Regex.Match(line, @"^([\-dl])([rwxstST\-\*]{9})[+@.]?\s+\S+\s+\S+\s+\S+\s+(\d+)\s+\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}\s(.+)$");
            if (!match.Success) continue;
            var name = match.Groups[4].Value;
            if (name is "." or "..") continue;
            var isDir = match.Groups[1].Value == "d" || name.EndsWith("/", StringComparison.Ordinal);
            long.TryParse(match.Groups[3].Value, out var size);
            result.Add(new SftpEntry(name.TrimEnd('/'), isDir, size, match.Groups[0].Value));
        }
        return result;
    }

    public static async Task<string> RunBatchAsync(string hostSpec, string batch, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var executable = OperatingSystem.IsWindows() ? "sftp.exe" : "sftp";
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false)
        };
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("BatchMode=yes");
        start.ArgumentList.Add("-b");
        start.ArgumentList.Add("-");
        foreach (var part in CommandLineParser.Split(hostSpec)) start.ArgumentList.Add(part);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("sftp could not start.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await process.StandardInput.WriteAsync(batch.AsMemory(), cts.Token);
            await process.StandardInput.FlushAsync(cts.Token);
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = process.StandardError.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);
            var output = await stdout;
            var error = await stderr;
            // Batch mode echoes every command, so stdout has text even when the command failed.
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"sftp exited with code {process.ExitCode}" : error.Trim());
            }
            return string.IsNullOrWhiteSpace(output) ? error : output;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            if (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"sftp did not finish within {timeout.TotalSeconds:0} seconds.");
            }
            throw;
        }
    }

    // OpenSSH's batch parser accepts \" and \\ inside double quotes. Dropping characters here
    // would silently select a different remote file.
    private static string SanitizeBatchArg(string value)
    {
        if (value.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            throw new ArgumentException("Invalid character in SFTP path.", nameof(value));
        }
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    // Git for Windows' sftp treats a backslash as an escape; both it and the system client accept C:/.
    private static string LocalBatchArg(string path) =>
        SanitizeBatchArg(OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path);

    public static async Task<IReadOnlyList<SftpEntry>> ListAsync(string hostSpec, string remotePath, CancellationToken cancellationToken = default)
    {
        var safe = SanitizeBatchArg(remotePath);
        var batch = safe is "" or "." ? "ls -la\n" : $"cd \"{safe}\"\nls -la\n";
        var output = await RunBatchAsync(hostSpec, batch, TimeSpan.FromSeconds(15), cancellationToken);
        var entries = ParseList(output);
        if (entries.Count == 0 && output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(output.Trim());
        return entries;
    }

    internal static string UploadFileBatch(string localPath, string remotePath) =>
        $"put \"{LocalBatchArg(localPath)}\" \"{SanitizeBatchArg(remotePath)}\"\n";

    public static Task UploadFileAsync(string hostSpec, string localPath, string remotePath, CancellationToken cancellationToken = default)
        => RunBatchAsync(hostSpec, UploadFileBatch(localPath, remotePath), TimeSpan.FromMinutes(5), cancellationToken);

    // A short listing includes dotfiles and names whose owner/date format the long-list parser cannot read.
    public static async Task<IReadOnlySet<string>> ListNamesAsync(string hostSpec, string directory)
    {
        var cd = directory is "" or "." ? "" : $"@cd \"{SanitizeBatchArg(directory)}\"\n";
        var output = await RunBatchAsync(hostSpec, cd + "@ls -1a\n", TimeSpan.FromSeconds(15));
        return output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
    }

    public static Task UploadAsync(string hostSpec, string localPath, string remoteDirectory, CancellationToken cancellationToken = default)
    {
        var safeDir = SanitizeBatchArg(remoteDirectory);
        var batch = safeDir is "" or "."
            ? $"put -r \"{LocalBatchArg(localPath)}\"\n"
            : $"cd \"{safeDir}\"\nput -r \"{LocalBatchArg(localPath)}\"\n";
        return RunBatchAsync(hostSpec, batch, TimeSpan.FromMinutes(5), cancellationToken);
    }

    public static Task DownloadAsync(string hostSpec, string remotePath, string localPath, CancellationToken cancellationToken = default)
        => RunBatchAsync(hostSpec, $"get -r \"{SanitizeBatchArg(remotePath)}\" \"{LocalBatchArg(localPath)}\"\n", TimeSpan.FromMinutes(5), cancellationToken);

    public static async Task DownloadWithProgressAsync(
        string hostSpec, string remotePath, string localPath,
        IProgress<(long Bytes, double BytesPerSec)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sw = Stopwatch.StartNew();
        var task = DownloadAsync(hostSpec, remotePath, localPath, cts.Token);
        if (progress is not null)
        {
            while (!task.IsCompleted)
            {
                await Task.WhenAny(task, Task.Delay(250, cts.Token));
                if (task.IsCompleted) break;
                var bytes = MeasureLocalSize(localPath);
                var secs = Math.Max(0.1, sw.Elapsed.TotalSeconds);
                progress.Report((bytes, bytes / secs));
            }
        }
        await task;
        var finalBytes = MeasureLocalSize(localPath);
        progress?.Report((finalBytes, finalBytes / Math.Max(0.05, sw.Elapsed.TotalSeconds)));
    }

    private static long MeasureLocalSize(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (Directory.Exists(path))
                return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
        catch { }
        return 0;
    }

    public static async Task<string> RunRemoteAsync(string hostSpec, string command, CancellationToken cancellationToken = default)
    {
        var executable = OperatingSystem.IsWindows() ? "ssh.exe" : "ssh";
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("BatchMode=yes");
        foreach (var part in CommandLineParser.Split(hostSpec))
        {
            start.ArgumentList.Add(part == "-P" ? "-p" : part);
        }
        start.ArgumentList.Add(command);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("ssh could not start.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = process.StandardError.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);
            var output = await stdout;
            var error = await stderr;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"ssh exited with code {process.ExitCode}" : error.Trim());
            }
            return string.IsNullOrWhiteSpace(output) ? error : output;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    public static string SummarizeMetrics(string output)
    {
        var (cpuPct, loadText, memUsed, memTotal) = ParseMetrics(output);
        if (memTotal > 0)
            return $"CPU {cpuPct}% (load {loadText}) · Mem {memUsed}/{memTotal} MB";
        return loadText.Length > 0 ? $"load {loadText}" : output.Trim();
    }

    /// <summary>
    /// Downloads a remote text file into the TermFold SFTP-edit temp folder, starts watching it and
    /// opens it with the supplied callback. Files larger than 2 MB are refused.
    /// </summary>
    public static async Task<SftpTempFileSync> EditRemoteFileAsync(string hostSpec, string remoteDirectory, string remotePath,
        long fileSize, string fileName, Action<string> openFile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(openFile);
        if (!SftpTempFileSync.IsEditableSize(fileSize))
            throw new InvalidOperationException("File is too large to edit online; download it instead.");
        var local = SftpTempFileSync.UnusedTempPathFor(hostSpec, remotePath, fileName);
        var directory = Path.GetDirectoryName(local)!;
        Directory.CreateDirectory(directory);
        try { await DownloadAsync(hostSpec, remotePath, local, cancellationToken).ConfigureAwait(false); }
        catch { SftpTempFileSync.CleanupDirectory(directory); throw; }
        var sync = new SftpTempFileSync(local,
            (path, token) => UploadFileAsync(hostSpec, path, remotePath, token),
            remoteHashAsync: token => HashRemoteFileAsync(hostSpec, remotePath, directory, token));
        sync.Start();
        try { openFile(local); }
        catch { sync.Stop(); throw; }
        return sync;
    }

    // Compares content because "ls -l" only reports modification times to the minute.
    private static async Task<string> HashRemoteFileAsync(string hostSpec, string remotePath, string scratchDirectory, CancellationToken cancellationToken)
    {
        var copy = Path.Combine(scratchDirectory, ".remote-" + Guid.NewGuid().ToString("N"));
        try
        {
            await DownloadAsync(hostSpec, remotePath, copy, cancellationToken).ConfigureAwait(false);
            return SftpTempFileSync.HashFile(copy);
        }
        finally
        {
            try { File.Delete(copy); } catch { }
        }
    }

    public static Task<SftpTempFileSync> EditRemoteFileAsync(string hostSpec, string remoteDirectory, SftpEntry entry,
        Action<string> openFile, CancellationToken cancellationToken = default)
    {
        var remotePath = remoteDirectory is "" or "." ? entry.Name : remoteDirectory.TrimEnd('/') + "/" + entry.Name;
        return EditRemoteFileAsync(hostSpec, remoteDirectory, remotePath, entry.Size, entry.Name, openFile, cancellationToken);
    }

    public static (int CpuPercent, string LoadText, int MemUsedMb, int MemTotalMb) ParseMetrics(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var cores = 1;
        var loadText = "";
        double load1 = 0;
        int memUsed = 0, memTotal = 0;
        foreach (var line in lines)
        {
            if (int.TryParse(line, out var c) && c is > 0 and <= 1024 && loadText.Length == 0)
            {
                cores = c;
                continue;
            }
            if (line.StartsWith("Mem:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3)
                {
                    int.TryParse(parts[1], out memTotal);
                    int.TryParse(parts[2], out memUsed);
                }
                continue;
            }
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 3 && double.TryParse(tokens[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out load1))
            {
                loadText = $"{tokens[0]} {tokens[1]} {tokens[2]}";
            }
        }
        var cpuPct = (int)Math.Clamp(Math.Round(load1 / cores * 100.0), 0, 100);
        return (cpuPct, loadText, memUsed, memTotal);
    }
}
