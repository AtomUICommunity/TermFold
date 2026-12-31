using System.Security.Cryptography;
using TermFold.Data;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class UpdateSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("tf-update-test-").FullName;
    private string At(string name) => Path.Combine(_root, name);
    private readonly List<string> _links = [];
    public void Dispose()
    {
        foreach (var link in _links)
        {
            Directory.Delete(link); // The link only, never its target.
        }
        Directory.Delete(_root, true);
    }

    private static string Source(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TermFold.slnx")))
        {
            dir = dir.Parent;
        }
        return File.ReadAllText(Path.Combine(dir!.FullName, file));
    }

    [Fact]
    public void A01_Update_and_rollback_preserve_unrelated_files_in_place()
    {
        Directory.CreateDirectory(At("install/my-notes"));
        Directory.CreateDirectory(At("staging"));
        File.WriteAllText(At("install/TermFold.exe"), "old");
        File.WriteAllText(At("install/report.docx"), "report");
        File.WriteAllText(At("install/my-notes/a.txt"), "notes");
        File.WriteAllText(At("staging/TermFold.exe"), "new");

        UpdateInstaller.Swap(At("install"), At("staging"), At("backup"));
        Assert.Equal("report", File.ReadAllText(At("install/report.docx")));
        Assert.Equal("notes", File.ReadAllText(At("install/my-notes/a.txt")));
        Assert.False(File.Exists(At("backup/report.docx")));
        File.WriteAllText(At("install/report.docx"), "edit");
        UpdateInstaller.Rollback(At("install"), At("backup"));
        Assert.Equal("edit", File.ReadAllText(At("install/report.docx")));
        Assert.Equal("old", File.ReadAllText(At("install/TermFold.exe")));
    }

    private void Put(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
    }

    [Fact]
    public void A01_An_installation_older_than_the_file_list_updates_and_rolls_back()
    {
        string[] shipped = ["TermFold.exe", "uninstall.exe", "LICENSE", "conpty.dll", "x64/OpenConsole.exe", "Assets/app.ico",
            "Assets/Fonts/SymbolsNerdFont-LICENSE.txt", "cli/termfold.exe", "cli/x64/OpenConsole.exe", "host/shutdown-supported",
            "host/x64/OpenConsole.exe", "host/TermFold.SessionHost.exe"];
        foreach (var name in shipped)
        {
            Put("install/" + name, "old " + name);
            if (name != "uninstall.exe")
            {
                Put("staging/" + name, "new " + name);
            }
        }
        Put("install/host/mine.txt", "mine");
        UpdateInstaller.Swap(At("install"), At("staging"), At("backup"));
        Assert.All(shipped, name => Assert.Equal((name == "uninstall.exe" ? "old " : "new ") + name, File.ReadAllText(At("install/" + name))));
        UpdateInstaller.Rollback(At("install"), At("backup"));
        Assert.All(shipped, name => Assert.Equal("old " + name, File.ReadAllText(At("install/" + name))));
        Assert.Equal("mine", File.ReadAllText(At("install/host/mine.txt")));
    }

    [Fact]
    public void A01_A_foreign_file_with_an_incoming_name_stops_the_update_before_any_change()
    {
        Put("install/TermFold.exe", "old");
        Put("install/new.dll", "someone else's");
        Put("staging/TermFold.exe", "new");
        Put("staging/new.dll", "new");
        Assert.Throws<InstallFileConflictException>(() => UpdateInstaller.Swap(At("install"), At("staging"), At("backup")));
        Assert.Equal("old", File.ReadAllText(At("install/TermFold.exe")));
        Assert.Equal("someone else's", File.ReadAllText(At("install/new.dll")));
    }

    [Fact]
    public void A01_Uninstall_removes_product_files_and_keeps_edited_and_foreign_ones()
    {
        Put("install/TermFold.exe", "app");
        Put("install/licenses/a.txt", "license");
        Put("install/LICENSE", "text");
        InstallFiles.Seal(At("install"));
        Put("install/LICENSE", "edited");
        Put("install/report.docx", "report");
        InstallFiles.RemoveOwned(At("install"));
        Assert.Equal(["LICENSE", "report.docx"], Directory.EnumerateFileSystemEntries(At("install")).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void A01_A_briefly_locked_file_does_not_fail_the_update()
    {
        Put("install/TermFold.exe", "old");
        Put("staging/TermFold.exe", "new");
        var held = new FileStream(At("install/TermFold.exe"), FileMode.Open, FileAccess.Read, FileShare.Read);
        // A thread of its own: on a busy build machine the pool starts a queued task seconds later.
        var release = new Thread(() => { Thread.Sleep(500); held.Dispose(); });
        release.Start();
        UpdateInstaller.Swap(At("install"), At("staging"), At("backup"));
        release.Join();
        Assert.Equal("new", File.ReadAllText(At("install/TermFold.exe")));
    }

    private void Link(string link, string target)
    {
        Directory.CreateDirectory(At(target));
        _links.Add(At(link));
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(At(link), At(target));
            return;
        }
        // A junction, unlike a symbolic link, needs no special right.
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{At(link)}\" \"{At(target)}\"") { CreateNoWindow = true })!;
        made.WaitForExit();
        Assert.True(Directory.Exists(At(link)));
    }

    // /var on macOS and /home on some Linux systems are links; people also move folders and leave a junction.
    [Fact]
    public void A01_A_linked_folder_above_the_installation_does_not_block_updates()
    {
        Link("home", "real-home");
        Put("home/install/TermFold.exe", "old");
        Put("home/staging/TermFold.exe", "new");
        UpdateInstaller.Swap(At("home/install"), At("home/staging"), At("home/backup"));
        Assert.Equal("new", File.ReadAllText(At("real-home/install/TermFold.exe")));
    }

    [Fact]
    public void A01_A_linked_folder_inside_the_installation_is_never_written_through()
    {
        Put("install/TermFold.exe", "old");
        Link("install/cli", "elsewhere");
        Put("elsewhere/termfold.exe", "theirs");
        Put("staging/TermFold.exe", "new");
        Put("staging/cli/termfold.exe", "new");
        Assert.Throws<InvalidDataException>(() => UpdateInstaller.Swap(At("install"), At("staging"), At("backup")));
        Assert.Equal("theirs", File.ReadAllText(At("elsewhere/termfold.exe")));
        Assert.Equal("old", File.ReadAllText(At("install/TermFold.exe")));
    }

    [Fact]
    public void C08_Folders_that_overlap_through_a_link_are_refused()
    {
        Link("alias", "real");
        Directory.CreateDirectory(At("real/install"));
        var error = Assert.Throws<InvalidDataException>(() => InstallFiles.RequireSeparate(At("real/install"), At("alias/install/backup")));
        Assert.Equal("install-path-overlap", error.Message);
    }

    [Fact]
    public void A01_The_updater_copy_contains_product_files_only()
    {
        Put("install/TermFold.exe", "app");
        Put("install/data/secret.db", "private");
        InstallFiles.CopyOwned(At("install"), At("runner"));
        Assert.True(File.Exists(At("runner/TermFold.exe")));
        Assert.False(Directory.Exists(At("runner/data")));
    }

    [Fact]
    public async Task C09_Ready_needs_a_mark_and_a_process_that_keeps_running()
    {
        var ticks = 0;
        Task Tick(TimeSpan _) { ticks++; return Task.CompletedTask; }
        Assert.True(await UpdateRunner.WaitForReadyAsync(() => false, () => true, Tick));
        Assert.True(ticks >= 48);
        Assert.False(await UpdateRunner.WaitForReadyAsync(() => true, () => true, Tick));
        Assert.False(await UpdateRunner.WaitForReadyAsync(() => false, () => false, Tick));
    }

    [Fact]
    public void C07_Recheck_even_when_length_and_name_did_not_change()
    {
        var path = At("update.zip");
        File.WriteAllBytes(path, [1, 2, 3]);
        var state = new UpdateState
        {
            Path = path, FileName = Path.GetFileName(path), Version = "9.9.9", Size = 3,
            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        };
        Assert.True(state.HasVerifiedPayload("1.0.0"));
        File.WriteAllBytes(path, [1, 2, 4]);
        Assert.False(state.HasVerifiedPayload("1.0.0"));
    }

    [Theory]
    [InlineData("app", "app/stage", "backup")]
    [InlineData("app/nested", "app", "backup")]
    [InlineData("app", "stage", "stage/backup")]
    [InlineData("app", "stage", "app/backup")]
    public void C08_Nested_directories_are_rejected(string install, string staging, string backup)
    {
        var plan = new UpdateInstallPlan
        {
            Version = "9.9.9", InstallDirectory = At(install), StagingDirectory = At(staging),
            BackupDirectory = At(backup), PayloadPath = At("payload.zip")
        };
        Assert.Throws<InvalidDataException>(plan.Validate);
    }

    [Fact]
    public void C09_Runner_never_kills_a_competing_instance()
    {
        Assert.DoesNotContain(".Kill(", Source("src/TermFold.Desktop/UpdateRunner.cs"));
    }

    [Fact]
    public void C10_Linux_authentication_precedes_shutdown_and_relaunch_waits_for_release()
    {
        var window = Source("src/TermFold.Desktop/MainWindow.Updates.cs").Split("private async Task InstallLinuxPackageAsync")[1];
        Assert.True(window.IndexOf("Process.Start(start)", StringComparison.Ordinal) <
                    window.IndexOf("TryShutdownHostAsync(confirmed)", StringComparison.Ordinal));
        Assert.DoesNotContain("RequireHostShutdownAsync", window.Split("private async Task RequireHostShutdownAsync")[0]);
        Assert.True(window.IndexOf("SingleInstance.Release()", StringComparison.Ordinal) <
                    window.IndexOf("Process.Start(new ProcessStartInfo(relaunchPath)", StringComparison.Ordinal));
        Assert.DoesNotContain("SurvivesAsync", Source("src/TermFold.Desktop/UpdateRunner.cs"));
    }

    [Fact]
    public void N10_Portable_Linux_is_handled_before_selecting_packages()
    {
        Assert.Contains("IsPackageManagedLinux", Source("src/TermFold.Desktop/UpdateService.cs"));
    }

    [Fact]
    public void N11_An_empty_key_cannot_turn_off_signature_verification()
    {
        Assert.Throws<UpdateException>(() => UpdateService.VerifyChannelSignature(new ChannelManifest(), " "));
        Assert.DoesNotContain("TERMFOLD_UPDATE_PUBKEY", Source("src/TermFold.Desktop/UpdateService.cs"));
    }

    [Fact]
    public void F05_Docs_describe_only_published_runtimes_and_missing_assets_are_distinct()
    {
        var readme = Source("README.md");
        Assert.DoesNotContain("osx-x64", readme);
        Assert.DoesNotContain("AtomUI 6.3.5", readme);
        Assert.DoesNotContain("if (asset is null) return null;", Source("src/TermFold.Desktop/UpdateService.cs"));
    }

    [Fact]
    public void E07_Settings_disclose_check_download_and_install_behavior()
    {
        Assert.Contains("Updates.DownloadPolicy", Source("src/TermFold.Desktop/MainWindow.Updates.cs"));
        Assert.Contains("安裝前會詢問", Source("src/TermFold.Desktop/Localization/Strings.cs"));
    }
}
