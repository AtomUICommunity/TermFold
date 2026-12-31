using System.Security.Cryptography;
using System.Text;

namespace TermFold.Data;

/// <summary>The remote file no longer matches the version the local edit started from.</summary>
public sealed class SftpConflictException() : Exception("The remote file changed since it was last synced.");

/// <summary>
/// Watches a locally edited copy of a remote file and uploads it back after a debounce. Content is
/// compared by SHA-256 so duplicate file-system events and no-op saves never cause a pointless upload.
/// </summary>
public sealed class SftpTempFileSync : IDisposable
{
    public const int DefaultDebounceMs = 500;
    public const long MaxEditBytes = 2L * 1024 * 1024;

    private readonly Func<string, CancellationToken, Task> _uploadAsync;
    private readonly Func<CancellationToken, Task<string>>? _remoteHashAsync;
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
    /// <summary>Why the last upload did not happen, or null once the local content is synced.</summary>
    public Exception? LastError { get; private set; }

    public event Action<DateTimeOffset>? Synced;
    public event Action<Exception, string>? Failed;

    /// <param name="remoteHashAsync">SHA-256 of the current remote content; enables conflict detection.</param>
    public SftpTempFileSync(string localPath, Func<string, CancellationToken, Task> uploadAsync, int debounceMs = DefaultDebounceMs,
        Func<CancellationToken, Task<string>>? remoteHashAsync = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localPath);
        ArgumentNullException.ThrowIfNull(uploadAsync);
        LocalPath = Path.GetFullPath(localPath);
        TempDirectory = Path.GetDirectoryName(LocalPath) ?? Path.GetTempPath();
        _uploadAsync = uploadAsync;
        _remoteHashAsync = remoteHashAsync;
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
        var safeName = Path.GetFileName(cleaned).TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..") safeName = "file";
        var key = (hostSpec ?? "") + "\0" + (remotePath ?? "");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        var dir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "termfold-sftp-edit", hash));
        var full = Path.GetFullPath(Path.Combine(dir, safeName));
        if (!full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            full = Path.Combine(dir, "file");
        return full;
    }

    /// <summary>Like <see cref="TempPathFor"/>, but never reuses a folder that may still hold an unsynced edit.</summary>
    public static string UnusedTempPathFor(string hostSpec, string remotePath, string fileName)
    {
        var path = TempPathFor(hostSpec, remotePath, fileName);
        var name = Path.GetFileName(path);
        var directory = Path.GetDirectoryName(path)!;
        var candidate = directory;
        for (var i = 2; Directory.Exists(candidate); i++) candidate = $"{directory}-{i}";
        return Path.Combine(candidate, name);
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
                    // Not cancelable: killing sftp halfway through a put leaves a truncated remote file.
                    await SyncNowAsync(CancellationToken.None).ConfigureAwait(false);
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
    /// Throws <see cref="SftpConflictException"/> when the remote changed, unless <paramref name="overwriteRemote"/> is set.
    /// </summary>
    public async Task<bool> SyncNowAsync(CancellationToken cancellationToken = default, bool overwriteRemote = false)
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
            string lastHash;
            lock (_gate) lastHash = _lastHash;
            if (hash == lastHash && !overwriteRemote)
            {
                LastError = null;
                return false;
            }
            try
            {
                var remoteHash = overwriteRemote || _remoteHashAsync is null
                    ? lastHash
                    : await _remoteHashAsync(cancellationToken).ConfigureAwait(false);
                // A remote that already holds this content needs no upload, only a new baseline.
                if (remoteHash != hash || overwriteRemote)
                {
                    if (remoteHash != lastHash) throw new SftpConflictException();
                    hash = await UploadSnapshotAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                LastError = ex;
                throw;
            }
            LastError = null;
            lock (_gate) _lastHash = hash;
            Interlocked.Increment(ref _uploadCount);
            LastSyncedAt = DateTimeOffset.Now;
            Synced?.Invoke(LastSyncedAt.Value);
            return true;
        }
        finally { _uploadGate.Release(); }
    }

    /// <summary>
    /// Uploads a private copy and returns its hash. The editor may save again while the remote is being checked or
    /// written; the recorded baseline has to describe what was sent, or the next save looks like a remote conflict.
    /// </summary>
    private async Task<string> UploadSnapshotAsync(CancellationToken cancellationToken)
    {
        // Keep an immutable snapshot while the editor continues to save the local copy.
        var directory = Path.Combine(TempDirectory, ".upload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var snapshot = Path.Combine(directory, Path.GetFileName(LocalPath));
            // File.Copy would fail while an editor still holds the file open for writing.
            using (var source = new FileStream(LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var target = File.Create(snapshot))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }
            var hash = HashFile(snapshot);
            await _uploadAsync(snapshot, cancellationToken).ConfigureAwait(false);
            return hash;
        }
        finally { CleanupDirectory(directory); }
    }

    /// <summary>
    /// Stops watching and deletes the temporary directory holding the local copy. Returns false when the copy
    /// was kept because it holds changes that never reached the remote.
    /// </summary>
    public bool Stop(bool cleanup = true)
    {
        FileSystemWatcher? watcher;
        CancellationTokenSource? debounce;
        lock (_gate)
        {
            if (_disposed) return true;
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
        if (!cleanup) return true;
        // Wait briefly for any active upload to finish before removing TempDirectory.
        if (!_uploadGate.Wait(TimeSpan.FromSeconds(2))) return false;
        try
        {
            if (HasUnsyncedChanges()) return false;
            CleanupDirectory(TempDirectory);
            return true;
        }
        finally { _uploadGate.Release(); }
    }

    private bool HasUnsyncedChanges()
    {
        if (!File.Exists(LocalPath)) return false;
        try { return HashFile(LocalPath) != LastSyncedHash; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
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
