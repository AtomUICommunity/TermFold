using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace TermFold.Desktop;

/// <summary>
/// One UI process per data directory. Before this guard every launch produced another window, another
/// tray icon, another writer on the same database and its own polling of the shared session host; a
/// second launch now asks the running instance to surface itself and exits.
/// </summary>
/// <remarks>
/// The identity is derived from <see cref="Program.DataDirectory"/>, so the verification runs (which
/// point TERMFOLD_DATA at an evidence folder) never collide with a real desktop or with each other.
/// </remarks>
internal static class SingleInstance
{
    private static Mutex? _mutex;
    private static string _identity = "";

    /// <summary>Set by the main window: brought to front when another launch asks for it.</summary>
    internal static Action? ShowRequested { get; set; }
    /// <summary>Set by the main window: toggles show/hide when launched with --toggle.</summary>
    internal static Action? ToggleRequested { get; set; }

    private static string PipeName => _identity + ".show";

    internal static bool TryAcquire()
    {
        _identity = BuildIdentity();
        var name = OperatingSystem.IsWindows() ? @"Local\" + _identity : _identity;
        Mutex mutex;
        bool owned;
        try
        {
            mutex = new Mutex(initiallyOwned: true, name, out owned);
        }
        catch (UnauthorizedAccessException)
        {
            // Another user already owns this name; their window is not ours to surface.
            return false;
        }
        if (!owned)
        {
            mutex.Dispose();
            // An older updater (<=0.2.6) held SingleInstance during its 8s health check of the new build.
            // If an updater process is running from Updates/, wait for it to finish and release the mutex
            // instead of signalling its dummy pipe and exiting (which triggers a rollback).
            if (!IsUpdaterRunning() && SignalRunningInstance()) return false;
            var attempts = IsUpdaterRunning() ? 80 : 20;
            for (var attempt = 0; attempt < attempts && !owned; attempt++)
            {
                Thread.Sleep(150);
                mutex = new Mutex(initiallyOwned: true, name, out owned);
                if (!owned) mutex.Dispose();
            }
            if (!owned) return false;
        }
        _mutex = mutex;
        _ = Task.Run(ListenAsync);
        return true;
    }

    /// <summary>Drops the ownership claim as the process exits so the next launch can take it.</summary>
    internal static void Release()
    {
        _mutex?.Dispose();
        _mutex = null;
    }

    private static bool IsUpdaterRunning()
    {
        var updatesPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(Program.DataDirectory, "Updates")))
            + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var process in System.Diagnostics.Process.GetProcessesByName("TermFold"))
        {
            try
            {
                if (process.Id != Environment.ProcessId && process.MainModule?.FileName is { } exe
                    && Path.GetFullPath(exe).StartsWith(updatesPrefix, comparison))
                    return true;
            }
            catch { /* Access denied or exited while inspecting. */ }
            finally { process.Dispose(); }
        }
        return false;
    }

    private static string BuildIdentity()
    {
        var canonical = Path.GetFullPath(Program.DataDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (OperatingSystem.IsWindows()) canonical = canonical.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..20];
        return "termfold-ui-" + hash;
    }

    /// <summary>Raised on the UI thread when a second launch passes a directory path to open.</summary>
    public static Action<string>? OpenDirectoryRequested { get; set; }

    /// <summary>Pipes "show" (or "open:&lt;dir&gt;") into the owning instance so it surfaces instead of looking like a failed start.</summary>
    private static bool SignalRunningInstance()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(700);
                using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                var command = Program.ToggleRequested
                    ? "toggle"
                    : Program.InitialDirectory is { Length: > 0 } dir ? $"open:{dir}" : "show";
                writer.WriteLine(command);
                return true;
            }
            catch (Exception)
            {
                // The owner may still be starting its listener; retry briefly before giving up.
                Thread.Sleep(200);
            }
        }
        return false;
    }

    private static async Task ListenAsync()
    {
        while (true)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync().ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.Equals(line, "toggle", StringComparison.Ordinal))
                {
                    var toggle = ToggleRequested ?? ShowRequested;
                    if (toggle is not null) Avalonia.Threading.Dispatcher.UIThread.Post(toggle);
                }
                else if (string.Equals(line, "show", StringComparison.Ordinal))
                {
                    var show = ShowRequested;
                    if (show is not null) Avalonia.Threading.Dispatcher.UIThread.Post(show);
                }
                else if (line is not null && line.StartsWith("open:", StringComparison.Ordinal))
                {
                    var dir = line["open:".Length..];
                    var openDir = OpenDirectoryRequested;
                    if (openDir is not null && Directory.Exists(dir))
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => openDir(dir));
                    else if (ShowRequested is { } show)
                        Avalonia.Threading.Dispatcher.UIThread.Post(show);
                }
            }
            catch (Exception)
            {
                // A failed handshake must never take the desktop down; wait a moment and keep listening.
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }
}
