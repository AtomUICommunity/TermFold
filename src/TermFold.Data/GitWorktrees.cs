using System.Text;
using System.Text.RegularExpressions;

namespace TermFold.Data;

/// <summary>Result of a merge, rebase or push helper.</summary>
public sealed record WorktreeOperationResult(bool Succeeded, string Message, bool HasConflicts = false);

/// <summary>What closing a worktree's last terminal would throw away.</summary>
public sealed record WorktreeState(bool Exists, int ChangedFiles, int UnmergedCommits)
{
    public bool IsClean => ChangedFiles == 0 && UnmergedCommits == 0;
}

/// <summary>One entry from <c>git worktree list --porcelain</c>.</summary>
public sealed record GitWorktreeInfo(
    string Path, string Head, string? Branch, bool IsBare, bool IsDetached, bool IsPrunable, bool IsLocked, bool IsMain)
{
    public bool IsMainWorktree => IsMain;
}

/// <summary>
/// Git worktrees for parallel agents: each task gets its own folder and branch, so two agents never edit the
/// same files. A worktree lives beside the repository in "&lt;repo&gt;-worktrees/&lt;name&gt;" on branch "tf/&lt;name&gt;".
/// Files Git ignores but a build needs (.env and the like) are copied in when the repository lists them in
/// ".worktreeinclude", one path or pattern per line, the convention Claude Code uses too.
/// </summary>
public sealed class GitWorktrees(GitService git)
{
    public const string BranchPrefix = "tf/";
    public const string IncludeFile = ".worktreeinclude";
    private const long MaxIncludeBytes = 64L * 1024 * 1024;

    public GitWorktrees() : this(new GitService(timeout: TimeSpan.FromSeconds(60))) { }

