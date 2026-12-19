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
        var baseRef = dialog.Text(Localization.Strings.T("Worktree.BaseRef"), "HEAD", Localization.Strings.T("Worktree.BaseRefHint"));
        var attachExisting = dialog.Check(Localization.Strings.T("Worktree.AttachExisting"), false);
        var tool = dialog.Select(Localization.Strings.T("ToolSession.Tool"), _tools.Select(t => t.Name),
            Math.Max(0, _tools.FindIndex(t => t.Id == ResolveDefaultToolProfile().Id)));
        dialog.Note(Localization.Strings.T("Worktree.Note"));
        dialog.Actions(async () =>
        {
            var preset = _tools[Math.Clamp(tool.SelectedIndex, 0, _tools.Count - 1)];
            var worktree = await CreateWorktreeAsync(project, name.Text, baseRef.Text, attachExisting.IsChecked == true);
            await _createLock.WaitAsync();
            await _refreshGate.WaitAsync();
            try
            {
                var spec = await BuildLaunchSpecAsync(preset, project, GitWorktrees.MapDirectory(worktree, project.Directory),
                    name: $"{preset.Name} · {Path.GetFileName(worktree.Path)}");
                var session = await _client.CreateAsync(spec);
                BeginWorkspace(project.Id, session.Id, Path.GetFileName(worktree.Path));
                _layout.SelectedProjectId = project.Id; _layout.SelectedSessionId = session.Id;
                _sessions = (await _client.ListAsync()).Where(s => !SessionWindowClaimTable.IsClaimedByOther(s.Id, this)).ToList(); NormalizePanes();
                SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
                if (!string.IsNullOrWhiteSpace(WorktreeSetupCommandFor(project)))
                    _ = RunWorktreeSetupCommandAsync(session.Id, WorktreeSetupCommandFor(project));
            }
            finally { _refreshGate.Release(); _createLock.Release(); }
        }, Localization.Strings.T("Worktree.CreateBtn"));
        await dialog.ShowDialog<bool>(this);
    }

    /// <summary>Creates a worktree for <paramref name="project"/> and remembers it for clean-up.</summary>
    internal async Task<ManagedWorktree> CreateWorktreeAsync(ProjectProfile project, string? name, string? baseRef = null, bool attachExistingBranch = false)
    {
        var worktree = await _worktrees.CreateAsync(project.Directory, string.IsNullOrWhiteSpace(name) ? "" : name,
            baseRef: baseRef, attachExistingBranch: attachExistingBranch);
        _settings.Worktrees.RemoveAll(w => PathEquals(w.Path, worktree.Path));
        _settings.Worktrees.Add(worktree);
        _store.SaveSettings(_settings);
        Notice(Localization.Strings.F("Worktree.CreatedNotice", worktree.Branch, worktree.Path));
        return worktree;
    }

    private async Task RunWorktreeSetupCommandAsync(string sessionId, string command)
    {
        try
        {
            await Task.Delay(900, _windowClosedCts.Token);
            if (_sessions.All(s => s.Id != sessionId) || string.IsNullOrWhiteSpace(command)) return;
            await _client.WriteInputAsync(sessionId, System.Text.Encoding.UTF8.GetBytes(command.TrimEnd() + "\r"));
        }
        catch (Exception ex) { Log.Debug(ex, "Worktree setup command failed for {SessionId}", sessionId); }
    }

    private async Task OpenWorktreeTerminalAsync(ProjectProfile project, string directory, string? workspaceName = null)
    {
        var existing = _sessions.FirstOrDefault(s => s.ProjectId == project.Id && s.State == SessionStates.Running
            && !string.IsNullOrWhiteSpace(s.WorkingDirectory)
            && (PathEquals(s.WorkingDirectory, directory) || IsUnder(s.WorkingDirectory, directory)));
        if (existing is not null) { await JumpToSessionAsync(existing); return; }
        var preset = ResolveDefaultToolProfile();
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            var spec = await BuildLaunchSpecAsync(preset, project, directory,
                name: $"{preset.Name} · {workspaceName ?? Path.GetFileName(directory)}");
            var session = await _client.CreateAsync(spec);
            BeginWorkspace(project.Id, session.Id, workspaceName ?? Path.GetFileName(directory));
            _layout.SelectedProjectId = project.Id; _layout.SelectedSessionId = session.Id;
            _sessions = (await _client.ListAsync()).Where(s => !SessionWindowClaimTable.IsClaimedByOther(s.Id, this)).ToList(); NormalizePanes();
            SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
            if (!string.IsNullOrWhiteSpace(WorktreeSetupCommandFor(project)))
                _ = RunWorktreeSetupCommandAsync(session.Id, WorktreeSetupCommandFor(project));
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }

    internal async Task ShowWorktreeManagerAsync()
    {
        if (Project is not { } project) { Notice(Localization.Strings.T("Notice.AddProjectFirst")); return; }
        if (await _worktrees.FindRepositoryAsync(project.Directory) is null) { Notice(Localization.Strings.T("Worktree.NotARepo"), true); return; }
        var dialog = new Controls.WorktreeManagerDialog();
        async Task ReloadAsync()
        {
            var list = await _worktrees.ListAsync(project.Directory, _windowClosedCts.Token);
            var main = list.FirstOrDefault(w => w.IsMain)?.Path ?? project.Directory;
            var rows = new List<Controls.WorktreeManagerRow>();
            foreach (var info in list)
            {
                WorktreeState? state = null;
                if (!info.IsBare && Directory.Exists(info.Path))
                {
                    try
                    {
                        state = await _worktrees.GetStateAsync(new ManagedWorktree
                        {
                            Path = info.Path, Repository = main, Branch = info.Branch ?? ""
                        }, _windowClosedCts.Token);
                    }
                    catch (Exception ex) { Log.Debug(ex, "Worktree state failed for {Path}", info.Path); }
                }
                var terminals = _sessions.Count(s => s.ProjectId == project.Id && !string.IsNullOrWhiteSpace(s.WorkingDirectory)
                    && (PathEquals(s.WorkingDirectory, info.Path) || IsUnder(s.WorkingDirectory, info.Path)));
                rows.Add(new Controls.WorktreeManagerRow(info, state, terminals));
            }
            dialog.SetRows(rows);
        }
        dialog.RefreshRequested = async () => { await Guard(ReloadAsync); };
        dialog.PruneRequested = async () => await Guard(async () =>
        {
            var result = await _worktrees.PruneAsync(project.Directory, _windowClosedCts.Token);
            dialog.SetStatusMessage(result.Succeeded
                ? Localization.Strings.T("Worktree.PrunedNotice")
                : result.Error ?? Localization.Strings.T("Worktree.ActionFailed"), !result.Succeeded);
            await ReloadAsync();
        });
        dialog.OpenRequested = async info => await Guard(() => OpenWorktreeTerminalAsync(project, info.Path));
        dialog.DiffRequested = async info => await Guard(() => OpenGitDiffForDirectoryAsync(info.Path));
        dialog.MergeRequested = async info => await Guard(async () =>
        {
            if (info.Branch is null) return;
            var list = await _worktrees.ListAsync(project.Directory, _windowClosedCts.Token);
            var main = list.FirstOrDefault(w => w.IsMain)?.Path ?? project.Directory;
            var defaultBase = await _worktrees.ResolveDefaultBaseBranchAsync(main, _windowClosedCts.Token);
            var mergeDialog = new FormDialog(Localization.Strings.T("Worktree.MergeDialogTitle"), 460);
            var target = mergeDialog.Text(Localization.Strings.T("Worktree.MergeTarget"), defaultBase);
            var squash = mergeDialog.Check(Localization.Strings.T("Worktree.MergeSquash"), false);
            mergeDialog.Note(Localization.Strings.T("Worktree.MergeNote"));
            mergeDialog.Actions(() => Task.CompletedTask, Localization.Strings.T("Worktree.MergeBtn"));
            if (!await mergeDialog.ShowDialog<bool>(dialog)) return;
            var targetBranch = (target.Text ?? defaultBase).Trim();
            if (targetBranch.Length == 0) targetBranch = defaultBase;
            var result = await _worktrees.MergeIntoBaseAsync(main, info.Branch, targetBranch, squash.IsChecked == true, _windowClosedCts.Token);
            if (!result.Succeeded)
            {
                var message = result.HasConflicts
                    ? Localization.Strings.T("Worktree.MergeConflictAborted")
                    : Localization.Strings.F("Worktree.MergeFailed", result.Message);
                dialog.SetStatusMessage(message, true);
                Notice(message, true);
                return;
            }
            var merged = Localization.Strings.F("Worktree.MergedIntoNotice", targetBranch);
            dialog.SetStatusMessage(merged);
            Notice(merged);
            await ReloadAsync();
            if (!await ConfirmAsync(Localization.Strings.T("Worktree.MergeCleanupTitle"),
                    Localization.Strings.F("Worktree.MergeCleanupConfirm", targetBranch, info.Path), dialog)) return;
            var worktree = new ManagedWorktree { Path = info.Path, Repository = main, Branch = info.Branch };
            var state = await _worktrees.GetStateAsync(worktree, _windowClosedCts.Token);
            if (!state.IsClean && !await ConfirmAsync(Localization.Strings.T("Worktree.ManagerForceTitle"),
                    Localization.Strings.F("Worktree.ManagerForceConfirm", info.Path, state.ChangedFiles, state.UnmergedCommits), dialog)) return;
            try
            {
                var branchDeleted = await _worktrees.RemoveAsync(worktree, force: !state.IsClean, _windowClosedCts.Token);
                _settings.Worktrees.RemoveAll(w => PathEquals(w.Path, info.Path));
                _store.SaveSettings(_settings);
                dialog.SetStatusMessage(Localization.Strings.F(branchDeleted
                    ? "Worktree.RemovedNotice" : "Worktree.RemovedKeptBranchNotice", info.Path, info.Branch));
                await ReloadAsync();
            }
            catch (Exception ex) { dialog.SetStatusMessage(ex.Message, true); }
        });
        dialog.RebaseRequested = async info => await Guard(async () =>
        {
            if (info.Branch is null) return;
            var list = await _worktrees.ListAsync(project.Directory, _windowClosedCts.Token);
            var main = list.FirstOrDefault(w => w.IsMain)?.Path ?? project.Directory;
            var defaultBase = await _worktrees.ResolveDefaultBaseBranchAsync(main, _windowClosedCts.Token);
            var rebaseDialog = new FormDialog(Localization.Strings.T("Worktree.RebaseDialogTitle"), 460);
            var target = rebaseDialog.Text(Localization.Strings.T("Worktree.MergeTarget"), defaultBase);
            rebaseDialog.Note(Localization.Strings.T("Worktree.RebaseNote"));
            rebaseDialog.Actions(() => Task.CompletedTask, Localization.Strings.T("Worktree.RebaseBtn"));
            if (!await rebaseDialog.ShowDialog<bool>(dialog)) return;
            var targetBranch = (target.Text ?? defaultBase).Trim();
            if (targetBranch.Length == 0) targetBranch = defaultBase;
            var result = await _worktrees.RebaseOntoBaseAsync(info.Path, targetBranch, _windowClosedCts.Token);
            if (!result.Succeeded)
            {
                var message = result.HasConflicts
                    ? Localization.Strings.T("Worktree.RebaseConflict")
                    : Localization.Strings.F("Worktree.RebaseFailed", result.Message);
                dialog.SetStatusMessage(message, true);
                Notice(message, true);
                if (result.HasConflicts) await OpenWorktreeTerminalAsync(project, info.Path);
                return;
            }
            var done = Localization.Strings.F("Worktree.RebaseDoneNotice", info.Branch, targetBranch);
            dialog.SetStatusMessage(done);
            await ReloadAsync();
        });
        dialog.PullRequestRequested = async info => await Guard(async () =>
        {
            if (info.Branch is null) return;
            var list = await _worktrees.ListAsync(project.Directory, _windowClosedCts.Token);
            var main = list.FirstOrDefault(w => w.IsMain)?.Path ?? project.Directory;
            var baseBranch = await _worktrees.ResolveDefaultBaseBranchAsync(main, _windowClosedCts.Token);
            var remoteUrl = await _worktrees.GetRemoteUrlAsync(main, "origin", _windowClosedCts.Token);
            var compareUrl = GitWorktrees.BuildPullRequestUrl(remoteUrl ?? "", baseBranch, info.Branch);
            if (compareUrl is null)
            {
                var message = Localization.Strings.T("Worktree.PrNoRemote");
                dialog.SetStatusMessage(message, true);
                Notice(message, true);
                return;
            }
            if (!await _worktrees.HasRemoteBranchAsync(main, info.Branch, _windowClosedCts.Token))
            {
                if (!await ConfirmAsync(Localization.Strings.T("Worktree.PrDialogTitle"),
                        Localization.Strings.F("Worktree.PrPushConfirm", info.Branch), dialog)) return;
                var push = await _worktrees.PushBranchAsync(info.Path, info.Branch, _windowClosedCts.Token);
                if (!push.Succeeded)
                {
                    var message = Localization.Strings.F("Worktree.PrPushFailed", push.Message);
                    dialog.SetStatusMessage(message, true);
                    Notice(message, true);
                    return;
                }
            }
            try
            {
                OpenExternalUrl(compareUrl);
                var opened = Localization.Strings.T("Worktree.PrOpened");
                dialog.SetStatusMessage(opened);
                Notice(opened);
            }
            catch (Exception ex)
            {
                var message = Localization.Strings.F("Worktree.PrOpenFailed", ex.Message);
                dialog.SetStatusMessage(message, true);
                Notice(message, true);
            }
        });
        dialog.DeleteRequested = async info => await Guard(async () =>
        {
            if (info.Branch is null) return;
            var list = await _worktrees.ListAsync(project.Directory, _windowClosedCts.Token);
            var main = list.FirstOrDefault(w => w.IsMain)?.Path ?? project.Directory;
            if (!await ConfirmAsync(Localization.Strings.T("Worktree.ManagerDeleteTitle"),
                    Localization.Strings.F("Worktree.ManagerDeleteConfirm", info.Path, info.Branch), dialog)) return;
            var worktree = new ManagedWorktree { Path = info.Path, Repository = main, Branch = info.Branch };
            var state = await _worktrees.GetStateAsync(worktree, _windowClosedCts.Token);
            if (!state.IsClean && !await ConfirmAsync(Localization.Strings.T("Worktree.ManagerForceTitle"),
                    Localization.Strings.F("Worktree.ManagerForceConfirm", info.Path, state.ChangedFiles, state.UnmergedCommits), dialog)) return;
            try
            {
                var branchDeleted = await _worktrees.RemoveAsync(worktree, force: !state.IsClean, _windowClosedCts.Token);
                _settings.Worktrees.RemoveAll(w => PathEquals(w.Path, info.Path));
                _store.SaveSettings(_settings);
                dialog.SetStatusMessage(Localization.Strings.F(branchDeleted
                    ? "Worktree.RemovedNotice" : "Worktree.RemovedKeptBranchNotice", info.Path, info.Branch));
                await ReloadAsync();
            }
            catch (Exception ex) { dialog.SetStatusMessage(ex.Message, true); }
        });
        await Guard(ReloadAsync);
        await dialog.ShowDialog(this);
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
