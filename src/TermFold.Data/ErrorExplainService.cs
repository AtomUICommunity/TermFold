using System.Diagnostics;
using System.Text;

namespace TermFold.Data;

/// <summary>Runs a user-configured local command with a diagnostic prompt on stdin.</summary>
public static class ErrorExplainService
{
    public static async Task<string> RunAsync(string commandLine, string prompt, string workingDirectory,
        CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        var parts = CommandLineParser.Split(commandLine);
        if (parts.Count == 0) return "";
        var info = new ProcessStartInfo
        {
            FileName = parts[0],
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = Encoding.UTF8
        };
        for (var i = 1; i < parts.Count; i++) info.ArgumentList.Add(parts[i]);
        using var process = new Process { StartInfo = info };
        try
        {
            if (!process.Start()) return "";
        }
        catch { return ""; }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(90));
        try
        {
            await process.StandardInput.WriteAsync(prompt.AsMemory(), cts.Token);
            await process.StandardInput.FlushAsync(cts.Token);
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return string.IsNullOrWhiteSpace(stdout) ? stderr.Trim() : stdout.Trim();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            cancellationToken.ThrowIfCancellationRequested();
            return "";
        }
    }
}
