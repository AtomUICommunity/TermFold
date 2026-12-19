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
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("sftp>", StringComparison.Ordinal)) continue;
            // ls -la: drwxr-xr-x    2 user group   4096 Jan 01 12:00 name
            var match = Regex.Match(line, @"^([\-dl])([rwxstST\-]{9})\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\S+\s+\d\d:\d\d\s+(.+)$");
            if (!match.Success) match = Regex.Match(line, @"^([\-dl])([rwxstST\-]{9})\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\S+\s+\d{4}\s+(.+)$");
            if (!match.Success) continue;
            var name = match.Groups[4].Value.Trim();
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
        foreach (var part in CommandLineParser.Split(hostSpec)) start.ArgumentList.Add(part);
        start.ArgumentList.Add("-b");
        start.ArgumentList.Add("-");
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
            return string.IsNullOrWhiteSpace(output) ? error : output;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    private static string SanitizeBatchArg(string value) =>
        value.Replace("\"", "").Replace("\n", "").Replace("\r", "").Replace("\0", "");

    public static async Task<IReadOnlyList<SftpEntry>> ListAsync(string hostSpec, string remotePath, CancellationToken cancellationToken = default)
    {
        var safe = SanitizeBatchArg(remotePath);
        var output = await RunBatchAsync(hostSpec, $"cd \"{safe}\"\nls -la\n", TimeSpan.FromSeconds(15), cancellationToken);
        return ParseList(output);
    }

    public static Task UploadAsync(string hostSpec, string localPath, string remoteDirectory, CancellationToken cancellationToken = default)
        => RunBatchAsync(hostSpec, $"cd \"{SanitizeBatchArg(remoteDirectory)}\"\nput -r \"{SanitizeBatchArg(localPath)}\"\n", TimeSpan.FromMinutes(5), cancellationToken);

    public static Task DownloadAsync(string hostSpec, string remotePath, string localPath, CancellationToken cancellationToken = default)
        => RunBatchAsync(hostSpec, $"get -r \"{SanitizeBatchArg(remotePath)}\" \"{SanitizeBatchArg(localPath)}\"\n", TimeSpan.FromMinutes(5), cancellationToken);

    public static async Task<string> RunRemoteAsync(string hostSpec, string command, CancellationToken cancellationToken = default)
    {
        var executable = OperatingSystem.IsWindows() ? "ssh.exe" : "ssh";
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var part in CommandLineParser.Split(hostSpec))
            start.ArgumentList.Add(part == "-P" ? "-p" : part);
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
        var lines = output.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var load = lines.FirstOrDefault(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 && l.Contains('.', StringComparison.Ordinal));
        var memTotal = lines.FirstOrDefault(l => l.StartsWith("Mem:", StringComparison.Ordinal));
        var result = new List<string>();
        if (load is not null) result.Add("load " + string.Join(' ', load.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(3)));
        if (memTotal is not null) result.Add(memTotal);
        return result.Count == 0 ? output.Trim() : string.Join(" · ", result);
    }
}
