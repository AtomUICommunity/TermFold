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
            _gitStatusError = result.Error;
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
        drawer.SendPathRequested += text => Guard(() => SendTextToActivePaneAsync(text));
        drawer.SendDiffRequested += text => Guard(() => PasteDiffIntoActivePaneAsync(text));
        drawer.Closed += () => { _gitDrawerDirectoryOverride = null; _gitDrawerPath = null; FocusActiveTerminal(); };
    }

    private void UpdateGitDrawerStatus(GitStatusResult status)
    {
        if (_gitDrawerDirectoryOverride is not null) return;
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { IsVisible: true } drawer) return;
        var branch = status.IsDetached ? "HEAD" : status.Branch;
        drawer.SetStatus(branch, status.Entries);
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
        else if (_gitStatus is null && _gitStatusError is { Length: > 0 } error)
        {
            drawer.SetStatusMessage(error, true);
        }
    }

    internal async Task OpenGitDiffForDirectoryAsync(string directory)
    {
        InitializeGitDrawer();
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is not { } drawer) return;
        _gitDrawerDirectoryOverride = directory;
        _gitDrawerPath = null;
        drawer.ClearDiff();
        drawer.IsVisible = true;
        var status = await _git.GetStatusAsync(directory, _windowClosedCts.Token);
        if (!status.Succeeded)
        {
            drawer.SetStatusMessage(status.Error ?? Localization.Strings.T("GitDiff.LoadFailed"), true);
            return;
        }
        drawer.SetStatus(status.IsDetached ? "HEAD" : status.Branch, status.Entries);
        var rows = Controls.GitDiffDrawer.BuildRows(status.Entries);
        if (rows.Count > 0) await LoadGitFileDiffAsync(rows[0].Path, rows[0].Staged);
    }

    private async Task LoadGitFileDiffAsync(string path, bool staged)
    {
        var directory = ResolveGitStatusDirectory();
        if (directory is null) return;
        _gitDrawerPath = path;
        _gitDrawerStaged = staged;
        var result = await _git.GetFileDiffAsync(directory, path, staged, _windowClosedCts.Token);
        if (this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl") is { } drawer)
            drawer.SetDiff(path, staged, result);
    }

    private async Task StageGitFileAsync(string path)
    {
        var directory = ResolveGitStatusDirectory();
        var drawer = this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl");
        if (directory is null || drawer is null) return;
        var result = await _git.StageFileAsync(directory, path, _windowClosedCts.Token);
        if (!result.Succeeded)
        {
            drawer.SetStatusMessage(result.Error ?? Localization.Strings.T("GitDiff.ActionFailed"), true);
            return;
        }
        _gitDrawerPath = null;
        drawer.ClearDiff();
        drawer.SetStatusMessage(Localization.Strings.T("GitDiff.StagedNotice"));
        await RefreshActiveGitDrawerAsync(drawer);
    }

    private async Task UnstageGitFileAsync(string path)
    {
        var directory = ResolveGitStatusDirectory();
        var drawer = this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl");
        if (directory is null || drawer is null) return;
        var result = await _git.UnstageFileAsync(directory, path, _windowClosedCts.Token);
        if (!result.Succeeded)
        {
            drawer.SetStatusMessage(result.Error ?? Localization.Strings.T("GitDiff.ActionFailed"), true);
            return;
        }
        _gitDrawerPath = null;
        drawer.ClearDiff();
        drawer.SetStatusMessage(Localization.Strings.T("GitDiff.UnstagedNotice"));
        await RefreshActiveGitDrawerAsync(drawer);
    }

    private async Task CommitGitAsync(string message)
    {
        var directory = ResolveGitStatusDirectory();
        var drawer = this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl");
        if (directory is null || drawer is null) return;
        var result = await _git.CommitAsync(directory, message, _windowClosedCts.Token);
        if (!result.Succeeded)
        {
            drawer.SetStatusMessage(result.Error ?? Localization.Strings.T("GitDiff.CommitFailed"), true);
            return;
        }
        drawer.ClearCommitInput();
        _gitDrawerPath = null;
        drawer.ClearDiff();
        drawer.SetStatusMessage(Localization.Strings.T("GitDiff.Committed"));
        await RefreshActiveGitDrawerAsync(drawer);
    }

    private async Task RefreshActiveGitDrawerAsync(Controls.GitDiffDrawer drawer)
    {
        if (_gitDrawerDirectoryOverride is { Length: > 0 } dir)
        {
            var status = await _git.GetStatusAsync(dir, _windowClosedCts.Token);
            if (status.Succeeded) drawer.SetStatus(status.IsDetached ? "HEAD" : status.Branch, status.Entries);
            else drawer.SetStatusMessage(status.Error ?? Localization.Strings.T("GitDiff.ActionFailed"), true);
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
