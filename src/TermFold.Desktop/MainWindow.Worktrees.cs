using Serilog;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;

/// <summary>
/// Terminals in their own Git worktree: an agent works on its own branch and folder, so several can run on one
/// repository side by side. Closing the last terminal of a worktree offers to remove it, and says first what
/// would be lost.
/// </summary>
public partial class MainWindow
{
    private readonly GitWorktrees _worktrees = new();

    /// <summary>Palette and project menu: asks for a task name, then opens the default tool in a new worktree.</summary>
    internal async Task NewWorktreeSessionAsync()
    {
        if (Project is not { } project) { Notice(Localization.Strings.T("Notice.AddProjectFirst")); return; }
        if (await _worktrees.FindRepositoryAsync(project.Directory) is null) { Notice(Localization.Strings.T("Worktree.NotARepo"), true); return; }
        var dialog = new FormDialog(Localization.Strings.T("Worktree.NewTitle"), 520);
        var name = dialog.Text(Localization.Strings.T("Worktree.NameLabel"), "", Localization.Strings.T("Worktree.NameHint"));
        var tool = dialog.Select(Localization.Strings.T("ToolSession.Tool"), _tools.Select(t => t.Name),
            Math.Max(0, _tools.FindIndex(t => t.Id == ResolveDefaultToolProfile().Id)));
        dialog.Note(Localization.Strings.T("Worktree.Note"));
        dialog.Actions(async () =>
        {
            var preset = _tools[Math.Clamp(tool.SelectedIndex, 0, _tools.Count - 1)];
            var worktree = await CreateWorktreeAsync(project, name.Text);
            await _createLock.WaitAsync();
            await _refreshGate.WaitAsync();
            try
            {
                var spec = await BuildLaunchSpecAsync(preset, project, GitWorktrees.MapDirectory(worktree, project.Directory),
                    name: $"{preset.Name} · {Path.GetFileName(worktree.Path)}");
                var session = await _client.CreateAsync(spec);
                BeginWorkspace(project.Id, session.Id, Path.GetFileName(worktree.Path));
                _layout.SelectedProjectId = project.Id; _layout.SelectedSessionId = session.Id;
                _sessions = (await _client.ListAsync()).ToList(); NormalizePanes();
                SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
            }
            finally { _refreshGate.Release(); _createLock.Release(); }
        }, Localization.Strings.T("Worktree.CreateBtn"));
        await dialog.ShowDialog<bool>(this);
    }

    /// <summary>Creates a worktree for <paramref name="project"/> and remembers it for clean-up.</summary>
    internal async Task<ManagedWorktree> CreateWorktreeAsync(ProjectProfile project, string? name)
    {
        var worktree = await _worktrees.CreateAsync(project.Directory, string.IsNullOrWhiteSpace(name) ? "" : name);
        _settings.Worktrees.RemoveAll(w => PathEquals(w.Path, worktree.Path));
        _settings.Worktrees.Add(worktree);
        _store.SaveSettings(_settings);
        Notice(Localization.Strings.F("Worktree.CreatedNotice", worktree.Branch, worktree.Path));
        return worktree;
    }

    /// <summary>The managed worktree <paramref name="directory"/> is in, if any.</summary>
    private ManagedWorktree? WorktreeOf(string? directory) => string.IsNullOrWhiteSpace(directory) ? null
        : _settings.Worktrees.FirstOrDefault(w => PathEquals(w.Path, directory) || IsUnder(directory, w.Path));

    private static bool IsUnder(string path, string folder)
    {
        try
        {
            var relative = Path.GetRelativePath(folder, path);
            return relative != "." && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
        }
        catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// After a terminal closed: when no other terminal works in its worktree any more, offers to remove the
    /// worktree. A clean one is a plain question; one with changes or commits found nowhere else says so and
    /// keeps the branch.
    /// </summary>
    private async Task OfferWorktreeCleanupAsync(SessionInfo closed)
    {
        if (WorktreeOf(closed.WorkingDirectory) is not { } worktree) return;
        if (_sessions.Any(s => s.Id != closed.Id && WorktreeOf(s.WorkingDirectory) == worktree)) return;
        WorktreeState state;
        try { state = await _worktrees.GetStateAsync(worktree); }
        catch (Exception ex) { Log.Debug(ex, "Worktree state of {Path} failed", worktree.Path); return; }
        if (!state.Exists)
        {
            _settings.Worktrees.Remove(worktree);
            _store.SaveSettings(_settings);
            return;
        }
        var text = state.IsClean
            ? Localization.Strings.F("Worktree.RemoveCleanConfirm", worktree.Path, worktree.Branch)
            : Localization.Strings.F("Worktree.RemoveDirtyConfirm", worktree.Path, state.ChangedFiles, state.UnmergedCommits, worktree.Branch);
        if (!await ConfirmAsync(Localization.Strings.T("Worktree.RemoveTitle"), text)) return;
        try
        {
            var branchDeleted = await _worktrees.RemoveAsync(worktree, force: !state.IsClean);
            _settings.Worktrees.Remove(worktree);
            _store.SaveSettings(_settings);
            Notice(Localization.Strings.F(branchDeleted ? "Worktree.RemovedNotice" : "Worktree.RemovedKeptBranchNotice", worktree.Path, worktree.Branch));
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
