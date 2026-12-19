using TermFold.Data;
using TermFold.Desktop.Controls;

namespace TermFold.Tests;

public sealed class GitDiffServiceTests
{
    private static bool GitAvailable()
    {
        try { Git(Path.GetTempPath(), "--version"); return true; }
        catch { return false; }
    }

    private static string Git(string cwd, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {process.StandardError.ReadToEnd()}");
        return output;
    }

    [Fact]
    public async Task File_diff_stage_unstage_and_commit_lifecycle()
    {
        if (!GitAvailable()) return;
        var root = Path.Combine(Path.GetTempPath(), $"tf-gitdiff-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Git(root, "init", "-q");
            Git(root, "config", "user.email", "test@example.invalid");
            Git(root, "config", "user.name", "Test");
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "line1\n");
            Git(root, "add", ".");
            Git(root, "commit", "-q", "-m", "init");

            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "line1\nline2\n");
            var git = new GitService();

            var unstaged = await git.GetFileDiffAsync(root, "a.txt", staged: false);
            Assert.True(unstaged.Succeeded);
            Assert.Contains("+line2", unstaged.Output);

            var stagedResult = await git.StageFileAsync(root, "a.txt");
            Assert.True(stagedResult.Succeeded);
            var statusAfterStage = await git.GetStatusAsync(root);
            Assert.Contains(statusAfterStage.Entries, e => e.Path == "a.txt" && e.IndexStatus == 'M');

            var staged = await git.GetFileDiffAsync(root, "a.txt", staged: true);
            Assert.True(staged.Succeeded);
            Assert.Contains("+line2", staged.Output);

            var unstageResult = await git.UnstageFileAsync(root, "a.txt");
            Assert.True(unstageResult.Succeeded);
            var statusAfterUnstage = await git.GetStatusAsync(root);
            Assert.Contains(statusAfterUnstage.Entries, e => e.Path == "a.txt" && e.WorkTreeStatus == 'M' && e.IndexStatus == ' ');

            Assert.True((await git.StageFileAsync(root, "a.txt")).Succeeded);
            var commit = await git.CommitAsync(root, "add line2");
            Assert.True(commit.Succeeded, commit.Error);
            var log = Git(root, "log", "-1", "--pretty=%s");
            Assert.Equal("add line2", log.Trim());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Drawer_rows_split_staged_unstaged_and_untracked_entries()
    {
        GitStatusEntry[] entries =
        [
            new(' ', 'M', "modified.txt", null),
            new('M', ' ', "staged.txt", null),
            new('M', 'M', "both.txt", null),
            new('?', '?', "new.txt", null)
        ];
        var rows = GitDiffDrawer.BuildRows(entries);
        Assert.Equal(5, rows.Count);
        Assert.Contains(rows, r => r.Path == "modified.txt" && !r.Staged && !r.Untracked);
        Assert.Contains(rows, r => r.Path == "staged.txt" && r.Staged);
        Assert.Contains(rows, r => r.Path == "both.txt" && r.Staged);
        Assert.Contains(rows, r => r.Path == "both.txt" && !r.Staged);
        Assert.Contains(rows, r => r.Path == "new.txt" && r.Untracked);
    }
}
