using TermFold.Data;
using TermFold.Desktop;
using TermFold.Desktop.Localization;

namespace TermFold.Tests;

public sealed class FileReviewTests
{
    private static string Source(string path)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "TermFold.slnx")))
        {
            root = root.Parent;
        }
        return File.ReadAllText(Path.Combine(root!.FullName, "src", path));
    }

    [Fact]
    public void A04_file_operations_must_not_read_a_different_host_after_a_picker()
    {
        var source = Source("TermFold.Desktop/Controls/SftpSidebarPanel.cs");
        Assert.DoesNotContain("DownloadWithProgressAsync(_hostSpec", source);
        Assert.DoesNotContain("UploadAsync(_hostSpec", source);
        Assert.DoesNotContain("if (_loading ||", source);
    }

    [Fact]
    public void N06_drag_and_picker_uploads_use_conflict_resolution()
    {
        Assert.Contains("ResolveUploadConflictAsync", Source("TermFold.Desktop/Controls/SftpSidebarPanel.cs"));
    }

    [Fact]
    public void N13_background_metrics_cannot_prompt_for_passwords()
    {
        var service = Source("TermFold.Data/SftpService.cs");
        Assert.Contains("BatchMode=yes", service[service.IndexOf("RunRemoteAsync(", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void N09_Git_path_uses_the_shell_drop_quoting_policy()
    {
        Assert.Contains("FormatDroppedPaths", Source("TermFold.Desktop/MainWindow.Git.cs"));
    }

    [Theory]
    [InlineData("root")]
    [InlineData("100")]
    public void N07_ssh_login_is_not_an_sftp_rate_limit(string user)
    {
        var expected = MainWindow.SshHostSpecFromArgs(["-p", "2022", user + "@host"]);
        Assert.Equal(expected, MainWindow.SshHostSpecFromArgs(["-p", "2022", "-l", user, "host"]));
        Assert.Equal(expected, MainWindow.SshHostSpecFromArgs(["-p", "2022", "-l" + user, "host"]));
    }

    [Theory]
    [InlineData("a:b.txt")]
    [InlineData("quote\"me")]
    [InlineData(" a ")]
    [InlineData("trailing.")]
    public void B02_listing_preserves_exact_names_for_remote_edit(string name)
    {
        var entry = Assert.Single(SftpService.ParseList($"-rw-r--r-- 1 user group 3 Jan 01 12:00 {name}\r\n"));
        Assert.Equal(name, entry.Name);
    }

    private static void DeleteRepository(DirectoryInfo temp)
    {
        foreach (var file in temp.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.IsReadOnly)
            {
                file.IsReadOnly = false;
            }
        }
        temp.Delete(true);
    }

    private static async Task<string> SetupAsync(string dir, params string[] args)
    {
        var result = await new GitService().RunAsync(dir, args, CancellationToken.None);
        Assert.True(result.Succeeded, result.Error);
        return result.Output;
    }

    [Fact]
    public async Task B01_root_relative_path_from_nested_directory_does_not_touch_namesake()
    {
        var temp = Directory.CreateTempSubdirectory("tf-git-");
        try
        {
            var root = temp.CreateSubdirectory("中文 project").FullName;
            await SetupAsync(root, "init", "-q");
            var child = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
            const string name = "same [1].txt";
            File.WriteAllText(Path.Combine(root, name), "root version");
            File.WriteAllText(Path.Combine(child, name), "child version");
            var git = new GitService();
            Assert.True((await git.StageFileAsync(child, name)).Succeeded);
            var status = await git.GetStatusAsync(child);
            Assert.Contains(status.Entries, e => e.IndexStatus == 'A' && e.Path == name);
            var diff = await git.GetFileDiffAsync(child, name, true);
            Assert.Contains("root version", diff.Output);
            Assert.DoesNotContain("child version", diff.Output);
            Assert.True((await git.UnstageFileAsync(child, name)).Succeeded);
            Assert.DoesNotContain((await git.GetStatusAsync(root)).Entries, e => e.IndexStatus == 'A');
        }
        finally
        {
            DeleteRepository(temp);
        }
    }

    [Fact]
    public async Task N02_commit_rejection_reports_the_hook_output()
    {
        var temp = Directory.CreateTempSubdirectory("tf-hook-");
        try
        {
            var root = temp.FullName;
            await SetupAsync(root, "init", "-q");
            await SetupAsync(root, "config", "user.name", "Test User");
            await SetupAsync(root, "config", "user.email", "test@example.invalid");
            var hooks = temp.CreateSubdirectory("hooks").FullName;
            await SetupAsync(root, "config", "core.hooksPath", hooks.Replace('\\', '/'));
            var reject = Path.Combine(hooks, "pre-commit");
            File.WriteAllText(reject, "#!/bin/sh\necho 'test-hook-rejected' >&2\nexit 1\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(reject, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            await SetupAsync(root, "add", "--", "hooks/pre-commit");
            var result = await new GitService().CommitAsync(root, "must be rejected");
            Assert.False(result.Succeeded);
            Assert.Contains("test-hook-rejected", result.Error);
            Assert.False(File.Exists(Path.Combine(root, ".git", "index.lock")));
        }
        finally
        {
            DeleteRepository(temp);
        }
    }

    private static async Task<(DirectoryInfo Temp, string Root)> RepositoryWithSlowHookAsync(int seconds)
    {
        var temp = Directory.CreateTempSubdirectory("tf-hook-");
        var root = temp.FullName;
        await SetupAsync(root, "init", "-q");
        await SetupAsync(root, "config", "user.name", "Test User");
        await SetupAsync(root, "config", "user.email", "test@example.invalid");
        var hooks = temp.CreateSubdirectory("hooks").FullName;
        await SetupAsync(root, "config", "core.hooksPath", hooks.Replace('\\', '/'));
        var hook = Path.Combine(hooks, "pre-commit");
        File.WriteAllText(hook, $"#!/bin/sh\nsleep {seconds}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        await SetupAsync(root, "add", "--", "hooks/pre-commit");
        return (temp, root);
    }

    [Fact]
    public async Task N02_a_commit_outlives_the_query_timeout()
    {
        var (temp, root) = await RepositoryWithSlowHookAsync(4);
        try
        {
            var result = await new GitService(timeout: TimeSpan.FromSeconds(3)).CommitAsync(root, "slow hook");
            Assert.True(result.Succeeded, result.Error);
        }
        finally
        {
            DeleteRepository(temp);
        }
    }

    [Fact]
    public async Task N02_a_cancelled_commit_leaves_no_lock_and_no_commit()
    {
        var (temp, root) = await RepositoryWithSlowHookAsync(30);
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GitService().CommitAsync(root, "cancelled", cancel.Token));
            Assert.False(File.Exists(Path.Combine(root, ".git", "index.lock")));
            Assert.False((await new GitService().RunAsync(root, ["rev-parse", "HEAD"], CancellationToken.None)).Succeeded);
        }
        finally
        {
            // The hook's shell may take a moment to let go of the folder.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    DeleteRepository(temp);
                    break;
                }
                catch (Exception ex) when (attempt < 20 && (ex is IOException or UnauthorizedAccessException))
                {
                    await Task.Delay(200);
                }
            }
        }
    }

    [Fact]
    public async Task E04_non_repository_error_is_localizable()
    {
        var temp = Directory.CreateTempSubdirectory("tf-norepo-");
        try
        {
            var status = await new GitService().GetStatusAsync(temp.FullName);
            Assert.False(status.Succeeded);
            foreach (var locale in new[] { "zh-CN", "zh-TW", "en-US" })
            {
                var table = Strings.Table(locale);
                Assert.True(table.ContainsKey("Error.Git.not-repository"));
                Assert.True(table.ContainsKey("Error.Update.invalid-version"));
                Assert.True(table.ContainsKey("RegionGuard.ProbeFailed"));
            }
        }
        finally
        {
            temp.Delete();
        }
    }
}