    /// <summary>A name that is safe as a folder and a branch name: lower case letters, digits, '-', '_' and '.'.</summary>
    public static string SanitizeName(string? name)
    {
        var text = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9._-]+", "-").Trim('-', '.');
        text = Regex.Replace(text, @"\.{2,}", ".");
        if (text.EndsWith(".lock", StringComparison.Ordinal)) text = text[..^5];
        if (text.Length > 48) text = text[..48].TrimEnd('-', '.');
        return text.Length == 0 ? $"task-{DateTime.Now:MMdd-HHmm}" : text;
    }

    /// <summary>The top folder of the repository <paramref name="directory"/> belongs to, or null outside one.</summary>
    public async Task<string?> FindRepositoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        var result = await git.RunAsync(directory, ["rev-parse", "--show-toplevel"], cancellationToken, trimOutput: true);
        return result.Succeeded && result.Output.Length > 0 ? Path.GetFullPath(result.Output) : null;
    }

    public static string PlanPath(string repository, string name)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repository));
        var parent = Path.GetDirectoryName(root) ?? root;
        return Path.Combine(parent, Path.GetFileName(root) + "-worktrees", name);
    }

    /// <summary>Creates a worktree from <paramref name="baseRef"/>, or attaches an existing branch.</summary>
    public async Task<ManagedWorktree> CreateAsync(string directory, string name, CancellationToken cancellationToken = default,
        string? baseRef = null, bool attachExistingBranch = false)
    {
        var repository = await FindRepositoryAsync(directory, cancellationToken)
            ?? throw new InvalidOperationException("The project folder is not in a Git repository.");
        name = SanitizeName(name);
        var path = PlanPath(repository, name);
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException($"'{path}' already exists. Pick another name.");
        var branch = BranchPrefix + name;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        GitCommandResult added;
        if (attachExistingBranch)
        {
            added = await git.RunAsync(repository, ["worktree", "add", "--", path, branch], cancellationToken);
        }
        else
        {
            var start = string.IsNullOrWhiteSpace(baseRef) ? "HEAD" : baseRef.Trim();
            added = await git.RunAsync(repository, ["worktree", "add", "-b", branch, "--", path, start], cancellationToken);
        }
        if (!added.Succeeded) throw new InvalidOperationException($"git worktree add failed: {added.Error}");
        CopyIncludedFiles(repository, path);
        // Work under a subfolder of the repository continues in the same subfolder of the worktree.
        return new ManagedWorktree { Path = path, Repository = repository, Branch = branch };
    }

    /// <summary>Parses the porcelain output of <c>git worktree list</c>.</summary>
    public static IReadOnlyList<GitWorktreeInfo> ParseListOutput(string output)
    {
        var result = new List<GitWorktreeInfo>();
        if (string.IsNullOrWhiteSpace(output)) return result;
        string? path = null, head = "";
        string? branch = null;
        bool bare = false, detached = false, prunable = false, locked = false;
        var first = true;
        void Flush()
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var label = branch is null ? null : branch.StartsWith("refs/heads/", StringComparison.Ordinal) ? branch[11..] : branch;
            result.Add(new GitWorktreeInfo(path, head, label, bare, detached, prunable, locked, first));
            first = false;
            path = null; head = ""; branch = null; bare = detached = prunable = locked = false;
        }
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("worktree ", StringComparison.Ordinal)) { Flush(); path = line[9..]; }
            else if (line.StartsWith("HEAD ", StringComparison.Ordinal)) head = line[5..];
            else if (line.StartsWith("branch ", StringComparison.Ordinal)) branch = line[7..];
            else if (line == "bare") bare = true;
            else if (line == "detached") detached = true;
            else if (line == "prunable" || line.StartsWith("prunable ", StringComparison.Ordinal)) prunable = true;
            else if (line == "locked" || line.StartsWith("locked ", StringComparison.Ordinal)) locked = true;
        }
        Flush();
        return result;
    }

    public async Task<IReadOnlyList<GitWorktreeInfo>> ListAsync(string directory, CancellationToken cancellationToken = default)
    {
        var repository = await FindRepositoryAsync(directory, cancellationToken) ?? directory;
        var result = await git.RunAsync(repository, ["worktree", "list", "--porcelain"], cancellationToken);
        return result.Succeeded ? ParseListOutput(result.Output) : [];
    }

    public Task<GitCommandResult> MergeIntoAsync(string mainRepository, string branch, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mainRepository);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        return git.RunAsync(mainRepository, ["merge", "--no-edit", "--", branch], cancellationToken);
    }

    public Task<GitCommandResult> PruneAsync(string repository, CancellationToken cancellationToken = default)
        => git.RunAsync(repository, ["worktree", "prune"], cancellationToken);

    /// <summary>The folder in the worktree that matches <paramref name="directory"/> in the repository.</summary>
    public static string MapDirectory(ManagedWorktree worktree, string directory)
    {
        var relative = Path.GetRelativePath(worktree.Repository, directory);
        // Git reports the repository by its real path: on macOS a temp folder under /var is /private/var to git.
        if (IsOutside(relative)) relative = Path.GetRelativePath(RealPath(worktree.Repository), RealPath(directory));
        if (relative == "." || IsOutside(relative)) return worktree.Path;
        var mapped = Path.Combine(worktree.Path, relative);
        return Directory.Exists(mapped) ? mapped : worktree.Path;
    }

    private static bool IsOutside(string relative) => relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative);

    /// <summary>The path with every symbolic link along it resolved; a part that cannot be read is kept as written.</summary>
    internal static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if (new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target) current = target.FullName;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return current;
    }

    public async Task<WorktreeState> GetStateAsync(ManagedWorktree worktree, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(worktree.Path)) return new(false, 0, 0);
        var status = await git.GetStatusAsync(worktree.Path, cancellationToken);
        // Commits on the worktree's branch that no other branch or remote has: removing the branch would lose them.
        var commits = await git.RunAsync(worktree.Path,
            ["rev-list", "--count", "HEAD", "--not", $"--exclude={worktree.Branch}", "--branches", "--remotes"], cancellationToken, trimOutput: true);
        var unmerged = commits.Succeeded && int.TryParse(commits.Output, out var count) ? count : 0;
        return new(true, status.Succeeded ? status.Entries.Count : 0, unmerged);
    }

    /// <summary>
    /// Removes the worktree folder; <paramref name="force"/> also discards its uncommitted changes. The branch is
    /// deleted only when another branch holds all its commits, so work is never lost silently.
    /// </summary>
    public async Task<bool> RemoveAsync(ManagedWorktree worktree, bool force, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(worktree.Path))
        {
            var args = new List<string> { "worktree", "remove" };
            if (force) args.Add("--force");
            args.Add("--");
            args.Add(worktree.Path);
            var removed = await git.RunAsync(worktree.Repository, args, cancellationToken);
            if (!removed.Succeeded) throw new InvalidOperationException($"git worktree remove failed: {removed.Error}");
        }
        else await git.RunAsync(worktree.Repository, ["worktree", "prune"], cancellationToken);
        var branchDeleted = await git.RunAsync(worktree.Repository, ["branch", "-d", "--", worktree.Branch], cancellationToken);
        return branchDeleted.Succeeded;
    }

    /// <summary>Copies the ignored files the repository lists in <see cref="IncludeFile"/> into a new worktree.</summary>
    internal static int CopyIncludedFiles(string repository, string worktree)
    {
        var list = Path.Combine(repository, IncludeFile);
        if (!File.Exists(list)) return 0;
        var copied = 0;
        long bytes = 0;
        var root = Path.GetFullPath(repository);
        foreach (var raw in File.ReadLines(list, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('!')) continue;
            line = line.TrimStart('/').Replace('\\', '/');
            if (Path.IsPathRooted(line) || line.Split('/').Any(part => part == "..")) continue;
            foreach (var source in Matches(root, line))
            {
                var relative = Path.GetRelativePath(root, source);
                if (relative.StartsWith("..", StringComparison.Ordinal) || relative.StartsWith(".git", StringComparison.OrdinalIgnoreCase)) continue;
                var info = new FileInfo(source);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || bytes + info.Length > MaxIncludeBytes) continue;
                var target = Path.Combine(worktree, relative);
                if (File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                info.CopyTo(target);
                bytes += info.Length;
                copied++;
            }
        }
        return copied;
    }

    /// <summary>Files for one line: a file, every file of a folder, or a '*' / '?' pattern in the last part.</summary>
    private static IEnumerable<string> Matches(string root, string line)
    {
        var path = Path.Combine(root, line.TrimEnd('/'));
        if (File.Exists(path)) return [path];
        if (Directory.Exists(path)) return SafeFiles(path, "*", SearchOption.AllDirectories);
        var folder = Path.GetDirectoryName(path);
        var pattern = Path.GetFileName(path);
        if (folder is null || !Directory.Exists(folder) || pattern.IndexOfAny(['*', '?']) < 0) return [];
        return SafeFiles(folder, pattern, SearchOption.TopDirectoryOnly);
    }

    private static IEnumerable<string> SafeFiles(string folder, string pattern, SearchOption option)
    {
        try
        {
            return Directory.EnumerateFiles(folder, pattern, new EnumerationOptions
            {
                RecurseSubdirectories = option == SearchOption.AllDirectories, AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true, MaxRecursionDepth = 8
            }).Take(2000).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
    /// <summary>Picks the branch a worktree should merge back into: origin/HEAD, main, master or the current branch.</summary>
    public async Task<string> ResolveDefaultBaseBranchAsync(string repository, CancellationToken ct = default)
    {
        var remoteHead = await git.RunAsync(repository, ["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"], ct, trimOutput: true);
        if (remoteHead.Succeeded && remoteHead.Output.Length > 0)
        {
            var name = remoteHead.Output.Trim();
            if (name.StartsWith("origin/", StringComparison.Ordinal)) name = name["origin/".Length..];
            if (name.Length > 0 && name != "HEAD") return name;
        }
        foreach (var candidate in new[] { "main", "master" })
        {
            var exists = await git.RunAsync(repository, ["show-ref", "--verify", "--quiet", $"refs/heads/{candidate}"], ct);
            if (exists.Succeeded) return candidate;
        }
        var current = await git.RunAsync(repository, ["rev-parse", "--abbrev-ref", "HEAD"], ct, trimOutput: true);
        if (current.Succeeded && current.Output.Trim() is { Length: > 0 } branch && branch != "HEAD") return branch;
        return "main";
    }

    /// <summary>
    /// Merges <paramref name="sourceBranch"/> into <paramref name="targetBranch"/> in the main repository.
    /// Refuses when the main working tree is dirty; on a conflict it aborts the merge and restores the
    /// checkout so no half-merged state is left behind.
    /// </summary>
    public async Task<WorktreeOperationResult> MergeIntoBaseAsync(string repository, string sourceBranch, string targetBranch,
        bool squash = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repository) || string.IsNullOrWhiteSpace(sourceBranch) || string.IsNullOrWhiteSpace(targetBranch))
            return new(false, "Repository, source branch and target branch are required.");
        sourceBranch = sourceBranch.Trim();
        targetBranch = targetBranch.Trim();
        if (sourceBranch.StartsWith('-') || targetBranch.StartsWith('-'))
            return new(false, "Branch name cannot start with '-'.");

        var status = await git.RunAsync(repository, ["status", "--porcelain"], ct);
        if (!status.Succeeded)
            return new(false, string.IsNullOrWhiteSpace(status.Error) ? "git status failed." : status.Error);
        if (!string.IsNullOrWhiteSpace(status.Output))
            return new(false, "The main repository has uncommitted changes. Commit or stash them before merging.");

        var currentResult = await git.RunAsync(repository, ["rev-parse", "--abbrev-ref", "HEAD"], ct, trimOutput: true);
        var originalBranch = currentResult.Succeeded ? currentResult.Output.Trim() : "";
        string? originalCommit = null;
        if (originalBranch == "HEAD")
        {
            var headSha = await git.RunAsync(repository, ["rev-parse", "HEAD"], ct, trimOutput: true);
            if (headSha.Succeeded && headSha.Output.Trim().Length > 0) originalCommit = headSha.Output.Trim();
        }
        var switched = false;
        if (originalBranch != targetBranch)
        {
            var checkout = await git.RunAsync(repository, ["checkout", targetBranch], ct);
            if (!checkout.Succeeded)
                return new(false, $"Could not switch to {targetBranch}: {Describe(checkout)}");
            switched = true;
        }

        GitCommandResult merge;
        var squashStaged = false;
        if (squash)
        {
            merge = await git.RunAsync(repository, ["merge", "--squash", "--", sourceBranch], ct);
            if (merge.Succeeded)
            {
                var staged = await git.RunAsync(repository, ["status", "--porcelain"], ct);
                if (!staged.Succeeded)
                    merge = staged;
                else if (!string.IsNullOrWhiteSpace(staged.Output))
                {
                    squashStaged = true;
                    var commit = await git.RunAsync(repository, ["commit", "-m", $"Merge branch '{sourceBranch}' into {targetBranch} (squash)"], ct);
                    if (!commit.Succeeded) merge = commit;
                }
            }
        }
        else
        {
            merge = await git.RunAsync(repository, ["merge", "--no-edit", "--", sourceBranch], ct);
        }

        if (merge.Succeeded)
            return new(true, $"Merged {sourceBranch} into {targetBranch}.");

        var hasConflicts = await HasConflictsAsync(repository, ct) || LooksLikeConflict(merge);
        if (hasConflicts || squashStaged)
        {
            if (squash)
                await git.RunAsync(repository, ["reset", "--merge"], ct);
            else
            {
                var abort = await git.RunAsync(repository, ["merge", "--abort"], ct);
                if (!abort.Succeeded) await git.RunAsync(repository, ["reset", "--merge"], ct);
            }
        }
        if (switched)
        {
            if (originalBranch.Length > 0 && originalBranch != "HEAD")
                await git.RunAsync(repository, ["checkout", originalBranch], ct);
            else if (originalCommit is not null)
                await git.RunAsync(repository, ["checkout", "--detach", originalCommit], ct);
        }
        return new(false, hasConflicts ? $"Merge of {sourceBranch} into {targetBranch} has conflicts." : $"Merge failed: {Describe(merge)}", hasConflicts);
    }

    /// <summary>Rebases a worktree branch onto <paramref name="targetBranch"/>.</summary>
    public async Task<WorktreeOperationResult> RebaseOntoBaseAsync(string worktreePath, string targetBranch, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(worktreePath) || string.IsNullOrWhiteSpace(targetBranch))
            return new(false, "Worktree path and target branch are required.");
        var result = await git.RunAsync(worktreePath, ["rebase", "--", targetBranch.Trim()], ct);
        if (result.Succeeded)
            return new(true, $"Rebased onto {targetBranch.Trim()}.");
        var conflicts = await HasConflictsAsync(worktreePath, ct) || LooksLikeConflict(result);
        return new(false, conflicts ? $"Rebase onto {targetBranch.Trim()} has conflicts." : $"Rebase failed: {Describe(result)}", conflicts);
    }

    /// <summary>
    /// Builds the web compare / new pull request page for GitHub, GitLab or Gitee from an HTTPS or SSH
    /// remote URL. Null when the URL is not one of those hosts.
    /// </summary>
    public static string? BuildPullRequestUrl(string remoteUrl, string baseBranch, string headBranch)
    {
        if (string.IsNullOrWhiteSpace(remoteUrl)) return null;
        var url = remoteUrl.Trim();
        string host;
        string path;
        if (url.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
        {
            var colon = url.IndexOf(':');
            if (colon <= 4) return null;
            host = url[4..colon];
            path = url[(colon + 1)..];
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                 (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == "ssh" || uri.Scheme == "git"))
        {
            host = uri.Host;
            path = uri.AbsolutePath;
        }
        else return null;

        host = host.ToLowerInvariant();
        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        path = path.Trim('/');
        if (path.Length == 0 || !path.Contains('/')) return null;
        var lastSlash = path.LastIndexOf('/');
        var repo = path[(lastSlash + 1)..];
        var owner = path[..lastSlash];
        if (repo.Length == 0 || owner.Length == 0) return null;
        var baseName = (baseBranch ?? "").Trim();
        var headName = (headBranch ?? "").Trim();
        if (baseName.Length == 0 || headName.Length == 0) return null;
        var escapedBase = string.Join('/', baseName.Split('/').Select(Uri.EscapeDataString));
        var escapedHead = string.Join('/', headName.Split('/').Select(Uri.EscapeDataString));

        return host switch
        {
            "github.com" => $"https://github.com/{owner}/{repo}/compare/{escapedBase}...{escapedHead}?expand=1",
            "gitlab.com" => $"https://gitlab.com/{owner}/{repo}/-/merge_requests/new?merge_request[source_branch]={Uri.EscapeDataString(headName)}&merge_request[target_branch]={Uri.EscapeDataString(baseName)}",
            "gitee.com" => $"https://gitee.com/{owner}/{repo}/compare/{escapedBase}...{escapedHead}",
            _ => null
        };
    }

    /// <summary>Returns the URL of the named remote, or null when the repository has none.</summary>
    public async Task<string?> GetRemoteUrlAsync(string repository, string remote = "origin", CancellationToken ct = default)
    {
        var result = await git.RunAsync(repository, ["remote", "get-url", remote], ct, trimOutput: true);
        return result.Succeeded && result.Output.Trim().Length > 0 ? result.Output.Trim() : null;
    }

    /// <summary>Whether origin already has a remote-tracking branch for <paramref name="branch"/>.</summary>
    public async Task<bool> HasRemoteBranchAsync(string repository, string branch, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(branch)) return false;
        var result = await git.RunAsync(repository, ["show-ref", "--verify", "--quiet", $"refs/remotes/origin/{branch.Trim()}"], ct);
        return result.Succeeded;
    }

    /// <summary>Pushes <paramref name="branch"/> and sets its upstream on origin.</summary>
    public async Task<WorktreeOperationResult> PushBranchAsync(string worktreePath, string branch, CancellationToken ct = default)
    {
        branch = (branch ?? "").Trim();
        if (branch.Length == 0 || branch.StartsWith('-'))
            return new(false, "Invalid branch name.");
        var result = await git.RunAsync(worktreePath, ["push", "-u", "origin", "--", branch], ct);
        return result.Succeeded
            ? new(true, $"Pushed {branch} to origin.")
            : new(false, $"Push failed: {Describe(result)}");
    }

    private async Task<bool> HasConflictsAsync(string directory, CancellationToken ct)
    {
        var unmerged = await git.RunAsync(directory, ["diff", "--name-only", "--diff-filter=U"], ct);
        return unmerged.Succeeded && !string.IsNullOrWhiteSpace(unmerged.Output);
    }

    private static bool LooksLikeConflict(GitCommandResult result) =>
        result.Output.Contains("CONFLICT", StringComparison.OrdinalIgnoreCase)
        || result.Error?.Contains("CONFLICT", StringComparison.OrdinalIgnoreCase) == true
        || result.Output.Contains("Automatic merge failed", StringComparison.OrdinalIgnoreCase);

    private static string Describe(GitCommandResult result)
    {
        var text = string.IsNullOrWhiteSpace(result.Output) ? result.Error : result.Output;
        return string.IsNullOrWhiteSpace(text) ? $"git exited with code {result.ExitCode}" : text.Trim();
    }

}
