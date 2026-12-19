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
/// <para>The identity is derived from <see cref="Program.DataDirectory"/>, so the verification runs (which
/// point TERMFOLD_DATA at an evidence folder) never collide with a real desktop or with each other.</para>
/// <para>Windows claims a named mutex. Linux and macOS lock a file in the data directory instead: .NET scopes a
/// named mutex there to the terminal SESSION, and every terminal tab, the app menu and autostart each run in
/// their own, so two launches from different places both "owned" the mutex and both opened a window. The
/// file lock (flock) is per file, whatever the session, and the kernel drops it if the process dies.</para>
/// </remarks>
internal static class SingleInstance
{
    private static IDisposable? _claim;
    private static string _identity = "";

    /// <summary>Set by the main window: brought to front when another launch asks for it.</summary>
    internal static Action? ShowRequested { get; set; }
    /// <summary>Set by the main window: toggles show/hide when launched with --toggle.</summary>
    internal static Action? ToggleRequested { get; set; }
    /// <summary>Set by the primary window: opens a secondary window when another launch passes --new-window.</summary>
    internal static Action? NewWindowRequested { get; set; }

    private static string PipeName => _identity + ".show";

    internal static bool TryAcquire()
    {
        _identity = BuildIdentity();
        IDisposable? claim;
        try
        {
            claim = TryClaim();
        }
        catch (UnauthorizedAccessException)
        {
            // Another user already owns this name; their window is not ours to surface.
            return false;
        }
        if (claim is null)
        {
            // An older updater (<=0.2.6) held SingleInstance during its 8s health check of the new build.
            // If an updater process is running from Updates/, wait for it to finish and release the claim
            // instead of signalling its dummy pipe and exiting (which triggers a rollback).
            if (!IsUpdaterRunning() && SignalRunningInstance()) return false;
            var attempts = IsUpdaterRunning() ? 80 : 20;
            for (var attempt = 0; attempt < attempts && claim is null; attempt++)
            {
                Thread.Sleep(150);
                claim = TryClaim();
            }
            if (claim is null) return false;
        }
        _claim = claim;
        _ = Task.Run(ListenAsync);
        return true;
    }

    /// <summary>The ownership claim for this data directory, or null when another process holds it.</summary>
    private static IDisposable? TryClaim()
    {
        if (OperatingSystem.IsWindows())
        {
            var mutex = new Mutex(initiallyOwned: true, @"Local\" + _identity, out var owned);
            if (owned) return mutex;
            mutex.Dispose();
            return null;
        }
        return TryLockFile(LockFilePath);
    }

    /// <summary>The lock file Linux and macOS claim; it lives in the data directory it guards.</summary>
    internal static string LockFilePath => Path.Combine(Program.DataDirectory, "ui.lock");

    /// <summary>
    /// An exclusive lock on <paramref name="path"/>, or null when another process holds it. FileShare.None is
    /// flock(LOCK_EX | LOCK_NB) on Unix: the kernel releases it when the process exits, even after a crash, so
    /// a stale file never blocks a start.
    /// </summary>
    internal static FileStream? TryLockFile(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Drops the ownership claim as the process exits so the next launch can take it.</summary>
    internal static void Release()
    {
        _claim?.Dispose();
        _claim = null;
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
                var command = Program.NewWindowRequested
                    ? "new-window"
                    : Program.ToggleRequested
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
                if (string.Equals(line, "new-window", StringComparison.Ordinal))
                {
                    var newWindow = NewWindowRequested;
                    if (newWindow is not null) Avalonia.Threading.Dispatcher.UIThread.Post(newWindow);
                    else if (ShowRequested is { } fallback) Avalonia.Threading.Dispatcher.UIThread.Post(fallback);
                }
                else if (string.Equals(line, "toggle", StringComparison.Ordinal))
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
