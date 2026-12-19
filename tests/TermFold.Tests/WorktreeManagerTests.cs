using TermFold.Data;

namespace TermFold.Tests;

public sealed class WorktreeManagerTests
{
    [Fact]
    public void Porcelain_parser_handles_spaces_detached_bare_locked_and_prunable()
    {
        const string output = """
            worktree /tmp/repo root
            HEAD 1111111
            branch refs/heads/main

            worktree /tmp/spaced worktree
            HEAD 2222222
            branch refs/heads/tf/spaced

            worktree /tmp/detached
            HEAD 3333333
            detached

            worktree /tmp/bare.git
            HEAD 0000000
            bare

            worktree /tmp/orphan
            HEAD 4444444
            branch refs/heads/tf/orphan
            locked reason
            prunable gitdir file points to non-existent location
            """;
        var entries = GitWorktrees.ParseListOutput(output);
        Assert.Equal(5, entries.Count);
        Assert.Equal("/tmp/repo root", entries[0].Path);
        Assert.Equal("main", entries[0].Branch);
        Assert.True(entries[0].IsMain);
        Assert.False(entries[0].IsDetached);
        Assert.Equal("/tmp/spaced worktree", entries[1].Path);
        Assert.Equal("tf/spaced", entries[1].Branch);
        Assert.True(entries[2].IsDetached);
        Assert.Null(entries[2].Branch);
        Assert.True(entries[3].IsBare);
        Assert.True(entries[4].IsLocked);
        Assert.True(entries[4].IsPrunable);
    }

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
    public async Task Create_worktree_from_custom_base_ref_and_existing_branch()
    {
        if (!GitAvailable()) return;
        var root = Path.Combine(Path.GetTempPath(), $"tf-wtmgr-{Guid.NewGuid():N}");
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);
        try
        {
            Git(repo, "init", "-q");
            Git(repo, "config", "user.email", "test@example.invalid");
            Git(repo, "config", "user.name", "Test");
            await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "one");
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", "one");
            var firstCommit = Git(repo, "rev-parse", "HEAD").Trim();
            await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "two");
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", "two");
            Git(repo, "branch", "tf/existing");

            var worktrees = new GitWorktrees();
            var fromFirst = await worktrees.CreateAsync(repo, "old-base", baseRef: firstCommit);
            Assert.Equal("tf/old-base", fromFirst.Branch);
            Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(fromFirst.Path, "a.txt")));

            var existing = await worktrees.CreateAsync(repo, "existing", attachExistingBranch: true);
            Assert.Equal("tf/existing", existing.Branch);
            Assert.True(Directory.Exists(existing.Path));
            Assert.Equal("two", await File.ReadAllTextAsync(Path.Combine(existing.Path, "a.txt")));

            var listed = await worktrees.ListAsync(repo);
            Assert.Contains(listed, w => w.Branch == "tf/old-base");
            Assert.Contains(listed, w => w.Branch == "tf/existing");
            Assert.Contains(listed, w => w.IsMain);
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
    public void Project_worktree_setup_command_defaults_empty_and_survives_clone()
    {
        var project = new ProjectProfile("p", "p", ".") { WorktreeSetupCommand = "pnpm install" };
        Assert.Equal("pnpm install", project.Clone().WorktreeSetupCommand);
        Assert.Equal("", new ProjectProfile().WorktreeSetupCommand);
    }
}
