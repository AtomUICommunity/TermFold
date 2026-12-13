using Avalonia.Controls;
using Avalonia.Interactivity;
using TermFold.Data;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private readonly GitService _git = new();
    private readonly SemaphoreSlim _gitRefreshGate = new(1, 1);
    private string? _gitStatusDirectory;
    private DateTimeOffset _gitLastRefresh;
    private GitStatusResult? _gitStatus;
    private string? _gitStatusError;

    private async Task RefreshGitStatusAsync(bool force = false)
    {
        if (_quitting) return;
        string? requestedProjectId = null;
        string? requestedDirectory = null;
        await _gitRefreshGate.WaitAsync();
        try
        {
            if (_quitting) return;
            var project = Project;
            var directory = ResolveGitStatusDirectory();
            requestedProjectId = project?.Id;
            requestedDirectory = directory;
            if (project is null || directory is null)
            {
                _gitStatusDirectory = null;
                _gitStatus = null;
                _gitStatusError = null;
                RenderGitStatus();
                return;
            }
            if (!force && PathEquals(directory, _gitStatusDirectory) && DateTimeOffset.UtcNow - _gitLastRefresh < TimeSpan.FromSeconds(15)) return;
            if (!PathEquals(directory, _gitStatusDirectory))
            {
                _gitLastRefresh = default;
                _gitStatusDirectory = directory;
                _gitStatus = null;
                _gitStatusError = null;
                RenderGitStatus();
            }

            var result = await _git.GetStatusAsync(directory);
            if (Project?.Id != project.Id || !PathEquals(directory, ResolveGitStatusDirectory())) return;
            _gitStatusDirectory = directory;
            _gitLastRefresh = DateTimeOffset.UtcNow;
            _gitStatus = result;
            _gitStatusError = result.Error;
            RenderGitStatus();
        }
        catch (Exception ex)
        {
            var currentDirectory = ResolveGitStatusDirectory();
            if (requestedProjectId is not null && Project?.Id == requestedProjectId && requestedDirectory is not null &&
                currentDirectory is not null && PathEquals(currentDirectory, requestedDirectory))
            {
                _gitStatusDirectory = requestedDirectory;
                _gitLastRefresh = DateTimeOffset.UtcNow;
                _gitStatus = null;
                _gitStatusError = ex.Message;
                RenderGitStatus();
            }
        }
        finally { _gitRefreshGate.Release(); }
    }

    private string? ResolveGitStatusDirectory()
    {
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
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private void RenderGitStatus()
    {
        if (this.FindControl<Button>("GitStatusButton") is not { } button ||
            this.FindControl<TextBlock>("GitStatusLabel") is not { } label) return;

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
                : $"{_gitStatusError}\n目录：{directory}";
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
    }

    private async void GitStatusClick(object? sender, RoutedEventArgs e)
    {
        C<Border>("Inspector").IsVisible = true;
        await RefreshGitStatusAsync(force: true);
    }
}
