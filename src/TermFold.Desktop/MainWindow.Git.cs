using Avalonia.Controls;
using Avalonia.Interactivity;
using TermFold.Data;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly GitService _git = new();
    private CancellationTokenSource? _gitPending;
    private Task _gitRefresh = Task.CompletedTask;
    private string? _gitProjectId;
    private string? _gitStatusDirectory;
    private DateTimeOffset _gitLastRefresh;
    private GitStatusResult? _gitStatus;
    private string? _gitStatusError;
    private readonly Dictionary<string, (string Branch, int Dirty, int Ahead, int Behind, DateTimeOffset At)> _projectGitBadges = new(StringComparer.Ordinal);
    private Task _sidebarGitTask = Task.CompletedTask;
    private DateTimeOffset _sidebarGitLastScan;
    private bool _gitDrawerInitialized;
    private string? _gitDrawerPath;
    private bool _gitDrawerStaged;
    private string? _gitDrawerDirectoryOverride;
    // The repository whose files the drawer shows. Every action uses it, never the directory selected by then.
    private string? _gitDrawerRoot;
    private readonly Dictionary<string, string> _gitCommitDrafts = new(StringComparer.Ordinal);
    private CancellationTokenSource? _gitCommit;

    private Task RefreshGitStatusAsync(bool force = false)
    {
        if (_quitting) return Task.CompletedTask;
        var projectId = Project?.Id;
        var directory = ResolveGitStatusDirectory();
        // UI-thread callers share an active lookup, including overlapping manual clicks.
        if (directory != null && projectId == _gitProjectId && PathEquals(directory, _gitStatusDirectory))
        {
            if (!_gitRefresh.IsCompleted) return _gitRefresh;
            if (!force && DateTimeOffset.UtcNow - _gitLastRefresh < TimeSpan.FromSeconds(15)) return Task.CompletedTask;
        }
        else
        {
            var previous = _gitPending;
            _gitPending = null;
            previous?.Cancel();
            _gitProjectId = projectId;
            _gitLastRefresh = default;
            _gitStatusDirectory = directory;
            _gitStatus = null;
            _gitStatusError = null;
            if (_gitDrawerDirectoryOverride is null)
            {
                ResetGitDrawer(Localization.Strings.T("Status.ReadingGit"));
            }
            RenderGitStatus();
        }
        if (projectId is null || directory is null) return Task.CompletedTask;
        _gitPending = new CancellationTokenSource();
        return _gitRefresh = QueryGitAsync(projectId, directory, _gitPending);
    }

    private async Task QueryGitAsync(string projectId, string directory, CancellationTokenSource pending)
    {
        bool IsCurrent() => !_quitting && _gitPending == pending && Project?.Id == projectId &&
            PathEquals(directory, ResolveGitStatusDirectory());
        try
        {
            var result = await _git.GetStatusAsync(directory, pending.Token);
            if (!IsCurrent()) return;
            _gitStatusDirectory = directory;
            _gitLastRefresh = DateTimeOffset.UtcNow;
            _gitStatus = result;
            _gitStatusError = result.Succeeded ? null : GitError(result.ErrorCode, result.Error);
            RenderGitStatus();
            if (result.Succeeded)
            {
                var b = result.IsDetached ? "HEAD" : (result.Branch ?? "");
                var changed = !_projectGitBadges.TryGetValue(projectId, out var prevBadge)
                    || prevBadge.Branch != b || prevBadge.Dirty != result.Entries.Count;
                _projectGitBadges[projectId] = (b, result.Entries.Count, result.Ahead, result.Behind, DateTimeOffset.UtcNow);
                if (changed) RenderNavigation();
            }
            if (!Program.VerifyMode) _ = RefreshSidebarGitBadgesAsync();
        }
        catch (Exception ex)
        {
            if (IsCurrent())
            {
                _gitLastRefresh = DateTimeOffset.UtcNow;
                _gitStatus = null;
                _gitStatusError = ex.Message;
                RenderGitStatus();
            }
        }
        finally
        {
            if (_gitPending == pending) _gitPending = null;
            pending.Dispose();
        }
    }

    private string? ResolveGitStatusDirectory()
    {
        if (_gitDrawerDirectoryOverride is not null) return _gitDrawerDirectoryOverride;
        var project = Project;
        if (project is null) return null;
        var session = Session;
        var activePaneIds = PaneLayout.SessionIds(_layout.Panes);
        return session is not null && session.ProjectId == project.Id && activePaneIds.Contains(session.Id, StringComparer.Ordinal)
            ? session.WorkingDirectory
            : project.Directory;
    }

    private static bool PathEquals(string left, string? right)
    {
        if (right is null) return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            comparison);
    }

    private void RenderGitStatus()
    {
        if (this.FindControl<Button>("GitStatusButton") is not { } button ||
            this.FindControl<TextBlock>("GitStatusLabel") is not { } label) return;
        Motion.Spin(button as AtomUI.Desktop.Controls.Button, AtomUI.Icons.AntDesign.AntDesignIconKind.BranchesOutlined, Project is not null && _gitStatus is not { Succeeded: true } && _gitStatusError is null);

        if (Project is null)
        {
            label.Text = Localization.Strings.T("Git.SelectProject");
            ToolTip.SetTip(button, Localization.Strings.T("Git.SelectProjectTip"));
            C<TextBlock>("GitText").Text = Localization.Strings.T("Git.SelectProjectDetail");
            return;
        }
        if (_gitStatus is not { Succeeded: true } status)
        {
            label.Text = _gitStatusError is null ? Localization.Strings.T("Status.ReadingGit") : Localization.Strings.T("Git.Unavailable");
            var directory = _gitStatusDirectory ?? ResolveGitStatusDirectory();
            if (_gitStatusError is not null && _gitDrawerDirectoryOverride is null)
            {
                ResetGitDrawer(_gitStatusError, true);
            }
            ToolTip.SetTip(button, _gitStatusError is null
                ? Localization.Strings.F("Git.ReadingDirTip", directory)
                : Localization.Strings.F("Git.FailedTip", _gitStatusError ?? "", directory));
            C<TextBlock>("GitText").Text = _gitStatusError is null
                ? Localization.Strings.F("Git.ReadingDetail", directory)
                : $"{_gitStatusError}\n{Localization.Strings.F("Git.DirectoryLine", directory)}";
            return;
        }

        var branch = status.IsDetached ? "detached HEAD" : status.Branch ?? Localization.Strings.T("Git.UnknownBranch");
        var changes = status.Entries.Count == 0 ? Localization.Strings.T("Git.Clean") : Localization.Strings.F("Git.Changes", status.Entries.Count);
        var tracking = status.Ahead > 0 || status.Behind > 0
            ? $"  ↑{status.Ahead} ↓{status.Behind}"
            : "";
        label.Text = $"{branch} · {changes}{tracking}";
        var detail = Localization.Strings.F("Git.Detail", branch, changes, _gitStatusDirectory) +
            (status.Ahead > 0 || status.Behind > 0 ? Localization.Strings.F("Git.AheadBehind", status.Ahead, status.Behind) : "") +
            (status.Entries.Count == 0 ? "" : "\n" + string.Join('\n', status.Entries.Take(80).Select(entry =>
                $"{entry.IndexStatus}{entry.WorkTreeStatus} {entry.Path}" + (entry.OriginalPath is null ? "" : $" ← {entry.OriginalPath}")))) +
            (status.Truncated ? Localization.Strings.T("Git.Truncated") : "");
        ToolTip.SetTip(button, detail + Localization.Strings.T("Git.ClickTip"));
        C<TextBlock>("GitText").Text = detail;
        UpdateGitDrawerStatus(status);
    }

    private void InitializeGitDrawer()
    {
        if (_gitDrawerInitialized || this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { } drawer) return;
        _gitDrawerInitialized = true;
        drawer.FileSelected += async (path, staged) => await Guard(() => LoadGitFileDiffAsync(path, staged));
        drawer.StageRequested += path => Guard(() => StageGitFileAsync(path));
        drawer.UnstageRequested += path => Guard(() => UnstageGitFileAsync(path));
        drawer.CommitRequested += message => Guard(() => CommitGitAsync(message));
        drawer.SendPathRequested += path => Guard(() => SendGitPathAsync(path));
        drawer.SendDiffRequested += text => Guard(() => PasteDiffIntoActivePaneAsync(text));
        drawer.Closed += () =>
        {
            ResetGitDrawer(null);
            _gitDrawerDirectoryOverride = null;
            FocusActiveTerminal();
        };
        drawer.CancelCommitRequested += () => _gitCommit?.Cancel();
        _ = Task.Run(DeleteOldDiffFiles);
    }

    private void UpdateGitDrawerStatus(GitStatusResult status)
    {
        if (_gitDrawerDirectoryOverride is not null) return;
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { IsVisible: true } drawer) return;
        ShowGitDrawerStatus(drawer, status);
    }

    private void ShowGitDrawerStatus(Controls.GitDiffDrawer drawer, GitStatusResult status)
    {
        if (_gitDrawerRoot is null)
        {
            _gitDrawerRoot = status.Root;
            drawer.SetStatusMessage(null);
            drawer.CommitMessage = _gitCommitDrafts.GetValueOrDefault(status.Root ?? "", "");
        }
        drawer.SetStatus(status.IsDetached ? "HEAD" : status.Branch, status.Entries, status.Root);
    }

    /// <summary>Empties the drawer, so nothing of the previous repository can be acted on while another loads.</summary>
    private void ResetGitDrawer(string? message, bool error = false)
    {
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { } drawer)
        {
            return;
        }
        if (_gitDrawerRoot is { } root)
        {
            _gitCommitDrafts[root] = drawer.CommitMessage;
        }
        _gitDrawerRoot = null;
        _gitDrawerPath = null;
        drawer.CommitMessage = "";
        drawer.ClearDiff();
        drawer.SetStatus(null, []);
        drawer.SetStatusMessage(message, error);
    }

    internal static string GitError(string? code, string? detail)
    {
        var text = Localization.Strings.T("Error.Git." + (code ?? GitErrorCodes.Failed));
        return code is null or GitErrorCodes.Failed && !string.IsNullOrWhiteSpace(detail) ? $"{text}\n{detail}" : text;
    }

    private Task SendGitPathAsync(string path)
    {
        if (_gitDrawerRoot is not { } root)
        {
            return Task.CompletedTask;
        }
        var full = Path.GetFullPath(Path.Combine(root, path));
        // Relative to the terminal's own folder where that works; the list is relative to the repository.
        if (Session?.WorkingDirectory is { Length: > 0 } current && Path.GetRelativePath(current, full) is var relative &&
            !Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal) && !relative.StartsWith('-'))
        {
            full = relative;
        }
        var text = FormatDroppedPaths([full], Session?.Executable);
        return text.Length == 0 ? throw new InvalidOperationException(Localization.Strings.T("Paste.InvalidPath"))
            : SendTextToActivePaneAsync(text);
    }

    private static void DeleteOldDiffFiles()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in Directory.EnumerateFiles(Path.GetTempPath(), "termfold-diff-*.patch"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the next start tries again.
        }
    }

    internal async Task OpenGitDiffDrawerAsync()
    {
        InitializeGitDrawer();
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { } drawer) return;
        _gitDrawerDirectoryOverride = null;
        drawer.IsVisible = true;
        await RefreshGitStatusAsync(force: true);
        if (_gitStatus is { Succeeded: true } status)
        {
            UpdateGitDrawerStatus(status);
            var rows = Controls.GitDiffDrawer.BuildRows(status.Entries);
            if (rows.Count > 0 && _gitDrawerPath is null)
                await LoadGitFileDiffAsync(rows[0].Path, rows[0].Staged);
        }
    }

    internal async Task OpenGitDiffForDirectoryAsync(string directory)
    {
        InitializeGitDrawer();
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { } drawer) return;
        ResetGitDrawer(Localization.Strings.T("Status.ReadingGit"));
        _gitDrawerDirectoryOverride = directory;
        drawer.IsVisible = true;
        var status = await _git.GetStatusAsync(directory, _windowClosedCts.Token);
        if (_gitDrawerDirectoryOverride != directory)
        {
            return;
        }
        if (!status.Succeeded)
        {
            drawer.SetStatusMessage(GitError(status.ErrorCode, status.Error), true);
            return;
        }
        ShowGitDrawerStatus(drawer, status);
        var rows = Controls.GitDiffDrawer.BuildRows(status.Entries);
        if (rows.Count > 0) await LoadGitFileDiffAsync(rows[0].Path, rows[0].Staged);
    }

    private async Task LoadGitFileDiffAsync(string path, bool staged)
    {
        var directory = _gitDrawerRoot;
        if (directory is null) return;
        _gitDrawerPath = path;
        _gitDrawerStaged = staged;
        var result = await _git.GetFileDiffAsync(directory, path, staged, _windowClosedCts.Token);
        if (_gitDrawerRoot != directory || _gitDrawerPath != path || _gitDrawerStaged != staged)
        {
            return;
        }
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is { } drawer)
        {
            drawer.SetDiff(path, staged, result.Succeeded ? result : result with { Error = GitError(result.ErrorCode, result.Error) });
        }
    }

    private async Task StageGitFileAsync(string path)
    {
        var directory = _gitDrawerRoot;
        var drawer = this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl");
        if (directory is null || drawer is null) return;
        var result = await _git.StageFileAsync(directory, path, _windowClosedCts.Token);
        if (!result.Succeeded)
        {
            drawer.SetStatusMessage(GitError(result.ErrorCode, result.Error), true);
            return;
        }
        if (_gitDrawerRoot != directory)
        {
            return;
        }
        _gitDrawerPath = null;
        drawer.ClearDiff();
        drawer.SetStatusMessage(Localization.Strings.T("GitDiff.StagedNotice"));
        await RefreshActiveGitDrawerAsync(drawer);
    }

    private async Task UnstageGitFileAsync(string path)
    {
        var directory = _gitDrawerRoot;
        var drawer = this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl");
        if (directory is null || drawer is null) return;
        var result = await _git.UnstageFileAsync(directory, path, _windowClosedCts.Token);
        if (!result.Succeeded)
        {
            drawer.SetStatusMessage(GitError(result.ErrorCode, result.Error), true);
            return;
        }
        if (_gitDrawerRoot != directory)
        {
            return;
        }
        _gitDrawerPath = null;
        drawer.ClearDiff();
        drawer.SetStatusMessage(Localization.Strings.T("GitDiff.UnstagedNotice"));
        await RefreshActiveGitDrawerAsync(drawer);
    }

    private async Task CommitGitAsync(string message)
    {
        var drawer = this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl");
        if (_gitDrawerRoot is not { } root || drawer is null || _gitCommit is not null)
        {
            return;
        }
        // A hook can take minutes. The name keeps the result clear if another repository is shown by then.
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(_windowClosedCts.Token);
        _gitCommit = pending;
        drawer.SetCommitting(true);
        drawer.SetStatusMessage(Localization.Strings.F("GitDiff.Committing", name));
        try
        {
            var result = await _git.CommitAsync(root, message, pending.Token);
            if (!result.Succeeded)
            {
                drawer.SetStatusMessage($"{Localization.Strings.F("GitDiff.CommitFailedIn", name)}\n{GitError(result.ErrorCode, result.Error)}", true);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            drawer.SetStatusMessage(Localization.Strings.F("GitDiff.CommitCancelled", name));
            return;
        }
        finally
        {
            _gitCommit = null;
            drawer.SetCommitting(false);
        }
        _gitCommitDrafts.Remove(root);
        if (_gitDrawerRoot == root)
        {
            drawer.ClearCommitInput();
            _gitDrawerPath = null;
            drawer.ClearDiff();
        }
        drawer.SetStatusMessage(Localization.Strings.F("GitDiff.CommittedIn", name));
        if (_gitDrawerRoot == root)
        {
            await RefreshActiveGitDrawerAsync(drawer);
        }
    }

    private async Task RefreshActiveGitDrawerAsync(Controls.GitDiffDrawer drawer)
    {
        if (_gitDrawerDirectoryOverride is { Length: > 0 } dir)
        {
            var status = await _git.GetStatusAsync(dir, _windowClosedCts.Token);
            if (_gitDrawerDirectoryOverride != dir)
            {
                return;
            }
            if (status.Succeeded)
            {
                ShowGitDrawerStatus(drawer, status);
            }
            else
            {
                drawer.SetStatusMessage(GitError(status.ErrorCode, status.Error), true);
            }
            return;
        }
        await RefreshGitStatusAsync(force: true);
    }

    private async Task RefreshSidebarGitBadgesAsync()
    {
        if (_quitting || Program.VerifyMode || !_sidebarGitTask.IsCompleted) return;
        var now = DateTimeOffset.UtcNow;
        if (now - _sidebarGitLastScan < TimeSpan.FromSeconds(30)) return;
        _sidebarGitLastScan = now;
        var snapshot = _projects
            .Where(p => Directory.Exists(p.Directory) && (!_projectGitBadges.TryGetValue(p.Id, out var b) || now - b.At > TimeSpan.FromSeconds(60)))
            .Take(12)
            .Select(p => (p.Id, p.Directory))
            .ToList();
        if (snapshot.Count == 0) return;

        _sidebarGitTask = Task.Run(async () =>
        {
            var anyChanged = false;
            foreach (var (pid, dir) in snapshot)
            {
                if (_quitting) return;
                try
                {
                    var res = await _git.GetStatusAsync(dir, _windowClosedCts.Token);
                    if (res.Succeeded)
                    {
                        var branch = res.IsDetached ? "HEAD" : (res.Branch ?? "");
                        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (!_projectGitBadges.TryGetValue(pid, out var old) || old.Branch != branch || old.Dirty != res.Entries.Count)
                                anyChanged = true;
                            _projectGitBadges[pid] = (branch, res.Entries.Count, res.Ahead, res.Behind, DateTimeOffset.UtcNow);
                        });
                    }
                }
                catch { }
            }
            if (anyChanged && !_quitting)
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(RenderNavigation);
        });
        await _sidebarGitTask;
    }

    private async void GitStatusClick(object? sender, RoutedEventArgs e)
    {
        await OpenGitDiffDrawerAsync();
    }
}
