using System.Text;
using System.Text.RegularExpressions;

namespace TermFold.Data;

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
}
