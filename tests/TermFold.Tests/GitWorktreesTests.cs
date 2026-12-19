using TermFold.Data;

namespace TermFold.Tests;

public sealed class GitWorktreesTests
{
    private static bool GitAvailable()
    {
        try { Git(Path.GetTempPath(), "--version"); return true; }
        catch { return false; }
    }

    private static (int Code, string Output, string Error) GitRaw(string cwd, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    private static string Git(string cwd, params string[] args)
    {
        var result = GitRaw(cwd, args);
        if (result.Code != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {result.Error}");
        return result.Output;
    }

    private static string NewRepo(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"tf-{prefix}-{Guid.NewGuid():N}");
        var repo = Path.Combine(root, "repo");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q", "-b", "main");
        Git(repo, "config", "user.email", "test@example.invalid");
        Git(repo, "config", "user.name", "Test");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "base");
        Git(repo, "add", ".");
        Git(repo, "commit", "-q", "-m", "initial");
        return root;
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, recursive: true);
        }
        catch { }
    }

    [Theory]
    [InlineData("https://github.com/org/repo.git", "https://github.com/org/repo/compare/main...feature?expand=1")]
    [InlineData("git@github.com:org/repo.git", "https://github.com/org/repo/compare/main...feature?expand=1")]
    [InlineData("https://gitlab.com/org/repo.git", "https://gitlab.com/org/repo/-/merge_requests/new?merge_request[source_branch]=feature&merge_request[target_branch]=main")]
    [InlineData("git@gitlab.com:org/repo.git", "https://gitlab.com/org/repo/-/merge_requests/new?merge_request[source_branch]=feature&merge_request[target_branch]=main")]
    [InlineData("https://gitee.com/org/repo.git", "https://gitee.com/org/repo/compare/main...feature")]
    [InlineData("git@gitee.com:org/repo.git", "https://gitee.com/org/repo/compare/main...feature")]
    public void BuildPullRequestUrl_supports_https_and_ssh_remotes(string remote, string expected) =>
        Assert.Equal(expected, GitWorktrees.BuildPullRequestUrl(remote, "main", "feature"));

    [Theory]
    [InlineData("")]
    [InlineData("https://example.com/org/repo.git")]
    [InlineData("not a url")]
    [InlineData("git@github.com:justone")]
    public void BuildPullRequestUrl_rejects_unknown_or_malformed_remotes(string remote) =>
        Assert.Null(GitWorktrees.BuildPullRequestUrl(remote, "main", "feature"));

    [Fact]
    public async Task Merge_refuses_dirty_main_repo_merges_cleanly_and_aborts_conflicts()
    {
        if (!GitAvailable()) return;
        var root = NewRepo("merge");
        var repo = Path.Combine(root, "repo");
        try
        {
            var worktrees = new GitWorktrees();
            Assert.Equal("main", await worktrees.ResolveDefaultBaseBranchAsync(repo));

            var feature = await worktrees.CreateAsync(repo, "feature");
            await File.WriteAllTextAsync(Path.Combine(feature.Path, "feature.txt"), "f");
            Git(feature.Path, "add", ".");
            Git(feature.Path, "commit", "-q", "-m", "feature work");

            await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "dirty");
            var dirty = await worktrees.MergeIntoBaseAsync(repo, feature.Branch, "main");
            Assert.False(dirty.Succeeded);
            Assert.Contains("uncommitted", dirty.Message, StringComparison.OrdinalIgnoreCase);
            Git(repo, "checkout", "--", "a.txt");

            var merged = await worktrees.MergeIntoBaseAsync(repo, feature.Branch, "main");
            Assert.True(merged.Succeeded, merged.Message);
            Assert.Equal("f", await File.ReadAllTextAsync(Path.Combine(repo, "feature.txt")));

            var squashWorktree = await worktrees.CreateAsync(repo, "squashed");
            await File.WriteAllTextAsync(Path.Combine(squashWorktree.Path, "sq.txt"), "s");
            Git(squashWorktree.Path, "add", ".");
            Git(squashWorktree.Path, "commit", "-q", "-m", "squash work");
            var squashed = await worktrees.MergeIntoBaseAsync(repo, squashWorktree.Branch, "main", squash: true);
            Assert.True(squashed.Succeeded, squashed.Message);
            Assert.Contains("squash", Git(repo, "log", "-1", "--pretty=%s"), StringComparison.OrdinalIgnoreCase);

            var conflictBranch = await worktrees.CreateAsync(repo, "conflict");
            await File.WriteAllTextAsync(Path.Combine(conflictBranch.Path, "a.txt"), "branch side");
            Git(conflictBranch.Path, "add", ".");
            Git(conflictBranch.Path, "commit", "-q", "-m", "branch conflict");
            await File.WriteAllTextAsync(Path.Combine(repo, "a.txt"), "main side");
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", "main conflict");

            var conflict = await worktrees.MergeIntoBaseAsync(repo, conflictBranch.Branch, "main");
            Assert.False(conflict.Succeeded);
            Assert.True(conflict.HasConflicts);
            Assert.Equal("", Git(repo, "status", "--porcelain").Trim());
            Assert.NotEqual(0, GitRaw(repo, "rev-parse", "--verify", "-q", "MERGE_HEAD").Code);
        }
        finally { Cleanup(root); }
    }

    [Fact]
    public async Task Rebase_onto_base_replays_worktree_commits()
    {
        if (!GitAvailable()) return;
        var root = NewRepo("rebase");
        var repo = Path.Combine(root, "repo");
        try
        {
            var worktrees = new GitWorktrees();
            var worktree = await worktrees.CreateAsync(repo, "rebase");
            await File.WriteAllTextAsync(Path.Combine(repo, "main.txt"), "main");
            Git(repo, "add", ".");
            Git(repo, "commit", "-q", "-m", "main moves on");
            await File.WriteAllTextAsync(Path.Combine(worktree.Path, "branch.txt"), "branch");
            Git(worktree.Path, "add", ".");
            Git(worktree.Path, "commit", "-q", "-m", "branch work");

            var result = await worktrees.RebaseOntoBaseAsync(worktree.Path, "main");
            Assert.True(result.Succeeded, result.Message);
            Assert.True(File.Exists(Path.Combine(worktree.Path, "main.txt")));
            Assert.True(File.Exists(Path.Combine(worktree.Path, "branch.txt")));
            Assert.Contains("branch work", Git(worktree.Path, "log", "-1", "--pretty=%s"));
        }
        finally { Cleanup(root); }
    }
}
