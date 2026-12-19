using System.Collections;

namespace TermFold.Data;

public sealed record GitCommandResult(bool Succeeded, string Output, int? ExitCode, bool TimedOut, bool Truncated, string? Error);
public sealed record GitStatusEntry(char IndexStatus, char WorkTreeStatus, string Path, string? OriginalPath);
public sealed record GitStatusResult(bool Succeeded, string? Branch, bool IsDetached, IReadOnlyList<GitStatusEntry> Entries,
    int? ExitCode, bool TimedOut, bool Truncated, string? Error, int Ahead = 0, int Behind = 0);

/// <summary>Read-only Git queries using native argv, disabled external diff/textconv/fsmonitor, no network operations.</summary>
public sealed class GitService
{
    private readonly string _executable;
    private readonly TimeSpan _timeout;
    public GitService(string executable = "git", TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        _executable = executable;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
        if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(2)) throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    public async Task<GitStatusResult> GetStatusAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(workingDirectory, new[] { "status", "--porcelain=v1", "-z", "--branch", "--untracked-files=normal", "--ignore-submodules=all" }, cancellationToken);
        if (!result.Succeeded) return new(false, null, false, Array.Empty<GitStatusEntry>(), result.ExitCode, result.TimedOut, result.Truncated, result.Error);
        // A capped capture can end inside a path. Only consume NUL-terminated fields.
        var records = result.Output.Split('\0');
        var completeCount = records.Length - 1;
        string? branch = null;
        var detached = false;
        var ahead = 0;
        var behind = 0;
        var entries = new List<GitStatusEntry>();
        for (var i = 0; i < completeCount; i++)
        {
            var record = records[i];
            if (record.StartsWith("## ", StringComparison.Ordinal))
            {
                var header = record[3..];
                detached = header.StartsWith("HEAD (", StringComparison.Ordinal);
                if (!detached)
                {
                    foreach (var prefix in new[] { "No commits yet on ", "Initial commit on " })
                        if (header.StartsWith(prefix, StringComparison.Ordinal)) header = header[prefix.Length..];
                    var upstream = header.IndexOf("...", StringComparison.Ordinal);
                    var tracking = header.IndexOf(" [", StringComparison.Ordinal);
                    if (tracking >= 0)
                    {
                        var trackingInfo = header[(tracking + 2)..].TrimEnd(']');
                        foreach (var item in trackingInfo.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (item.StartsWith("ahead ", StringComparison.Ordinal) && int.TryParse(item.AsSpan(6), out var aheadCount)) ahead = aheadCount;
                            else if (item.StartsWith("behind ", StringComparison.Ordinal) && int.TryParse(item.AsSpan(7), out var behindCount)) behind = behindCount;
                        }
                        header = header[..tracking];
                    }
                    if (upstream >= 0) header = header[..upstream];
                    branch = header;
                }
                continue;
            }
            if (record.Length < 4) continue;
            string? original = null;
            if (record[0] is 'R' or 'C' || record[1] is 'R' or 'C')
            {
                if (++i >= completeCount) break;
                original = records[i];
            }
            entries.Add(new(record[0], record[1], record[3..], original));
        }
        return new(true, branch, detached, entries, result.ExitCode, false, result.Truncated, null, ahead, behind);
    }

    /// <summary>Output is empty for detached HEAD; failure is represented by Succeeded=false.</summary>
    public Task<GitCommandResult> GetBranchAsync(string workingDirectory, CancellationToken cancellationToken = default)
        => RunAsync(workingDirectory, new[] { "branch", "--show-current" }, cancellationToken, trimOutput: true);

    public Task<GitCommandResult> GetDiffAsync(string workingDirectory, string? path = null, bool staged = false,
        CancellationToken cancellationToken = default)
    {
        var arguments = new List<string> { "diff", "--no-ext-diff", "--no-textconv", "--no-color", "--ignore-submodules=all" };
        if (staged) arguments.Add("--cached");
        arguments.Add("--");
        if (path is not null) arguments.Add(path);
        return RunAsync(workingDirectory, arguments, cancellationToken);
    }

    public Task<GitCommandResult> GetFileDiffAsync(string workingDirectory, string path, bool staged,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return GetDiffAsync(workingDirectory, path, staged, cancellationToken);
    }

    public Task<GitCommandResult> StageFileAsync(string workingDirectory, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return RunAsync(workingDirectory, new[] { "add", "--", path }, cancellationToken);
    }

    public async Task<GitCommandResult> UnstageFileAsync(string workingDirectory, string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var result = await RunAsync(workingDirectory, new[] { "reset", "-q", "HEAD", "--", path }, cancellationToken);
        if (result.Succeeded) return result;
        // Unborn branch has no HEAD to reset against; remove the path from the index instead.
        return await RunAsync(workingDirectory, new[] { "rm", "--cached", "-q", "--", path }, cancellationToken);
    }

    public Task<GitCommandResult> CommitAsync(string workingDirectory, string message, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("Commit message is empty.", nameof(message));
        return RunAsync(workingDirectory, new[] { "commit", "-m", message.Trim() }, cancellationToken);
    }

    /// <summary>Runs git with the same isolation as the queries; <see cref="GitWorktrees"/> uses it for its few writes.</summary>
    internal async Task<GitCommandResult> RunAsync(string cwd, IReadOnlyList<string> arguments, CancellationToken cancellationToken, bool trimOutput = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!System.IO.Directory.Exists(cwd)) return new(false, "", null, false, false, "Working directory does not exist.");
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            if (entry.Key is string key && entry.Value is string value) environment[key] = value;
        environment["GIT_TERMINAL_PROMPT"] = "0";
        environment["GIT_OPTIONAL_LOCKS"] = "0";
        // Do not let the parent process redirect these directory-bound queries to a different repository/index.
        foreach (var key in environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) && k is not ("GIT_TERMINAL_PROMPT" or "GIT_OPTIONAL_LOCKS")).ToArray()) environment.Remove(key);
        var executable = new DiagnosticsService().ResolveExecutable(_executable, cwd, environment);
        if (!executable.Found) return new(false, "", null, false, false, executable.Error);
        var argv = new List<string> { "--no-pager", "--literal-pathspecs", "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false" };
        argv.AddRange(arguments);
        var result = await ProcessRunner.RunAsync(executable.FullPath!, argv, cwd, environment, _timeout, cancellationToken);
        var succeeded = result.ExitCode == 0 && !result.TimedOut && result.Error is null;
        return new(succeeded, succeeded ? (trimOutput ? result.Output.TrimEnd('\r', '\n') : result.Output) : "", result.ExitCode,
            result.TimedOut, result.Truncated, result.Error ?? (succeeded ? null : "Git query failed; the directory may not be a Git repository."));
    }
}
