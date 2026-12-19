using System.Security.Cryptography;
using System.Text;

namespace TermFold.Data;

/// <summary>
/// Watches a locally edited copy of a remote file and uploads it back after a debounce. Content is
/// compared by SHA-256 so duplicate file-system events and no-op saves never cause a pointless upload.
/// </summary>
public sealed class SftpTempFileSync : IDisposable
{
    public const int DefaultDebounceMs = 500;
    public const long MaxEditBytes = 2L * 1024 * 1024;

    private readonly Func<string, CancellationToken, Task> _uploadAsync;
    private readonly int _debounceMs;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _uploadGate = new(1, 1);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounce;
    private string _lastHash = "";
    private bool _disposed;
    private int _uploadCount;

    public string LocalPath { get; }
    public string TempDirectory { get; }
    public int UploadCount => Volatile.Read(ref _uploadCount);
    public string LastSyncedHash { get { lock (_gate) return _lastHash; } }
    public DateTimeOffset? LastSyncedAt { get; private set; }
    public bool IsWatching => _watcher is not null;

    public event Action<DateTimeOffset>? Synced;
    public event Action<Exception, string>? Failed;

    public SftpTempFileSync(string localPath, Func<string, CancellationToken, Task> uploadAsync, int debounceMs = DefaultDebounceMs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(uploadAsync);
        LocalPath = Path.GetFullPath(localPath);
        TempDirectory = Path.GetDirectoryName(LocalPath) ?? Path.GetTempPath();
        _uploadAsync = uploadAsync;
        _debounceMs = Math.Max(10, debounceMs);
    }

    public SftpTempFileSync(string localPath, Func<string, Task> uploadAsync, int debounceMs = DefaultDebounceMs)
        : this(localPath, (path, _) => uploadAsync(path), debounceMs) { }

    public static bool IsEditableSize(long size) => size >= 0 && size <= MaxEditBytes;

    /// <summary>Stable temporary path per host/remote path; the hash keeps same-named files apart.</summary>
    public static string TempPathFor(string hostSpec, string remotePath, string fileName)
    {
        var raw = (fileName ?? "").Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Where(c => !invalid.Contains(c) && c != '/' && c != '\\').ToArray()).Trim();
        var safeName = Path.GetFileName(cleaned);
        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..") safeName = "file";
        var key = (hostSpec ?? "") + "\0" + (remotePath ?? "");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        var dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "termfold-sftp-edit", hash));
        var full = Path.GetFullPath(Path.Combine(dir, safeName));
        if (!full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            full = Path.Combine(dir, "file");
        return full;
    }

    public static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>Starts watching the file. The current content is the baseline and is not uploaded.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_watcher is not null) return;
            _lastHash = File.Exists(LocalPath) ? HashFile(LocalPath) : "";
            var watcher = new FileSystemWatcher(TempDirectory)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime
            };
            watcher.Changed += OnFileEvent;
            watcher.Created += OnFileEvent;
            watcher.Renamed += OnRenamed;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (!string.Equals(Path.GetFullPath(e.FullPath), LocalPath, StringComparison.OrdinalIgnoreCase)) return;
        ScheduleDebounce();
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (!string.Equals(Path.GetFullPath(e.FullPath), LocalPath, StringComparison.OrdinalIgnoreCase)) return;
        ScheduleDebounce();
    }

    private void ScheduleDebounce()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var previous = _debounce;
            var current = new CancellationTokenSource();
            _debounce = current;
            var token = current.Token;
            try { previous?.Cancel(); } catch { }
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(_debounceMs, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested) return;
                    await SyncNowAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { Failed?.Invoke(ex, LocalPath); }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(_debounce, current)) _debounce = null;
                    }
                    try { current.Dispose(); } catch { }
                }
            });
        }
    }

    /// <summary>
    /// Compares the current content hash with the last synced one and uploads only when it changed.
    /// Public so a host (or a unit test) can force a check after an editor finishes writing.
    /// </summary>
    public async Task<bool> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) { if (_disposed) return false; }
        if (!File.Exists(LocalPath)) return false;
        await _uploadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate) { if (_disposed) return false; }
            if (!File.Exists(LocalPath)) return false;
            string hash;
            try { hash = HashFile(LocalPath); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            lock (_gate)
            {
                if (hash == _lastHash) return false;
            }
            await _uploadAsync(LocalPath, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (!_disposed) _lastHash = hash;
            }
            Interlocked.Increment(ref _uploadCount);
            LastSyncedAt = DateTimeOffset.Now;
            Synced?.Invoke(LastSyncedAt.Value);
            return true;
        }
        finally { _uploadGate.Release(); }
    }

    /// <summary>Stops watching and deletes the temporary directory holding the local copy.</summary>
    public void Stop(bool cleanup = true)
    {
        FileSystemWatcher? watcher;
        CancellationTokenSource? debounce;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            watcher = _watcher;
            _watcher = null;
            debounce = _debounce;
            _debounce = null;
        }
        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnFileEvent;
            watcher.Created -= OnFileEvent;
            watcher.Renamed -= OnRenamed;
            watcher.Dispose();
        }
        try { debounce?.Cancel(); } catch { }
        if (cleanup)
        {
            // Wait briefly for any active upload to finish before removing TempDirectory.
            var acquired = false;
            try { acquired = _uploadGate.Wait(TimeSpan.FromSeconds(2)); } catch { }
            try { CleanupDirectory(TempDirectory); }
            finally { if (acquired) _uploadGate.Release(); }
        }
    }

    public void Dispose() => Stop();

    public static void CleanupDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch { }
    }
}
