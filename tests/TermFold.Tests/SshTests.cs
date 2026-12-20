using TermFold.Data;
using TermFold.SessionHost;

namespace TermFold.Tests;

public sealed class SshTests
{
    [Fact]
    public void SshConfig_parser_reads_hosts_options_forwards_and_include_globs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tf-ssh-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "conf.d"));
            File.WriteAllText(Path.Combine(dir, "conf.d", "10-work.conf"), """
                Host work-box
                    HostName 10.0.0.5
                    User alice
                    Port 2222
                    IdentityFile ~/.ssh/id_work
                    ProxyJump bastion
                    ServerAliveInterval 45
                    LocalForward 8080 localhost:80
                    RemoteForward 9000 localhost:3000
                    DynamicForward 1080
                """);
            File.WriteAllText(Path.Combine(dir, "config"), """
                # global comment
                Host bastion prod
                    HostName bastion.example.com
                    User ops
                Include conf.d/*.conf
                Host *.wild
                    HostName ignored
                """);
            var hosts = SshConfigParser.ParseFile(Path.Combine(dir, "config"));
            Assert.Equal(3, hosts.Count);
            var work = hosts.Single(h => h.Alias == "work-box");
            Assert.Equal("10.0.0.5", work.HostName);
            Assert.Equal("alice", work.User);
            Assert.Equal(2222, work.Port);
            Assert.Equal("~/.ssh/id_work", work.IdentityFile);
            Assert.Equal("bastion", work.ProxyJump);
            Assert.Equal(45, work.ServerAliveInterval);
            Assert.Equal(["8080 localhost:80"], work.LocalForwards);
            Assert.Equal(["9000 localhost:3000"], work.RemoteForwards);
            Assert.Equal(["1080"], work.DynamicForwards);
            Assert.Contains(hosts, h => h.Alias == "prod" && h.HostName == "bastion.example.com");
            Assert.DoesNotContain(hosts, h => h.Alias.Contains('*'));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Ssh_arguments_place_options_before_destination()
    {
        var config = new SshHostConfig("prod", "prod.example.com", "alice", 2222, "/key", "bastion", 30,
            ["8080:localhost:80"], ["9000:localhost:3000"], ["1080"]);
        var args = SshConfigParser.BuildArguments(config);
        Assert.Equal("-p", args[0]);
        Assert.Contains("ServerAliveInterval=30", args);
        Assert.Contains("-L", args);
        Assert.Contains("8080:localhost:80", args);
        Assert.Equal("alice@prod.example.com", args[^1]);
    }

    [Fact]
    public void Sftp_ls_output_parses_directories_and_files()
    {
        const string output = """
            sftp> ls -la
            drwxr-xr-x    2 alice group     4096 Jan 01 12:00 .
            drwxr-xr-x    3 alice group     4096 Jan 01 12:00 ..
            drwxr-xr-x    2 alice group     4096 Jan 01 12:00 src
            -rw-r--r--    1 alice group     1234 Jan 01 12:00 README.md
            """;
        var entries = SftpService.ParseList(output);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Name == "src" && e.IsDirectory);
        Assert.Contains(entries, e => e.Name == "README.md" && !e.IsDirectory && e.Size == 1234);
        Assert.Contains("load 0.12 0.20 0.15", SftpService.SummarizeMetrics("0.12 0.20 0.15 1/100 123\nMem: 100 20 80 10 10 0\n"));
    }

    [Fact]
    public void Ssh_reconnect_policy_uses_backoff_and_255_exit()
    {
        Assert.Equal(3, SshReconnectPolicy.AttemptsAfterExit(3, TimeSpan.FromSeconds(29.99)));
        Assert.Equal(0, SshReconnectPolicy.AttemptsAfterExit(3, TimeSpan.FromSeconds(30)));
        Assert.False(SshReconnectPolicy.ShouldAutoReconnect("ssh.exe", -1));
        Assert.True(SshReconnectPolicy.ShouldAutoReconnect("/usr/bin/ssh", 255));
        Assert.False(SshReconnectPolicy.ShouldAutoReconnect("/usr/bin/ssh", 1));
        Assert.False(SshReconnectPolicy.ShouldAutoReconnect("pwsh", 255));
        Assert.Equal(TimeSpan.FromSeconds(1), SshReconnectPolicy.DelayForAttempt(0));
        Assert.Equal(TimeSpan.FromSeconds(2), SshReconnectPolicy.DelayForAttempt(1));
        Assert.Equal(TimeSpan.FromSeconds(4), SshReconnectPolicy.DelayForAttempt(2));
        Assert.Equal(TimeSpan.FromSeconds(4), SshReconnectPolicy.DelayForAttempt(99));
    }

    [Fact]
    public void Wsl_launch_gets_cd_argument_unless_already_present()
    {
        var args = EnvironmentResolver.AppendWslWorkingDirectory("C:\\Windows\\System32\\wsl.exe", ["-d", "Ubuntu"], "D:\\work\\shop");
        Assert.Equal(["-d", "Ubuntu", "--cd", "D:\\work\\shop"], args);
        var existing = EnvironmentResolver.AppendWslWorkingDirectory("wsl.exe", ["-d", "Ubuntu", "--cd", "/home"], "D:\\work");
        Assert.Equal(["-d", "Ubuntu", "--cd", "/home"], existing);
        Assert.Equal(["-d", "Ubuntu"], EnvironmentResolver.AppendWslWorkingDirectory("pwsh.exe", ["-d", "Ubuntu"], "D:\\work"));
    }

    [Fact]
    public void Wsl_osc7_paths_map_to_windows_drive_or_wsl_unc()
    {
        Assert.True(OscDirectoryTracker.TryMapWslPath("/mnt/c/Users/me/project", "Ubuntu", out var drive));
        Assert.Equal("C:\\Users\\me\\project", drive);
        Assert.True(OscDirectoryTracker.TryMapWslPath("/home/me/project", "Ubuntu", out var unc));
        Assert.Equal("\\\\wsl$\\Ubuntu\\home\\me\\project", unc);
        var tracker = new OscDirectoryTracker("Ubuntu");
        var obs = tracker.FeedAll("\u001b]7;file://desktop/home/me/app\u0007"u8);
        Assert.Equal("\\\\wsl$\\Ubuntu\\home\\me\\app", obs.Directory);
        var driveObs = new OscDirectoryTracker("Ubuntu").FeedAll("\u001b]7;file://desktop/mnt/d/repo\u0007"u8);
        Assert.Equal("D:\\repo", driveObs.Directory);
    }

    [Fact]
    public void Ssh_host_spec_is_built_from_session_arguments()
    {
        var session = new TermFold.Protocol.SessionInfo
        {
            Id = "s", Name = "s", Executable = "ssh", Arguments = ["-p", "2200", "alice@host"],
            WorkingDirectory = ".", Launch = new TermFold.Protocol.LaunchSpec { Executable = "ssh", Arguments = ["-p", "2200", "alice@host"] }
        };
        Assert.Equal("-P 2200 alice@host", TermFold.Desktop.MainWindow.SshHostSpecFor(session));
    }

    [Fact]
    public void TryInferSshTargetFromTitle_extracts_user_and_host()
    {
        Assert.Equal("root@10.0.0.5", TermFold.Desktop.MainWindow.TryInferSshTargetFromTitle("ssh -p 2222 root@10.0.0.5"));
        Assert.Equal("alice@prod-box", TermFold.Desktop.MainWindow.TryInferSshTargetFromTitle("alice@prod-box: ~/app"));
        Assert.Null(TermFold.Desktop.MainWindow.TryInferSshTargetFromTitle("PowerShell 7"));
    }

    [Fact]
    public void SftpService_ParseList_handles_acl_suffix_and_iso_dates()
    {
        var sample = """
            sftp> ls -la
            drwx******    ? root     root         4096 Dec 19 13:55 .
            drwx******    ? root     root         4096 Dec  3 17:46 ..
            drwxr-xr-x+   2 root root 4096 Dec 17 16:00 .cache
            -rw-******    ? root     root     37410944 Dec 17 10:09 TermFold-0.2.54-win-x64.zip
            -rw-r--r--    1 root root 12345 2026-12-19 13:42 TermFold.zip
            """;
        var entries = SftpService.ParseList(sample);
        Assert.Equal(3, entries.Count);
        Assert.True(entries[0].IsDirectory);
        Assert.Equal(".cache", entries[0].Name);
        Assert.False(entries[1].IsDirectory);
        Assert.Equal("TermFold-0.2.54-win-x64.zip", entries[1].Name);
        Assert.Equal(37410944, entries[1].Size);
        Assert.False(entries[2].IsDirectory);
        Assert.Equal("TermFold.zip", entries[2].Name);
        Assert.Equal(12345, entries[2].Size);
    }

    [Fact]
    public void Remote_osc7_and_title_cd_paths_are_extracted_without_breaking_local_ignore()
    {
        var tracker = new OscDirectoryTracker();
        var obs = tracker.FeedAll("\u001b]7;file://prod-server/var/log/nginx\u0007"u8);
        Assert.Null(obs.Directory);
        Assert.Equal("/var/log/nginx", obs.RemoteDirectory);
        Assert.Equal("/etc/nginx", TermFold.Desktop.MainWindow.TryExtractRemotePathFromTitle("root@box: /etc/nginx"));
        Assert.Equal("app", TermFold.Desktop.MainWindow.TryExtractRemotePathFromTitle("root@box:~/app"));
        Assert.Equal("/var/log", TermFold.Desktop.MainWindow.TryExtractLastCdPath("-> ~ cd /etc\n-> etc cd /var/log\n"));
        Assert.Equal("/etc", TermFold.Desktop.MainWindow.TryExtractLastCdPath("➜  ~ cd /etc\n➜  etc "));
        Assert.Equal("/etc/nginx", TermFold.Desktop.MainWindow.TryExtractLastCdPath("➜  nginx pwd\n/etc/nginx\n➜  nginx "));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var start = Environment.TickCount64;
        while (Environment.TickCount64 - start < timeoutMs)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.True(condition(), "condition was not met before timeout");
    }

    [Fact]
    public async Task Sftp_temp_file_sync_hashes_and_debounces_auto_upload()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tf-sftp-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var local = Path.Combine(dir, "file.txt");
        await File.WriteAllTextAsync(local, "initial");
        var uploads = new List<string>();
        var gate = new object();
        Task Upload(string path, CancellationToken _)
        {
            lock (gate) uploads.Add(File.ReadAllText(path));
            return Task.CompletedTask;
        }
        var sync = new SftpTempFileSync(local, Upload, debounceMs: 80);
        try
        {
            Assert.True(SftpTempFileSync.IsEditableSize(1024));
            Assert.False(SftpTempFileSync.IsEditableSize(SftpTempFileSync.MaxEditBytes + 1));
            var planned = SftpTempFileSync.TempPathFor("host-a", "/etc/nginx.conf", "nginx.conf");
            Assert.Contains(Path.Combine("termfold-sftp-edit"), planned);
            Assert.EndsWith("nginx.conf", planned);

            sync.Start();
            Assert.True(sync.IsWatching);

            // Saving identical bytes must not upload.
            await File.WriteAllTextAsync(local, "initial");
            await Task.Delay(250);
            Assert.Empty(uploads);
            Assert.False(await sync.SyncNowAsync());

            // A real change triggers one debounced upload.
            await File.WriteAllTextAsync(local, "v2");
            await WaitUntilAsync(() => { lock (gate) return uploads.Count == 1; });
            Assert.Equal("v2", uploads[0]);
            Assert.False(await sync.SyncNowAsync());
            Assert.Equal(1, sync.UploadCount);

            // Rapid writes inside the debounce window collapse into one upload of the final content.
            // Don't yield to the test scheduler between writes. Under load a 15 ms delay
            // can resume after the 80 ms debounce and legitimately trigger two uploads.
            File.WriteAllText(local, "v3");
            File.WriteAllText(local, "v4");
            await WaitUntilAsync(() => { lock (gate) return uploads.Count >= 2; });
            await Task.Delay(200);
            lock (gate)
            {
                Assert.Equal(new[] { "v2", "v4" }, uploads);
            }
        }
        finally
        {
            var tempDir = sync.TempDirectory;
            sync.Stop(cleanup: true);
            Assert.False(Directory.Exists(tempDir));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Ssh_host_metadata_round_trips_through_source_generated_json_and_sorts_by_favorite_group_alias()
    {
        var settings = new AppSettings
        {
            SshHosts =
            {
                new SshHostMetadata { HostAlias = "z", Group = "Dev", IsFavorite = true, Note = "favorite" },
                new SshHostMetadata { HostAlias = "a", Group = "Prod" },
                new SshHostMetadata { HostAlias = "c", Group = "Prod" },
                new SshHostMetadata { HostAlias = "b", Group = "Dev" }
            }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(settings, DataJsonContext.Instance.AppSettings);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, DataJsonContext.Instance.AppSettings)!;
        Assert.Equal(4, back.SshHosts.Count);
        var z = back.SshHosts.Single(m => m.HostAlias == "z");
        Assert.True(z.IsFavorite);
        Assert.Equal("Dev", z.Group);
        Assert.Equal("favorite", z.Note);
        Assert.NotNull(DataJsonContext.Instance.GetTypeInfo(typeof(SshHostMetadata)));
        Assert.NotNull(DataJsonContext.Instance.GetTypeInfo(typeof(List<SshHostMetadata>)));

        var aliases = new[] { "u", "b", "a", "z", "c" };
        var sorted = SshHostMetadataOrdering.SortAliases(aliases, back.SshHosts);
        Assert.Equal(["z", "b", "a", "c", "u"], sorted);
        var configs = aliases.Select(alias => new SshHostConfig(alias, null, null, null, null, null, 30, [], [], [])).ToList();
        Assert.Equal(["z", "b", "a", "c", "u"], SshHostMetadataOrdering.Sort(configs, back.SshHosts).Select(h => h.Alias));
        Assert.Equal("★ [Dev] z", SshHostMetadataOrdering.DisplayLabel("z", z));
        Assert.Equal("[Prod] a", SshHostMetadataOrdering.DisplayLabel("a", SshHostMetadataOrdering.FindMetadata(back.SshHosts, "a")));
    }
}
