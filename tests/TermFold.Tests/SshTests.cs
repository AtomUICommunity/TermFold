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
}
