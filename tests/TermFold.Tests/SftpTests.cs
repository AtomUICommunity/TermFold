using TermFold.Data;

namespace TermFold.Tests;

public sealed class SftpTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tf-sftp-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string NewFile(string folder, string content)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, "a.txt");
        File.WriteAllText(path, content);
        return path;
    }

    private static string Hash(string content) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));

    [Fact]
    public async Task Edit_sync_does_not_overwrite_a_remote_changed_by_someone_else()
    {
        var local = NewFile("local", "base");
        var remote = "base";
        // The long debounce keeps the watcher out of the way; the test drives every sync itself.
        var sync = new SftpTempFileSync(local, (path, _) => { remote = File.ReadAllText(path); return Task.CompletedTask; },
            debounceMs: 60_000, remoteHashAsync: _ => Task.FromResult(Hash(remote)));
        sync.Start();

        File.WriteAllText(local, "mine");
        Assert.True(await sync.SyncNowAsync());
        Assert.Equal("mine", remote);

        remote = "theirs";
        File.WriteAllText(local, "mine 2");
        await Assert.ThrowsAsync<SftpConflictException>(() => sync.SyncNowAsync());
        Assert.Equal("theirs", remote);
        Assert.IsType<SftpConflictException>(sync.LastError);

        Assert.True(await sync.SyncNowAsync(overwriteRemote: true));
        Assert.Equal("mine 2", remote);
        Assert.Null(sync.LastError);
        Assert.True(sync.Stop());
        Assert.False(File.Exists(local));
    }

    [Fact]
    public async Task Edit_sync_accepts_a_remote_that_already_has_the_same_content()
    {
        var local = NewFile("local", "base");
        var uploads = 0;
        using var sync = new SftpTempFileSync(local, (_, _) => { uploads++; return Task.CompletedTask; },
            debounceMs: 60_000, remoteHashAsync: _ => Task.FromResult(Hash("same")));
        sync.Start();
        File.WriteAllText(local, "same");
        Assert.True(await sync.SyncNowAsync());
        Assert.Equal(0, uploads);
        Assert.False(await sync.SyncNowAsync());
    }

    [Fact]
    public async Task Stopping_keeps_a_local_copy_that_was_never_uploaded()
    {
        var local = NewFile("local", "base");
        var sync = new SftpTempFileSync(local, (_, _) => Task.FromException(new IOException("offline")), debounceMs: 60_000);
        sync.Start();
        File.WriteAllText(local, "unsynced");
        await Assert.ThrowsAsync<IOException>(() => sync.SyncNowAsync());

        Assert.False(sync.Stop(cleanup: true));
        Assert.Equal("unsynced", File.ReadAllText(local));
    }

    [Fact]
    public async Task A_newer_save_does_not_cancel_the_upload_in_progress()
    {
        var local = NewFile("local", "base");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstToken = default;
        var uploads = 0;
        var sync = new SftpTempFileSync(local, async (path, token) =>
        {
            if (Interlocked.Increment(ref uploads) == 1)
            {
                firstToken = token;
                started.SetResult();
                await release.Task;
                return;
            }
            second.TrySetResult(File.ReadAllText(path));
        }, debounceMs: 30);
        sync.Start();
        File.WriteAllText(local, "first");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        File.WriteAllText(local, "second");
        await Task.Delay(300);
        Assert.False(firstToken.IsCancellationRequested);
        release.SetResult();
        Assert.Equal("second", await second.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        sync.Stop();
    }

    [Fact]
    public async Task Saving_during_an_upload_does_not_look_like_a_remote_conflict()
    {
        var local = NewFile("local", "base");
        var remote = "base";
        var saveDuringCheck = true;
        using var sync = new SftpTempFileSync(local, (path, _) =>
        {
            Assert.Equal("a.txt", Path.GetFileName(path));
            remote = File.ReadAllText(path);
            return Task.CompletedTask;
        }, debounceMs: 60_000, remoteHashAsync: _ =>
        {
            var hash = Hash(remote);
            if (saveDuringCheck) File.WriteAllText(local, "second");
            saveDuringCheck = false;
            return Task.FromResult(hash);
        });
        sync.Start();
        File.WriteAllText(local, "first");
        Assert.True(await sync.SyncNowAsync());
        File.WriteAllText(local, "third");
        Assert.True(await sync.SyncNowAsync());
        Assert.Equal("third", remote);
    }

    [Fact]
    public void A_leftover_edit_folder_is_not_reused()
    {
        var host = "host-" + Guid.NewGuid().ToString("N");
        var first = SftpTempFileSync.UnusedTempPathFor(host, "/etc/a.txt", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        try
        {
            var next = SftpTempFileSync.UnusedTempPathFor(host, "/etc/a.txt", "a.txt");
            Assert.NotEqual(first, next);
            Assert.Equal("a.txt", Path.GetFileName(next));
            Assert.False(Directory.Exists(Path.GetDirectoryName(next)));
        }
        finally { Directory.Delete(Path.GetDirectoryName(first)!); }
    }

    // The tests below run the real sftp client against a local sftp-server process ("sftp -D"), without SSH.
    private static string? LocalServerSpec()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.SystemDirectory, "OpenSSH", "sftp-server.exe")]
            : ["/usr/lib/openssh/sftp-server", "/usr/libexec/openssh/sftp-server", "/usr/lib/ssh/sftp-server", "/usr/libexec/sftp-server"];
        var server = candidates.FirstOrDefault(File.Exists);
        return server is null ? null : $"-D {server.Replace('\\', '/')}";
    }

    private static string RemotePath(string path) =>
        OperatingSystem.IsWindows() ? "/" + path.Replace('\\', '/') : path;

    [Fact]
    public async Task Failed_transfers_are_reported_as_failures()
    {
        if (LocalServerSpec() is not { } spec) return;
        var local = NewFile("local", "mine");
        var remote = RemotePath(Directory.CreateDirectory(Path.Combine(_root, "remote")).FullName);

        await SftpService.UploadAsync(spec, local, remote);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_root, "remote", "a.txt")));
        Assert.Contains(await SftpService.ListAsync(spec, remote), e => e.Name == "a.txt");
        var copy = Path.Combine(_root, "copy.txt");
        await SftpService.DownloadAsync(spec, remote + "/a.txt", copy);
        Assert.Equal("mine", File.ReadAllText(copy));

        var missing = remote + "/missing";
        await Assert.ThrowsAsync<InvalidOperationException>(() => SftpService.UploadAsync(spec, local, missing));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SftpService.DownloadAsync(spec, missing, copy));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SftpService.ListAsync(spec, missing));
    }

    [Fact]
    public async Task Editing_a_remote_file_uploads_changes_and_detects_conflicts()
    {
        if (LocalServerSpec() is not { } spec) return;
        var remoteFile = NewFile("remote", "base");
        var sync = await SftpService.EditRemoteFileAsync(spec, RemotePath(Path.GetDirectoryName(remoteFile)!),
            new SftpEntry("a.txt", false, 4, ""), _ => { });
        try
        {
            File.WriteAllText(sync.LocalPath, "mine");
            // The watcher may win the race; either way the content has to arrive.
            await sync.SyncNowAsync();
            Assert.Equal("mine", File.ReadAllText(remoteFile));

            File.WriteAllText(remoteFile, "theirs");
            File.WriteAllText(sync.LocalPath, "mine 2");
            await Assert.ThrowsAsync<SftpConflictException>(() => sync.SyncNowAsync());
            Assert.Equal("theirs", File.ReadAllText(remoteFile));
            Assert.False(sync.Stop());
            Assert.Equal("mine 2", File.ReadAllText(sync.LocalPath));
        }
        finally
        {
            sync.Stop();
            SftpTempFileSync.CleanupDirectory(sync.TempDirectory);
        }
    }
}
