using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TermFold.Data;

internal sealed record ProcessResult(int? ExitCode, string Output, string StandardError, bool TimedOut, bool Truncated, string? Error);

internal static class ProcessRunner
{
    private const int OutputLimit = 128 * 1024;

    public static async Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string cwd,
        IReadOnlyDictionary<string, string>? environment, TimeSpan timeout, CancellationToken cancellationToken,
        bool allowVersionScript = false)
    {
        var info = new ProcessStartInfo
        {
            FileName = executable, WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        var isScript = OperatingSystem.IsWindows() && (Path.GetExtension(executable).Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(executable).Equals(".bat", StringComparison.OrdinalIgnoreCase));
        if (isScript)
        {
            // cmd parsing is only used for a static --version probe, never arbitrary application/Git arguments.
            if (!allowVersionScript || !arguments.SequenceEqual(new[] { "--version" }) || executable.IndexOfAny(new[] { '%', '!', '"', '\r', '\n' }) >= 0)
                return new(null, "", "", false, false, "This command requires a native executable.");
            info.FileName = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "cmd.exe");
            info.Arguments = "/d /v:off /s /c \"\"" + executable + "\" --version\"";
        }
        else
        {
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
        }
        if (environment is not null)
        {
            info.Environment.Clear();
            foreach (var (key, value) in environment) info.Environment[key] = value;
        }
        using var process = new Process { StartInfo = info };
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start()) return new(null, "", "", false, false, "Process did not start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or ArgumentException)
        {
            return new(null, "", "", false, false, "Process could not be started.");
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        // Accessing the redirected readers transfers responsibility for closing their pipes to us.
        using var outputReader = process.StandardOutput;
        using var errorReader = process.StandardError;
        var stdout = CaptureAsync(outputReader, cts.Token);
        var stderr = CaptureAsync(errorReader, cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token);
            var output = await stdout;
            var error = await stderr;
            return new(process.ExitCode, output.Text, error.Text, false, output.Truncated || error.Truncated, null);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
            // Observe both read tasks after cancellation; no detached readers or unbounded wait for grandchildren.
            try { await Task.WhenAll(stdout, stderr); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
            cancellationToken.ThrowIfCancellationRequested();
            return new(null, "", "", true, false, "Process timed out.");
        }
        catch (IOException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException) { }
            return new(null, "", "", false, false, "Process output could not be read.");
        }
    }

    private static async Task<(string Text, bool Truncated)> CaptureAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            var remaining = OutputLimit - text.Length;
            if (remaining > 0) text.Append(buffer, 0, Math.Min(remaining, count));
            if (count > remaining) truncated = true;
        }
        return (text.ToString(), truncated);
    }
}
