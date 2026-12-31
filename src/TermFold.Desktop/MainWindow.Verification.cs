#if TERMFOLD_VERIFY
using System.Diagnostics;
using System.Text.Json;
using AtomUI;
using AtomUI.Desktop.Controls;
using AtomUI.Theme;
using AtomUI.Theme.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Iciclecreek.Terminal;
using TermFold.Data;
using TermFold.Protocol;

namespace TermFold.Desktop;
public sealed partial class MainWindow
{
    private volatile string? _pollOnlySession;
    /// <summary>Alpha of a palette brush resource, so opacity assertions read the real rendered value.</summary>
    private static int ResourceAlpha(string key) =>
        Application.Current!.Resources[key] is ISolidColorBrush brush ? brush.Color.A : -1;
    /// <summary>Alpha of AtomUI's drawn window frame, which lies outside this window's own content; -1 when it is missing.</summary>
    private int WindowFrameAlpha()
    {
        Avalonia.Visual root = this;
        while (Avalonia.VisualTree.VisualExtensions.GetVisualParent(root) is { } parent) root = parent;
        var frame = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<Border>().FirstOrDefault(b => b.Name == "PART_WindowFrame");
        return frame is null ? -1 : frame.Background is ISolidColorBrush brush ? brush.Color.A : 0;
    }

    /// <summary>Alpha of the window background itself: 0 means the backdrop material can show through.</summary>
    private int WindowAlpha() => Background is ISolidColorBrush brush ? brush.Color.A : -1;
    // Runs on a real desktop with an isolated host; invoked only by the verification script.
    private async Task VerifyReattachAsync()
    {
        var checkpoint = Path.Combine(Program.DataDirectory, "before.txt");
        try
        {
            var host = (await _client.GetHostInfoAsync()).ProcessId;
            var ids = PaneLayout.SessionIds(_layout.Panes).ToArray();
            if (!File.Exists(checkpoint))
            {
                if (ids.Length != 1) throw new Exception("Expected a fresh workspace.");
                await CreateShellAsync("horizontal");
                ids = PaneLayout.SessionIds(_layout.Panes).ToArray();
                var detached = ((App)Application.Current!).OpenSecondaryWindow(this, workspaceId: _layout.SelectedWorkspaceId)
                    ?? throw new Exception("Could not detach the workspace.");
                await UntilAsync(() => Task.FromResult(ids.Length == 2 && ids.All(detached._connections.ContainsKey)));
                await detached._terminals[ids[0]].SendInputAsync("$tfProof = 13579; echo ($tfProof + 1)\r");
                await UntilAsync(async () => (await _client.ReadAsync(ids[0])).Contains("13580"));
                File.WriteAllLines(checkpoint, await SnapshotAsync(detached));
                Quit();
                return;
            }
            var before = File.ReadAllLines(checkpoint);
            var after = await SnapshotAsync(this);
            File.WriteAllLines(Path.Combine(Program.DataDirectory, "after.txt"), after);
            if (before[0] == after[0] || !before.Skip(1).SequenceEqual(after.Skip(1)) ||
                ids.Length != 2 || _layout.Panes?.Orientation != "horizontal")
                throw new Exception("Process identity, workspace, focus or split changed after UI exit.");
            await UntilAsync(() => Task.FromResult(ids.All(_connections.ContainsKey)));
            await _terminals[ids[0]].SendInputAsync("echo ($tfProof + 7)\r");
            await UntilAsync(async () => await _terminals[ids[0]].FindInBufferAsync("13586") > 0);
            await _terminals[ids[1]].SendInputAsync("echo (17000 + 3)\r");
            await UntilAsync(async () => await _terminals[ids[1]].FindInBufferAsync("17003") > 0);
            await RequireHostShutdownAsync(RunningProcess.Capture(await _client.ListAsync()));
            File.WriteAllText(Path.Combine(Program.DataDirectory, "passed.txt"), "Reattached both panes and evaluated expressions in the original shells.");
            Quit();

            async Task<string[]> SnapshotAsync(MainWindow window) =>
                [Environment.ProcessId.ToString(), host.ToString(), window._layout.SelectedWorkspaceId ?? "",
                 window._layout.SelectedSessionId ?? "", .. PaneLayout.SessionIds(window._layout.Panes),
                 .. RunningProcess.Capture(await _client.ListAsync()).OrderBy(p => p.Id)
                     .Select(p => $"{p.Id} {p.Pid} {p.CreatedAt:O}")];
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Program.DataDirectory, "failure.txt"), ex.ToString());
            Environment.ExitCode = 1;
            Quit();
        }
    }

    private async Task VerifyRegionSaveAsync()
    {
        string[] StoredTools() => _store.LoadTools().OrderBy(t => t.Id, StringComparer.Ordinal)
            .Select(t => JsonSerializer.Serialize(t, DesktopJsonContext.Instance.ToolProfile)).ToArray();
        var ssh = new ToolProfile
        {
            Name = "SSH fixture", Executable = "ssh", Host = "server.invalid", Port = 2222,
            User = "fixture", IdentityFile = "fake-key", ProxyJump = "jump.invalid",
            ServerAliveInterval = 45, ForwardingRules = ["L:8080:localhost:80"]
        };
        _store.SaveTool(ssh);
        _tools.Add(ssh);
        try
        {
            var before = StoredTools();
            if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                throw new Exception("Region dialog verification requires a desktop lifetime.");
            }
            RegionGuardClick(this, new Avalonia.Interactivity.RoutedEventArgs());
            var title = Localization.Strings.T("RegionGuard.Title");
            await UntilAsync(() => Task.FromResult(desktop.Windows.OfType<FormDialog>().Any(w => w.Title == title && w.IsVisible)));
            var dialog = desktop.Windows.OfType<FormDialog>().Single(w => w.Title == title);
            var save = dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.ButtonType == ButtonType.Primary);
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => Task.FromResult(!dialog.IsVisible));
            if (!StoredTools().SequenceEqual(before))
            {
                throw new Exception("Saving unchanged region settings modified the stored tool profiles.");
            }
        }
        finally
        {
            _store.DeleteTool(ssh.Id);
            _tools.RemoveAll(t => t.Id == ssh.Id);
        }
    }

    private async Task VerifyRegionBlockAsync()
    {
        // An empty allowlist always blocks before any network access.
        var tool = new ToolProfile { Name = "Claude", RegionCheckEnabled = true, AllowedRegions = [] };
        async Task<FormDialog> WaitForDialog(string key)
        {
            var title = Localization.Strings.T(key);
            FormDialog? Find() => OwnedWindows.OfType<FormDialog>().SingleOrDefault(w => w.Title == title && w.IsVisible);
            await UntilAsync(() => Task.FromResult(Find() is not null));
            return Find()!;
        }

        static void Click(FormDialog dialog, string key)
        {
            var button = dialog.GetLogicalDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, Localization.Strings.T(key)));
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }

        var first = VerifyRegionForLaunchAsync(tool, tool.Environment);
        Click(await WaitForDialog("RegionGuard.BlockedTitle"), "RegionGuard.SkipOnce");
        await first;
        var second = VerifyRegionForLaunchAsync(tool, tool.Environment);
        Click(await WaitForDialog("RegionGuard.BlockedTitle"), "RegionGuard.OpenSettings");
        var settings = await WaitForDialog("RegionGuard.Title");
        var toggle = settings.GetLogicalDescendants().OfType<AtomUI.Desktop.Controls.ToggleSwitch>()
            .First(t => t.IsChecked == false);
        toggle.IsChecked = true;
        var providers = Localization.Strings.T("RegionGuard.Providers");
        if (!settings.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.IsVisible && t.Text == providers))
        {
            throw new Exception("Enabling checks did not disclose the lookup providers.");
        }
        Click(settings, "Dialog.Cancel");
        try
        {
            await second;
            throw new Exception("Opening region settings allowed the blocked launch.");
        }
        catch (RegionLaunchCancelledException)
        {
            // Only the first launch received the explicit one-time override.
        }
    }

    private async Task RunVerificationAsync()
    {
        var checks = new List<string>();
        var output = Path.Combine(Program.DataDirectory,"verification"); Directory.CreateDirectory(output);
        var created = new List<string>();
        var hostStoppedForUpdate = false;
        try
        {
            _timer.Stop(); _gitTimer.Stop(); _settings.CloseToTray = false; _settings.ConfirmCloseRunningSessions = false;
            _settings.CloseOnExit = "graceful"; _settings.RestoreOnHostRestart = "ask";
            var project = Project!;
            _settings.DefaultShell = OperatingSystem.IsWindows() ? "powershell" : "bash"; SaveSettings();
            await _client.EnsureHostAsync();
            var settingsDialog = CreateSettingsDialog();
            if (settingsDialog.IsMinimizeCaptionButtonVisible || settingsDialog.IsMaximizeCaptionButtonVisible || !settingsDialog.IsCloseCaptionButtonVisible)
                throw new Exception("Form dialogs must show only the AtomUI close caption.");
            var settingsForms = settingsDialog.GetLogicalDescendants().OfType<Form>().ToArray();
            var dialogFields = settingsForms.SelectMany(form => form.Items.OfType<FormItem>()).Select(item => item.Content).OfType<Control>().ToArray();
            var dialogInputs = dialogFields.OfType<TextBox>().ToArray();
            if (!dialogInputs.Any(input => input is AtomUI.Desktop.Controls.LineEdit)
                || !dialogInputs.Any(input => input is AtomUI.Desktop.Controls.TextArea)
                || dialogInputs.Any(input => input.GetType() == typeof(TextBox)))
                throw new Exception($"Dialog text fields must be AtomUI LineEdit / TextArea: {string.Join(", ", dialogInputs.Select(input => input.GetType().Name))}.");
            if (!dialogFields.OfType<AtomUI.Desktop.Controls.Select>().Any()
                || dialogFields.Any(field => field.GetType() == typeof(Avalonia.Controls.ComboBox) || field.GetType() == typeof(Avalonia.Controls.CheckBox)))
                throw new Exception("Dialog choices must be AtomUI Select.");
            if (!settingsForms.Any() || settingsForms.Any(form => form.FormLayout != AtomUI.Controls.FormLayout.Vertical))
                throw new Exception("Dialog fields are not laid out by an AtomUI vertical Form.");
            var settingsTabs = settingsDialog.GetLogicalDescendants().OfType<AtomUI.Desktop.Controls.TabControl>().FirstOrDefault();
            if (settingsTabs is null || settingsTabs.Items.Count < 8 || settingsTabs.TabStripPlacement != Dock.Left)
                throw new Exception("Settings dialog must list its pages down the left side.");
            var dialogResult = settingsDialog.ShowDialog<bool>(this);
            settingsDialog.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
            await UntilAsync(() => Task.FromResult(dialogResult.IsCompleted));
            if (await dialogResult) throw new Exception("Escape did not cancel and close dialog.");
            var actionBar = settingsDialog.GetLogicalDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "DialogActionBar")
                ?? throw new Exception("Settings dialog has no pinned action bar.");
            if (!actionBar.IsVisible || Grid.GetRow(actionBar) != 1)
                throw new Exception("Settings dialog action bar is not pinned outside the scroll area.");
            var actionLabels = actionBar.GetLogicalDescendants().OfType<Button>().Select(button => button.Content?.ToString()).ToArray();
            if (!actionLabels.Contains("完成") || !actionLabels.Contains(Localization.Strings.T("Settings.ResetPage")))
                throw new Exception("Settings action bar is missing Done or Reset.");
            var shortcutBefore = new Dictionary<string, string>(_settings.Shortcuts, StringComparer.Ordinal);
            _settings.Shortcuts["terminal.new"] = "Ctrl+Alt+T"; SaveSettings(); RefreshShortcuts();
            Serilog.Log.Debug("verify: live settings dialog");
            var saveDialog = CreateSettingsDialog();
            saveDialog.Show(); await Task.Delay(350);
            Serilog.Log.Debug("verify: live settings dialog shown");
            // Live settings: changing a field applies and persists it after the debounce, with no button.
            var blinkBefore = _settings.CursorBlink;
            var blinkBoxes = saveDialog.GetLogicalDescendants()
                .OfType<AtomUI.Desktop.Controls.TabControl>()
                .SelectMany(tc => tc.Items.OfType<AtomUI.Desktop.Controls.TabItem>())
                .SelectMany(t => (t.Content as Avalonia.LogicalTree.ILogical)?.GetLogicalDescendants() ?? [])
                .OfType<AtomUI.Desktop.Controls.Form>()
                .SelectMany(f => f.Items.OfType<AtomUI.Desktop.Controls.FormItem>())
                .Select(fi => fi.Content)
                .OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .ToList();
            var blinkBox = blinkBoxes.FirstOrDefault(box => box.Content?.ToString() == Localization.Strings.T("Settings.CursorBlink"))
                ?? throw new Exception($"No cursor blink toggle in the settings dialog. toggles=[{string.Join(" | ", blinkBoxes.Select(b => b.Content?.ToString()))}]; tabs={saveDialog.GetLogicalDescendants().OfType<AtomUI.Desktop.Controls.TabControl>().Count()}");
            blinkBox.IsChecked = !blinkBefore;
            await UntilAsync(() => Task.FromResult(_store.LoadSettings().CursorBlink != blinkBefore));
            if (_store.LoadSettings().Shortcuts.GetValueOrDefault("terminal.new") != "Ctrl+Alt+T")
                throw new Exception("Live-applying the settings dialog reset fields it does not edit (shortcuts).");
            blinkBox.IsChecked = blinkBefore;
            await UntilAsync(() => Task.FromResult(_store.LoadSettings().CursorBlink == blinkBefore));
            // Low memory mode is read at start-up: toggling it persists, says it applies after reopening,
            // and leaves this window's rendering as it was.
            if (OperatingSystem.IsWindows())
            {
                var lowMemoryBox = blinkBoxes.FirstOrDefault(box => box.Content?.ToString() == Localization.Strings.T("Settings.LowMemoryRendering"))
                    ?? throw new Exception("No low memory mode toggle in the settings dialog.");
                var renderingBefore = Program.SoftwareRendering;
                var lowMemoryBefore = _settings.LowMemoryRendering;
                lowMemoryBox.IsChecked = !lowMemoryBefore;
                await UntilAsync(() => Task.FromResult(_store.LoadSettings().LowMemoryRendering != lowMemoryBefore));
                var expectedNotice = Localization.Strings.T(!lowMemoryBefore == renderingBefore ? "Settings.LowMemoryRenderingCurrent" : "Settings.LowMemoryRenderingRestart");
                await UntilAsync(() => Task.FromResult(C<Alert>("NoticeAlert").Message?.ToString() == expectedNotice));
                if (Program.SoftwareRendering != renderingBefore) throw new Exception("Toggling low memory mode changed the running window's rendering.");
                lowMemoryBox.IsChecked = lowMemoryBefore;
                await UntilAsync(() => Task.FromResult(_store.LoadSettings().LowMemoryRendering == lowMemoryBefore));
                checks.Add("Low memory mode persists from Settings, applies after reopening and leaves the running window's rendering alone");
            }
            // The search narrows the pages to the ones with a match and selects the first of them.
            var saveTabs = saveDialog.GetLogicalDescendants().OfType<AtomUI.Desktop.Controls.TabControl>().First();
            using (var settingsShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)saveDialog.Bounds.Width, (int)saveDialog.Bounds.Height)))
            { settingsShot.Render(saveDialog); settingsShot.Save(Path.Combine(output, "settings.png"), PngBitmapEncoderOptions.Default); }
            var settingsSearch = saveDialog.GetLogicalDescendants().OfType<AtomUI.Desktop.Controls.LineEdit>()
                .First(edit => edit.PlaceholderText == Localization.Strings.T("Settings.Search"));
            settingsSearch.Text = Localization.Strings.T("Settings.Proxy");
            await Task.Delay(200);
            var visiblePages = saveTabs.Items.OfType<AtomUI.Desktop.Controls.TabItem>().Where(tab => tab.IsVisible).Select(tab => tab.Header?.ToString()).ToArray();
            if (!visiblePages.Contains(Localization.Strings.T("Settings.Tab.Network")) || visiblePages.Contains(Localization.Strings.T("Settings.Tab.Terminal"))
                || (saveTabs.SelectedItem as AtomUI.Desktop.Controls.TabItem)?.IsVisible != true)
                throw new Exception($"Settings search did not narrow the pages: {string.Join(", ", visiblePages)}.");
            using (var searchShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)saveDialog.Bounds.Width, (int)saveDialog.Bounds.Height)))
            { searchShot.Render(saveDialog); searchShot.Save(Path.Combine(output, "settings-search.png"), PngBitmapEncoderOptions.Default); }
            settingsSearch.Text = "";
            await Task.Delay(100);
            if (saveTabs.Items.OfType<AtomUI.Desktop.Controls.TabItem>().Any(tab => !tab.IsVisible))
                throw new Exception("Clearing the settings search did not show every page again.");
            checks.Add($"Settings list {saveTabs.Items.Count} pages down the left side and the search narrows them to matching rows");
            saveDialog.Close();
            _settings.Shortcuts = shortcutBefore; SaveSettings(); RefreshShortcuts();
            checks.Add("Settings apply live after a debounce, persist without a Save button and preserve unedited fields");
            checks.Add("Settings dialog is an AtomUI form window and Escape closes it");
            await VerifyRegionSaveAsync();
            checks.Add("Saving unchanged region settings preserves all tool profiles including SSH fields");
            await VerifyRegionBlockAsync();
            checks.Add("Region checks disclose providers, skip only once and keep launch blocked when opening settings");
            // Without FluentTheme a stock Avalonia control has no template and renders nothing. Every templated
            // control in the window must therefore have received one from AtomUI or from the app's own themes.
            var untemplated = this.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.TemplatedControl>()
                // AtomUI's own types are themed by AtomUI or draw themselves (icons); the risk is a stock Avalonia or
                // third-party control that only FluentTheme used to template.
                .Where(control => control.Template is null && control.GetType().Namespace?.StartsWith("AtomUI", StringComparison.Ordinal) != true)
                .Select(control => control.GetType().FullName).Distinct().ToArray();
            if (untemplated.Length > 0)
                throw new Exception($"Controls without a theme template: {string.Join(", ", untemplated)}.");
            checks.Add("Every templated control has an AtomUI or app theme; no FluentTheme fallback is needed");
            if (RightAddOn is not Panel titleActions || titleActions.Children.OfType<WindowTitleBarButton>().Count() != 2
                || titleActions.Children.OfType<WindowTitleBarButton>().Any(button => button.Icon is null)
                || this.FindControl<AtomUI.Desktop.Controls.Button>("CommandPalettePill") is null)
                throw new Exception("The command pill, theme and settings actions are not properly configured in the title bar.");
            if (this.FindControl<Control>("WindowControls") is not null)
                throw new Exception("Hand-drawn caption buttons are still present; atom:Window owns them.");
            checks.Add("Title bar actions are AtomUI WindowTitleBarButtons and AtomUI owns the caption buttons");
            int SidebarWorkspaceRows() => SidebarDescendants().OfType<Avalonia.Controls.Button>()
                .Count(button => button.Content is Grid);
            bool SidebarTerminalsShown() => SidebarDescendants().OfType<Avalonia.Controls.Button>()
                .Any(button => button.Content is TextBlock);
            var a = await _client.CreateAsync(new LaunchSpec { Name = OperatingSystem.IsWindows() ? "PowerShell · UI 验证" : "Bash · UI 验证",
                ProjectId = project.Id, Executable = OperatingSystem.IsWindows() ? "pwsh.exe" : "/bin/bash",
                Arguments = OperatingSystem.IsWindows() ? ["-NoLogo"] : ["-i"], WorkingDirectory = project.Directory });
            created.Add(a.Id); _sessions = await ListWindowSessionsAsync(); await SelectSessionAsync(a);
            if(PaneLayout.SessionIds(_layout.Panes).Count() != 1) throw new Exception("A newly opened workspace must start with exactly one pane.");
            var launched = _sessions.First(session => session.Id == a.Id);
            if (launched.Launch.Environment.ContainsKey("PATH") || launched.Launch.Environment.ContainsKey("USERPROFILE"))
                throw new Exception("Inherited process environment leaked into the persisted launch spec.");
            checks.Add("Inherited environment is not persisted with the session launch spec");
            checks.Add("New workspace starts with one terminal pane");
            if (!string.Equals(ResolveWorkspaceDirectory(), project.Directory, StringComparison.OrdinalIgnoreCase))
                throw new Exception("The current workspace directory did not resolve to the selected terminal directory.");
            checks.Add("Current working directory resolves for Explorer actions");
            RenderNavigation();
            await RefreshGitStatusAsync(force: true);
            var gitLabel = C<TextBlock>("GitStatusLabel");
            if (gitLabel.Text is not { } resolvedGitLabel || string.IsNullOrWhiteSpace(resolvedGitLabel) || resolvedGitLabel is "正在读取 Git…" or "选择项目")
                throw new Exception("The bottom status bar did not resolve Git state for the selected project.");
            checks.Add("Bottom status bar resolves active terminal Git state");
            if (C<TextBlock>("StatusText").TextTrimming != TextTrimming.CharacterEllipsis)
                throw new Exception("The bottom workspace status does not trim long paths.");
            checks.Add("Bottom workspace status trims long paths and retains its tooltip");
            var projectFilter = C<TextBox>("ProjectFilter");
            projectFilter.Text = "__no_matching_project_fixture__";
            RenderNavigation();
            if (!C<StackPanel>("ProjectEmptyState").IsVisible || !C<Control>("ClearProjectFilterButton").IsVisible)
                throw new Exception("An empty project filter does not show its empty state and clear action.");
            projectFilter.Text = "";
            RenderNavigation();
            if (C<StackPanel>("ProjectEmptyState").IsVisible) throw new Exception("The project filter empty state did not clear with the filter.");
            checks.Add("Project filtering shows a recoverable empty state");
            var expandedProjectRows = NavRows().Count;
            ToggleProjectCollapsed(project.Id);
            var collapsedProjectRows = NavRows().Count;
            if (collapsedProjectRows >= expandedProjectRows) throw new Exception("Collapsing a project did not hide its session entries.");
            ToggleProjectCollapsed(project.Id);
            checks.Add("Project sidebar rows collapse and expand independently");
            ToggleSidebar();
            if (C<Border>("SidebarPane").IsVisible || C<Grid>("BodyGrid").ColumnDefinitions[0].Width.Value != 0)
                throw new Exception("The sidebar toggle did not collapse the left dock.");
            ToggleSidebar();
            if (!C<Border>("SidebarPane").IsVisible || C<Grid>("BodyGrid").ColumnDefinitions[0].Width.Value != 248)
                throw new Exception("The sidebar toggle did not restore the left dock.");
            UseSidebarWidth(312);
            if (C<Grid>("BodyGrid").ColumnDefinitions[0].Width.Value != 312
                || Math.Abs(_store.LoadSettings().SidebarWidth - 312) > 0.01)
                throw new Exception("A dragged sidebar width was not applied or persisted.");
            UseSidebarWidth(480);
            if (C<Grid>("BodyGrid").ColumnDefinitions[0].Width.Value != 480)
                throw new Exception("Sidebar width did not clamp to the supported maximum.");
            UseSidebarWidth(248);
            var headerIcons = C<Grid>("SidebarHeader").GetVisualDescendants().OfType<Button>().ToArray();
            if (headerIcons.Length != 2 || headerIcons.Any(button => button.Icon is null || button.ButtonType != ButtonType.Text))
                throw new Exception("Sidebar header should keep exactly the filter and add-folder icon buttons.");
            checks.Add("Sidebar filter and add-folder actions are AtomUI icon buttons");
            var searchButton = headerIcons.First(button => (ToolTip.GetTip(button)?.ToString() ?? "").Contains("筛选"));
            searchButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            var filterEdit = C<TextBox>("ProjectFilter");
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            var filterWait = System.Diagnostics.Stopwatch.StartNew();
            while ((filterEdit.Bounds.Width < 80 || !filterEdit.IsFocused) && filterWait.ElapsedMilliseconds < 3000)
                await Task.Delay(40);
            if (!filterEdit.IsVisible || C<Grid>("SidebarHeader").IsVisible || filterEdit.Bounds.Width < 80 || !filterEdit.IsFocused)
                throw new Exception($"The filter field did not take over the sidebar header row: visible={filterEdit.IsVisible}, header={C<Grid>("SidebarHeader").IsVisible}, width={filterEdit.Bounds.Width}, focused={filterEdit.IsFocused}, active={IsActive}, owner={FocusManager?.GetFocusedElement()?.GetType().Name}.");
            using(var searchBitmap = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width,(int)Bounds.Height)))
            { searchBitmap.Render(this); searchBitmap.Save(Path.Combine(output,"sidebar-search.png"), PngBitmapEncoderOptions.Default); }
            ToggleProjectFilter();
            if (filterEdit.IsVisible || !C<Grid>("SidebarHeader").IsVisible)
                throw new Exception("Closing the filter field did not restore the sidebar header.");
            if (!ShortcutMatches("sidebar.toggle", Key.B, KeyModifiers.Control)
                || !ShortcutMatches("project.add", Key.O, KeyModifiers.Control)
                || !ShortcutMatches("project.filter", Key.F, KeyModifiers.Control | KeyModifiers.Shift)
                || !ShortcutMatches("terminal.search", Key.F, KeyModifiers.Control)
                || !ShortcutMatches("terminal.ai-command", Key.K, KeyModifiers.Control)
                || !ShortcutMatches("inspector.toggle", Key.I, KeyModifiers.Control | KeyModifiers.Shift))
                throw new Exception("Sidebar, add-folder, filter and inspector commands are not reachable by their default shortcuts.");
            await ExecuteShortcutAsync("inspector.toggle");
            if (!C<Border>("Inspector").IsVisible) throw new Exception("The inspector shortcut did not open the details panel.");
            await Task.Delay(150);
            if (!C<Border>("Inspector").GetVisualDescendants().OfType<Button>().Any(button => button.Icon is not null && (ToolTip.GetTip(button)?.ToString() ?? "").Contains("关闭")))
                throw new Exception("The inspector lost its close icon button.");
            await ExecuteShortcutAsync("inspector.toggle");
            if (C<Border>("Inspector").IsVisible) throw new Exception("The inspector shortcut did not close the details panel.");
            var toggleButton = C<Button>("SidebarToggleButton");
            if (toggleButton.Icon is null || toggleButton.Bounds.Height > 28)
                throw new Exception($"The status bar sidebar toggle is not a compact icon button: {toggleButton.Bounds}.");
            checks.Add("Sidebar collapses from the status bar icon and the filter field opens on demand");
            if (this.FindControl<StackPanel>("SessionTabs") is not null) throw new Exception("The workspace tab strip is still present.");
            var workspaceTitleEditor = C<TextBox>("WorkspaceTitleEdit");
            if (workspaceTitleEditor.Text != WorkspaceLayout.Current(_layout)?.Name)
                throw new Exception("The title bar does not show the active workspace name.");
            if (C<TextBlock>("ProjectTitle").Text != project.Name || ToolTip.GetTip(C<TextBlock>("ProjectTitle")) as string != project.Directory)
                throw new Exception($"The title bar does not show the project name with its folder as tooltip. expected={project.Name}; actual={C<TextBlock>("ProjectTitle").Text}; directory={project.Directory}; title={Title}");
            checks.Add("Title bar shows the project name (folder on hover) and workspace, and the duplicate workspace tab strip is gone");
            if (!ShortcutMatches("session.rename", Key.F2, KeyModifiers.None)
                || !ShortcutMatches("workspace.rename", Key.F2, KeyModifiers.Shift))
                throw new Exception("F2 / Shift+F2 are not bound to terminal and workspace rename.");
            BeginWorkspaceTitleEdit();
            if (!C<TextBox>("WorkspaceTitleEdit").IsFocused)
                throw new Exception("Workspace title editing did not open.");
            CancelWorkspaceTitleEdit();
            var defaultShortcuts = new Dictionary<string, string>(_settings.Shortcuts, StringComparer.Ordinal);
            _settings.Shortcuts["terminal.new"] = "Ctrl+Alt+T"; SaveSettings(); RefreshShortcuts();
            if (!ShortcutMatches("terminal.new", Key.T, KeyModifiers.Control | KeyModifiers.Alt)
                || ShortcutMatches("terminal.new", Key.T, KeyModifiers.Control | KeyModifiers.Shift))
                throw new Exception("A custom shortcut did not replace the default gesture.");
            _settings.Shortcuts = defaultShortcuts; RefreshShortcuts();
            if (!ShortcutMatches("terminal.new", Key.T, KeyModifiers.Control | KeyModifiers.Shift))
                throw new Exception("Restoring defaults did not restore the built-in gesture.");
            var wtDefaults = ShortcutMap.Resolve(null);
            var ctrlAlt = KeyModifiers.Control | KeyModifiers.Alt;
            var ctrlShift = KeyModifiers.Control | KeyModifiers.Shift;
            if (ShortcutMap.ActionFor(wtDefaults, Key.D9, ctrlAlt) != "workspace.last"
                || ShortcutMap.ActionFor(wtDefaults, Key.NumPad9, ctrlAlt) != "workspace.last"
                || ShortcutMap.ActionFor(wtDefaults, Key.Space, ctrlShift) != "terminal.pick-tool"
                || ShortcutMap.ActionFor(wtDefaults, Key.Add, KeyModifiers.Control) != "terminal.zoom-in"
                || ShortcutMap.ActionFor(wtDefaults, Key.Subtract, KeyModifiers.Control) != "terminal.zoom-out"
                || ShortcutMap.ActionFor(wtDefaults, Key.NumPad0, KeyModifiers.Control) != "terminal.zoom-reset"
                || ShortcutMap.ActionFor(wtDefaults, Key.C, KeyModifiers.Control) is not { } ctrlC || !ShortcutMap.IsTerminalOwned(ctrlC)
                || ShortcutMap.ActionFor(wtDefaults, Key.D3, ctrlAlt) != "workspace.go-3"
                || ShortcutMap.ActionFor(wtDefaults, Key.NumPad3, ctrlAlt) != "workspace.go-3"
                || ShortcutMap.ActionFor(wtDefaults, Key.Enter, KeyModifiers.Alt) != "window.fullscreen"
                || ShortcutMap.ActionFor(wtDefaults, Key.Insert, KeyModifiers.Shift) != "terminal.paste"
                || ShortcutMap.ActionFor(wtDefaults, Key.Enter, KeyModifiers.None) is not null
                || ShortcutMap.ActionFor(wtDefaults, Key.Enter, KeyModifiers.None, ShortcutScope.ExitedPane) != "pane.exited-restart"
                || ShortcutMap.ActionFor(wtDefaults, Key.Space, KeyModifiers.Control) is not null
                || !ShortcutMap.ExtraPaletteCommands.Any(c => c.Id == "pane.resize-up")
                || ShortcutMap.ExtraPaletteCommands.Any(c => c.Id == "palette.open"))
                throw new InvalidOperationException("Windows Terminal gesture and palette regression");
            var wtOverrides = ShortcutMap.Resolve(new Dictionary<string,string>
                { ["terminal.new"] = "Ctrl+Alt+9", ["terminal.zoom-in"] = "F8", ["workspace.next"] = "Ctrl+Subtract" });
            if (ShortcutMap.ActionFor(wtOverrides, Key.D9, ctrlAlt) != "terminal.new"
                || ShortcutMap.ActionFor(wtOverrides, Key.Add, KeyModifiers.Control) is not null
                || ShortcutMap.ActionFor(wtOverrides, Key.Subtract, KeyModifiers.Control) != "workspace.next")
                throw new InvalidOperationException("Custom shortcut precedence regression");
            if (!ShortcutMap.TryParse("ctrl+alt+t", out var parsedKey, out var parsedModifiers)
                || parsedKey != Key.T || parsedModifiers != (KeyModifiers.Control | KeyModifiers.Alt)
                || ShortcutMap.Format("ctrl+alt+t") != "Ctrl+Alt+T"
                || ShortcutMap.TryParse("Ctrl+", out _, out _)
                || ShortcutMap.Compact(new Dictionary<string, string> { ["terminal.new"] = "Ctrl+Shift+T", ["workspace.new"] = "F9" }).Count != 1
                || ShortcutMap.Commands.Any(command => !ShortcutMap.TryParseChords(command.DefaultGesture, out var chords) || !chords.SequenceEqual(command.DefaultChords)))
                throw new Exception("Shortcut gestures do not parse, normalize or compact as expected.");
            checks.Add("Shortcut gestures parse, normalize and store only real overrides");
            if (NormalizeVersion("0.1.0-preview.2+abc") != "0.1.0-preview.2"
                || NormalizeVersion(" ") is not null
                || !NeedsHostVersionNotice("0.1.0-preview.1", "0.1.0-preview.2", null)
                || NeedsHostVersionNotice("0.1.0-preview.2", "0.1.0-preview.2", null)
                || NeedsHostVersionNotice("0.1.0-preview.1", "0.1.0-preview.2", "0.1.0-preview.1"))
                throw new Exception("Host version notices are not normalized or deduplicated correctly.");
            if (UpdateService.Repository != "AtomUICommunity/TermFold"
                || AppVersion.Compare("0.1.0-preview.2", "0.1.0-preview.1") <= 0
                || AppVersion.Compare("0.1.0-preview.2", "0.1.0-preview.2") != 0)
                throw new Exception("Update channel repository or version ordering is wrong.");
            checks.Add("Updater targets the current repository and orders preview versions");
            // The project was renamed (termfold -> TermFold) and later moved to AtomUICommunity while
            // manifests were already published, so every historical owner/repository slug validates.
            var assetVersion = "0.1.0-preview.99";
            var assetRuntime = UpdateService.RuntimeName();
            var assetName = $"TermFold-{assetVersion}-{assetRuntime}.zip";
            UpdateAsset AssetFrom(string repository) => new()
            {
                Runtime = assetRuntime, FileName = assetName, Size = 1024, Sha256 = new string('a', 64),
                Url = $"https://github.com/{repository}/releases/download/v{assetVersion}/{assetName}"
            };
            UpdateService.ValidateAsset(AssetFrom("AtomUICommunity/TermFold"), assetVersion);
            UpdateService.ValidateAsset(AssetFrom("Barryyue/TermFold"), assetVersion);
            UpdateService.ValidateAsset(AssetFrom("barryyue/termfold"), assetVersion);
            var foreignRejected = false;
            try { UpdateService.ValidateAsset(AssetFrom("someone/else"), assetVersion); }
            catch (UpdateException) { foreignRejected = true; }
            if (!foreignRejected) throw new Exception("A manifest from another repository was accepted.");
            checks.Add("Update manifests validate under every repository name the project has used");
            using (var signer = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256))
            {
                var pubPem = signer.ExportSubjectPublicKeyInfoPem();
                var signedManifest = new ChannelManifest
                {
                    SchemaVersion = 1, Channel = "preview", Version = "0.1.0-preview.8",
                    Assets = [new UpdateAsset { Runtime = "win-x64", FileName = "TermFold-0.1.0-preview.8-win-x64.zip", Sha256 = new string('a', 64), Size = 1234 }]
                };
                signedManifest.Signature = Convert.ToBase64String(signer.SignData(UpdateService.CanonicalManifestPayload(signedManifest), System.Security.Cryptography.HashAlgorithmName.SHA256));
                UpdateService.VerifyChannelSignature(signedManifest, pubPem);
                signedManifest.Assets[0].Sha256 = new string('b', 64);
                var rejected = false;
                try { UpdateService.VerifyChannelSignature(signedManifest, pubPem); }
                catch (UpdateException) { rejected = true; }
                if (!rejected) throw new Exception("Tampered update manifest passed signature verification.");
            }
            checks.Add("Channel manifest ECDSA signature verification accepts valid payloads and rejects tampered hashes");
            // ---- update flow: status bar entry, non-modal download window, deferred install ----
            var payloadDirectory = Path.Combine(Program.DataDirectory, "Updates", "simulated");
            Directory.CreateDirectory(payloadDirectory);
            var payloadPath = Path.Combine(payloadDirectory, "TermFold-9.9.9-win-x64.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(payloadPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("TermFold.exe");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("simulated payload");
            }
            var payloadSize = new FileInfo(payloadPath).Length;
            SimulateUpdate("9.9.9", payloadSize, payloadPath);
            var updateChip = C<Button>("UpdateChip");
            if (!updateChip.IsVisible || (updateChip.Content?.ToString() ?? "").Contains("9.9.9") != true)
                throw new Exception($"The status bar did not surface a ready update. visible={updateChip.IsVisible}; text={updateChip.Content}");
            checks.Add("Status bar surfaces a downloaded, verified update");
            await Task.Delay(200);
            using (var chipShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
            { chipShot.Render(this); chipShot.Save(Path.Combine(output, "update-chip.png"), PngBitmapEncoderOptions.Default); }
            SimulateUpdate("9.9.9", payloadSize, payloadPath, UpdateStage.Downloading);
            if ((updateChip.Content?.ToString() ?? "").Contains('%') != true)
                throw new Exception($"The status bar did not show download progress. text={updateChip.Content}");
            updateChip.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(250);
            if (DownloadWindowForTest is not { IsVisible: true } downloadWindow || downloadWindow.IsModal)
                throw new Exception("Clicking the update entry did not open a non-modal download window.");
            using (var shot = new RenderTargetBitmap(new Avalonia.PixelSize((int)downloadWindow.Bounds.Width, (int)downloadWindow.Bounds.Height)))
            { shot.Render(downloadWindow); shot.Save(Path.Combine(output, "update-download.png"), PngBitmapEncoderOptions.Default); }
            SimulateUpdate("9.9.9", payloadSize, payloadPath);
            DownloadCompleted();
            var installNow = downloadWindow.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content?.ToString() == Localization.Strings.T("Updates.InstallBtn"));
            for (var i = 0; i < 100 && !installNow.IsEnabled; i++) await Task.Delay(50);
            await Task.Delay(200);
            if (DownloadWindowForTest != downloadWindow || !downloadWindow.IsVisible ||
                !installNow.IsEffectivelyVisible || !installNow.IsEnabled ||
                downloadWindow.Title != Localization.Strings.T("Updates.InstallConfirmTitle"))
                throw new Exception("Verified download did not become installable in the original progress window.");
            using (var shot = new RenderTargetBitmap(new Avalonia.PixelSize((int)downloadWindow.Bounds.Width, (int)downloadWindow.Bounds.Height)))
            { shot.Render(downloadWindow); shot.Save(Path.Combine(output, "update-ready.png"), PngBitmapEncoderOptions.Default); }
            checks.Add("Verified download offers Install Now in the same progress window");
            downloadWindow.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Content?.ToString() == Localization.Strings.T("Updates.Later"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (downloadWindow.IsVisible || !updateChip.IsVisible || _updates.Stage != UpdateStage.Ready)
                throw new Exception("Deferring the verified download lost the status bar action.");
            SimulateUpdate("9.9.9", payloadSize, payloadPath, UpdateStage.Downloading);
            ShowDownloadWindow();
            downloadWindow.Hide();
            SimulateUpdate("9.9.9", payloadSize, payloadPath);
            DownloadCompleted();
            await Task.Delay(100);
            if (downloadWindow.IsVisible || !updateChip.IsVisible || !C<Button>("NoticeActionButton").IsVisible)
                throw new Exception("A hidden download must stay hidden and offer installation in the main window.");
            checks.Add("Install Later and background downloads retain the status bar action without reopening the window");
            var reviews = 0;
            downloadWindow.ReviewRequested += () => reviews++;
            ShowDownloadWindow();
            for (var i = 0; i < 100 && !installNow.IsEnabled; i++) await Task.Delay(50);
            if (reviews != 1 || !installNow.IsEnabled || !downloadWindow.IsVisible)
                throw new Exception("Reopening the window did not refresh running tasks before installation.");
            downloadWindow.Hide();
            checks.Add("Reopening a verified download checks running tasks again");
            var prepared = await PrepareInstallAsync(dryRun: true);
            if (prepared.Plan.Kind != "zip" || prepared.Plan.Version != "9.9.9"
                || !string.Equals(prepared.Plan.InstallDirectory, Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                || prepared.Plan.PayloadPath != payloadPath || File.Exists(prepared.PlanFile) || File.Exists(prepared.RunnerPath))
                throw new Exception($"The install plan is wrong: kind={prepared.Plan.Kind}; install={prepared.Plan.InstallDirectory}; payload={prepared.Plan.PayloadPath}");
            checks.Add("Install plan hands the updater the verified payload and this installation directory");
            _updates.State.Save();
            var reloadedUpdate = UpdateState.Load();
            if (!reloadedUpdate.HasVerifiedPayload(AppVersion.Current) || reloadedUpdate.Version != "9.9.9" || reloadedUpdate.Kind != "zip")
                throw new Exception("A downloaded update did not survive a restart of the app.");
            checks.Add("A deferred update stays downloaded and installable after a restart");
            _updates.Skip();
            UpdateUpdateChip();
            if (updateChip.IsVisible || UpdateState.Load().SkippedVersion != "9.9.9")
                throw new Exception("Skipping a version did not hide the entry and persist the decision.");
            checks.Add("Skipping a version hides the entry and persists the decision");
            // The updater itself: extract → swap over a fixture installation, and roll back when the
            // new build cannot start.
            var fixture = Path.Combine(output, "update-fixture");
            var fixtureInstall = Path.Combine(fixture, "install");
            Directory.CreateDirectory(fixtureInstall);
            File.WriteAllText(Path.Combine(fixtureInstall, "TermFold.exe"), "old-build");
            File.WriteAllText(Path.Combine(fixtureInstall, "uninstall.exe"), "uninstaller");
            string BuildZip(string name, string build)
            {
                var zipPath = Path.Combine(fixture, name);
                using var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create);
                void Add(string entryName, string content)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(entryName).Open());
                    writer.Write(content);
                }
                Add("TermFold.exe", build);
                Add("host/TermFold.SessionHost.exe", "new-host");
                return zipPath;
            }
            var firstZip = BuildZip("v2.zip", "v2-build");
            var firstPlan = new UpdateInstallPlan
            {
                Version = "9.9.9", Kind = "zip", InstallDirectory = fixtureInstall, PayloadPath = firstZip,
                StagingDirectory = Path.Combine(fixture, "staging"), BackupDirectory = Path.Combine(fixture, "backup"),
                ExecutableName = "TermFold.exe", ParentProcessId = 0, Relaunch = false
            };
            if (!await UpdateRunner.ApplyAsync(firstPlan, null))
                throw new Exception("The updater did not apply a verified zip payload.");
            if (File.ReadAllText(Path.Combine(fixtureInstall, "TermFold.exe")) != "v2-build"
                || !File.Exists(Path.Combine(fixtureInstall, "host", "TermFold.SessionHost.exe"))
                || !File.Exists(Path.Combine(fixtureInstall, "uninstall.exe")))
                throw new Exception("The updater did not replace the installation or preserve the uninstaller.");
            checks.Add("Updater extracts the payload, swaps it in and keeps the uninstaller");
            var secondZip = BuildZip("v3.zip", "v3-build");
            var failingPlan = new UpdateInstallPlan
            {
                Version = "9.9.10", Kind = "zip", InstallDirectory = fixtureInstall, PayloadPath = secondZip,
                StagingDirectory = Path.Combine(fixture, "staging"), BackupDirectory = Path.Combine(fixture, "backup"),
                ExecutableName = "Missing.exe", ParentProcessId = 0, Relaunch = true
            };
            if (await UpdateRunner.ApplyAsync(failingPlan, null))
                throw new Exception("The updater reported success although the new build could not start.");
            if (File.ReadAllText(Path.Combine(fixtureInstall, "TermFold.exe")) != "v2-build")
                throw new Exception("The updater did not roll back to the previous installation.");
            checks.Add("Updater rolls back when the new build cannot start");
            checks.Add("Stale host version notices are normalized and shown only once per host version");
            checks.Add("F2 renames the terminal, Shift+F2 renames the workspace and shortcuts can be rebound");
            await UntilAsync(() => Task.FromResult(_terminals.ContainsKey(a.Id)));
            var outputCommand = OperatingSystem.IsWindows() ? "Write-Output" : "printf";
            await _terminals[a.Id].SendInputAsync(OperatingSystem.IsWindows()
                ? "Write-Output ('WB_UI_NATIVE_' + 'OK_你好')\r"
                : "printf '%s%s\\n' 'WB_UI_NATIVE_' 'OK_你好'\r");
            await UntilAsync(async () => await _terminals[a.Id].FindInBufferAsync("WB_UI_NATIVE_OK_你好") > 0 && await _terminals[a.Id].FindInBufferAsync(outputCommand) > 0);
            checks.Add($"Native terminal rendered interactive {(OperatingSystem.IsWindows() ? "PowerShell" : "Bash")} output including Chinese");
            // File links: a declared OSC 8 one survives ConPTY, and plain "path:line" text resolves against the
            // session's folder. Only the lookup runs here; following a link would open another program.
            {
                var folder = Path.Combine(Program.DataDirectory, "link check");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "报告.md");
                await File.WriteAllTextAsync(file, "x");
                var linkUri = TerminalLinks.ToUri(file);
                var plain = _sessions.First(s => s.Id == a.Id).WorkingDirectory;
                var plainName = "tf-link-" + Guid.NewGuid().ToString("N")[..8] + ".cs";
                await File.WriteAllTextAsync(Path.Combine(plain, plainName), "x");
                try
                {
                    // Not Write-Output: under NO_COLOR PowerShell strips the escape sequences from it.
                    await _terminals[a.Id].SendInputAsync(OperatingSystem.IsWindows()
                        ? $"$e=[char]27; [Console]::WriteLine($e + ']8;;{linkUri}' + $e + '\\WB_' + 'DECLARED' + $e + ']8;;' + $e + '\\ (./{plainName.Replace(".cs", "")}' + '.cs:12)')\r"
                        : $"printf '\\033]8;;%s\\033\\\\%s%s\\033]8;;\\033\\\\ (./%s%s)\\n' '{linkUri}' WB_ DECLARED '{plainName.Replace(".cs", "")}' '.cs:12'\r");
                    await UntilAsync(async () => await _terminals[a.Id].FindInBufferAsync("WB_DECLARED") > 0);
                    var view = _terminals[a.Id].GetVisualDescendants().OfType<Iciclecreek.Terminal.TerminalView>().First();
                    var buffer = _terminals[a.Id].Terminal.Buffer;
                    // The reader thread may still be drawing the line, or scrolling it, while it is looked up.
                    int row = -1, lookups = 0; var text = ""; var declared = view.FindUrlAtColumn(-1, 0);
                    try
                    {
                        await UntilAsync(() =>
                        {
                            lookups++;
                            row = Enumerable.Range(0, buffer.Length).FirstOrDefault(i => buffer.GetLine(i)?.TranslateToString(true).Contains("WB_DECLARED (./") == true, -1);
                            if (row < 0) return Task.FromResult(false);
                            text = buffer.GetLine(row)!.TranslateToString(true);
                            declared = view.FindUrlAtColumn(row, text.IndexOf("WB_DECLARED", StringComparison.Ordinal) + 3);
                            return Task.FromResult(declared is not null);
                        }, 10);
                    }
                    catch (TimeoutException) { throw new Exception($"No declared link in the buffer: row={row}/{buffer.Length} text='{text}' links={(row < 0 ? null : buffer.GetLine(row)?.HasLinks)}"); }
                    Serilog.Log.Information("Link check: declared link found after {Lookups} lookups", lookups);
                    var path = view.FindUrlAtColumn(row, text.IndexOf("(./", StringComparison.Ordinal) + 6);
                    if (declared is not { FromSequence: true } || TerminalLinks.Classify(declared.Url, out var opened) != LinkAction.OpenFile || opened != file)
                        throw new Exception($"Declared file link did not resolve: {declared?.Url}");
                    if (path is null || path.FromSequence || TerminalLinks.Classify(path.Url, out var found) != LinkAction.OpenFile || Path.GetFileName(found) != plainName)
                        throw new Exception($"Plain path did not become a link: '{text}' -> {path?.Url}");
                    if (view.FindUrlAtColumn(row, text.IndexOf(" (./", StringComparison.Ordinal)) is not null)
                        throw new Exception("The blank next to a path counts as part of the link.");
                }
                finally { File.Delete(Path.Combine(plain, plainName)); }
            }
            checks.Add("Declared file links and plain file paths in terminal output resolve to the right file");
            // A program that turns on Kitty keys and ends without turning them off (an agent killed mid-run)
            // must not leave the shell receiving keys it cannot read: the next prompt clears them.
            await _terminals[a.Id].SendInputAsync(OperatingSystem.IsWindows()
                ? "[Console]::Write([char]27 + '[>5u'); Write-Output ('KITTY_' + 'LEFT_ON')\r"
                : "printf '\\033[>5u%s%s\\n' 'KITTY_' 'LEFT_ON'\r");
            await UntilAsync(async () => await _terminals[a.Id].FindInBufferAsync("KITTY_LEFT_ON") > 0);
            try { await UntilAsync(() => Task.FromResult(!_terminals[a.Id].Terminal.KittyKeyboardActive)); }
            catch (TimeoutException) { throw new Exception($"Kitty keys still on after the prompt: active={_terminals[a.Id].Terminal.KittyKeyboardActive} shell={_terminals[a.Id].Terminal.ShellState}"); }
            checks.Add("Keyboard encodings a program left on (Kitty keys) are cleared when the shell prompt returns");

            // TF-P0-4 automated checks: Ctrl+Space is not intercepted by ShortcutMap, and LineEdit accepts CJK + fullwidth + emoji.
            if (ShortcutMap.Commands.Any(cmd => cmd.DefaultChords.Contains(new KeyChord(Key.Space, KeyModifiers.Control))))
                throw new Exception("Ctrl+Space must not be bound by ShortcutMap so IME/terminal receives it.");
            var imeProbe = C<TextBox>("ProjectFilter");
            var savedFilter = imeProbe.Text;
            imeProbe.Text = "中文输入法，全角标点！🚀";
            if (imeProbe.Text != "中文输入法，全角标点！🚀")
                throw new Exception("LineEdit corrupted CJK/fullwidth/emoji text.");
            imeProbe.Text = savedFilter;
            checks.Add("IME guard: Ctrl+Space stays free and LineEdit preserves CJK, fullwidth punctuation and emoji");
            Localization.Strings.SetLanguage("zh-TW");
            if (!Application.Current!.Resources.TryGetResource("L10n.Sidebar.Projects", null, out var twVal) || twVal?.ToString() != "專案")
                throw new Exception("Traditional Chinese localization did not update resource dictionary.");
            Localization.Strings.SetLanguage("en-US");
            if (!Application.Current!.Resources.TryGetResource("L10n.Sidebar.Projects", null, out var enVal) || enVal?.ToString() != "PROJECTS")
                throw new Exception("English localization did not update resource dictionary.");
            Localization.Strings.SetLanguage("zh-CN");
            if (!Application.Current!.Resources.TryGetResource("L10n.Sidebar.Projects", null, out var cnVal) || cnVal?.ToString() != "项目")
                throw new Exception("Simplified Chinese localization did not restore resource dictionary.");
            checks.Add("Three-language localization (zh-CN, zh-TW, en-US) switches live resources cleanly");
            var savedSize = ClientSize;
            var savedMax = (MaxWidth, MaxHeight, MinHeight);
            var projectLabel = C<AtomUI.Desktop.Controls.TextBlock>("ProjectTitle");
            var originalTitle = projectLabel.Text;
            try
            {
                projectLabel.Text = "产品研发中心 · 长路径工作区 · 终端多窗口项目";
                foreach (var width in new[] { 720, 1440 })
                {
                    var height = width == 720 ? 480 : 900;
                    // Windows adds non-client height to the minimum. Constrain the actual client area here.
                    MinHeight = 0;
                    MaxWidth = width;
                    MaxHeight = height;
                    Width = width;
                    Height = height;
                    foreach (var language in new[] { "en-US", "zh-TW", "zh-CN" })
                    {
                        Localization.Strings.SetLanguage(language);
                        await Task.Delay(180);
                        File.AppendAllText(Path.Combine(output, "sizes.txt"),
                            $"{width} {language} target={width}x{height} actual={Width}x{Height} min={MinWidth}x{MinHeight} client={ClientSize} bounds={Bounds.Size} scale={RenderScaling} desired={DesiredSize} state={WindowState}\n");
                        var palette = C<AtomUI.Desktop.Controls.Button>("CommandPalettePill");
                        if (palette.Bounds.Width < 24 || C<Grid>("PaletteHintPanel").IsVisible != (Bounds.Width >= 1050))
                            throw new Exception($"Palette inaccessible at {Bounds.Size} in {language}.");
                        var bar = palette.GetVisualAncestors().OfType<AtomUI.Desktop.Controls.WindowTitleBar>().First();
                        var center = palette.TranslatePoint(new Point(palette.Bounds.Width / 2, palette.Bounds.Height / 2), bar);
                        if (center is null || bar.InputHitTest(center.Value) is not Visual hit ||
                            (!ReferenceEquals(hit, palette) && !hit.GetVisualAncestors().Contains(palette)))
                            throw new Exception($"Palette hit test failed at {Bounds.Size} in {language}.");
                        using var frame = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height));
                        frame.Render(this);
                        frame.Save(Path.Combine(output, $"layout-{language}-{(int)Bounds.Width}x{(int)Bounds.Height}.png"), PngBitmapEncoderOptions.Default);
                    }
                }
            }
            finally
            {
                projectLabel.Text = originalTitle;
                (MaxWidth, MaxHeight, MinHeight) = savedMax;
                Width = savedSize.Width;
                Height = savedSize.Height;
                Localization.Strings.SetLanguage("zh-CN");
                await Task.Delay(250);
            }
            checks.Add("Command palette adapts to narrow and wide windows in three languages");
            // Centered CommandPalettePill is pointer-hittable and opens Command Palette.
            var paletteButton = C<AtomUI.Desktop.Controls.Button>("CommandPalettePill");
            var pillOrigin = paletteButton.TranslatePoint(new Point(paletteButton.Bounds.Width / 2, paletteButton.Bounds.Height / 2), this);
            if (pillOrigin is null || Math.Abs(pillOrigin.Value.X - Bounds.Width / 2) > 100)
                throw new Exception($"CommandPalettePill is not centered in the title bar (center X={pillOrigin?.X:F1}, window center={Bounds.Width / 2:F1}).");
            var titleBarHost = paletteButton.GetVisualAncestors().OfType<AtomUI.Desktop.Controls.WindowTitleBar>().FirstOrDefault()
                ?? throw new Exception("CommandPalettePill is not mounted inside WindowTitleBar.");
            var pillInTitleBar = paletteButton.TranslatePoint(new Point(paletteButton.Bounds.Width / 2, paletteButton.Bounds.Height / 2), titleBarHost)!.Value;
            var pillHit = titleBarHost.InputHitTest(pillInTitleBar) as Visual;
            if (pillHit is null || (!ReferenceEquals(pillHit, paletteButton) && !pillHit.GetVisualAncestors().Contains(paletteButton)))
                throw new Exception($"CommandPalettePill is blocked from pointer clicks (hit={pillHit?.GetType().Name ?? "null"}, pt={pillInTitleBar}).");
            paletteButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await Task.Delay(350);
            var paletteWin = (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
                .Windows.OfType<FormDialog>().FirstOrDefault(w => w.Title == Localization.Strings.T("Palette.Title"));
            if (paletteWin is null)
                throw new Exception("Top-right search button did not open Command Palette.");
            paletteWin.Close(false);
            checks.Add("Top-right search button opens Command Palette without IFormItemAware errors");
            _settings.TerminalBackground = "#123456"; _settings.TerminalBackgroundOpacity = 50; await ApplyThemeAsync();
            // The terminal colour now lands on the pane tint (the terminal itself stays clear), so the gap
            // around the terminal and the pane header get the exact same colour instead of a clear hole.
            if (Application.Current!.Resources["SurfaceTerminal"] is not SolidColorBrush tintedPane
                || tintedPane.Color.A is < 126 or > 129
                || tintedPane.Color.R != 0x12 || tintedPane.Color.G != 0x34 || tintedPane.Color.B != 0x56)
                throw new Exception("Terminal background color/opacity was not applied to the pane tint.");
            if (_terminals[a.Id].Background is not ISolidColorBrush { Color.A: 0 })
                throw new Exception($"While translucent the terminal must stay clear so the pane tint is the only layer (alpha {(_terminals[a.Id].Background as ISolidColorBrush)?.Color.A}).");
            // One opacity for the whole window: a single translucent rectangle in the middle of an opaque
            // window was the reported bug, so every chrome palette brush has to carry the same alpha.
            // Chrome keeps a little more body than the terminal (0.5 -> 0.5875), so the window has hierarchy
            // instead of one flat haze, while both stay translucent.
            foreach (var key in new[] { "SurfaceLayout", "SurfaceContainer", "SurfaceElevated" })
                if (ResourceAlpha(key) is < 148 or > 152)
                    throw new Exception($"Chrome brush {key} ignored the window opacity (alpha {ResourceAlpha(key)}).");
            if (ResourceAlpha("SurfaceContainer") <= 129)
                throw new Exception("The chrome is not allowed to be as transparent as the terminal area.");
            // The pane frame carries the terminal tint: without it the gap around the terminal and the pane
            // header sit on the bare desktop and their text becomes unreadable.
            if (ResourceAlpha("SurfaceTerminal") is < 126 or > 129)
                throw new Exception($"The pane frame lost its tint, the area around the terminal would be fully clear (alpha {ResourceAlpha("SurfaceTerminal")}).");
            if (_terminals[a.Id].Background is not ISolidColorBrush { Color.A: 0 })
                throw new Exception("The terminal control must paint a clear background so the pane tint stays the only layer.");
            if (WindowAlpha() != 0)
                throw new Exception($"A translucent window did not switch its window background to transparent (alpha {WindowAlpha()}).");
            if (ActualTransparencyLevel == WindowTransparencyLevel.None)
                throw new Exception("The window admitted no transparency level, so no backdrop can be drawn.");

            _settings.TerminalBackground = "theme"; _settings.TerminalBackgroundOpacity = 0; await ApplyThemeAsync();
            if (Application.Current!.Resources["SurfaceTerminal"] is not Avalonia.Media.ISolidColorBrush transparentSurface || transparentSurface.Color.A != 0)
                throw new Exception($"A fully transparent terminal did not switch its surface brush to transparent (material={_settings.BackdropMaterial}, brush={Application.Current!.Resources["SurfaceTerminal"]}).");
            if (ResourceAlpha("SurfaceContainer") != 0)
                throw new Exception($"A fully transparent window left its chrome panels opaque (alpha {ResourceAlpha("SurfaceContainer")}).");

            if (OperatingSystem.IsWindows())
            {
                _settings.TerminalBackground = "theme"; _settings.TerminalBackgroundOpacity = 50;
                // The blur has to come from DWM: the compositor's acrylic brush is built from the wallpaper,
                // so the window behind a translucent TermFold was never part of it and only a blurred image
                // of the desktop was visible.
                _settings.BackdropMaterial = "acrylic"; await ApplyThemeAsync();
                await Task.Delay(400);
                if (WindowAlpha() != 0)
                    throw new Exception("A translucent window did not switch its window background to transparent.");
                // AtomUI paints this frame under the whole window: an opaque one hides every backdrop (AtomUI#579).
                if (WindowFrameAlpha() != 0)
                    throw new Exception($"The window frame still covers the backdrop (alpha {WindowFrameAlpha()}).");
                if (WindowsBackdrop.LastPath is not ("dwm" or "accent" or "accent-failed"))
                    throw new Exception($"The acrylic material was not requested from DWM (path {WindowsBackdrop.LastPath}).");
                if (TransparencyLevelHint?.Contains(WindowTransparencyLevel.AcrylicBlur) == true)
                    throw new Exception("The compositor acrylic must not be requested: it blurs the wallpaper instead of what is behind the window.");
                Serilog.Log.Information("Verification backdrop path {Path} level {Level}", WindowsBackdrop.LastPath, ActualTransparencyLevel);
                _settings.TerminalBackgroundOpacity = 55; await ApplyThemeAsync(); await Task.Delay(150);
                using (var translucentShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
                { translucentShot.Render(this); translucentShot.Save(Path.Combine(output, "desktop-translucent.png"), PngBitmapEncoderOptions.Default); }
                _settings.TerminalBackgroundOpacity = 50; await ApplyThemeAsync();

                _settings.BackdropMaterial = "transparent"; await ApplyThemeAsync(); await Task.Delay(400);
                if (WindowsBackdrop.LastPath != "none")
                    throw new Exception($"Pure transparency left a window material active ({WindowsBackdrop.LastPath}).");
                if (ResourceAlpha("SurfaceContainer") is < 148 or > 152)
                    throw new Exception("Pure transparency did not keep the chrome panel alpha.");
                if (WindowAlpha() != 0)
                    throw new Exception("Pure transparency did not keep the window itself transparent.");

                _settings.BackdropMaterial = "blur"; await ApplyThemeAsync(); await Task.Delay(400);
                if (WindowsBackdrop.LastPath is not ("accent" or "accent-failed"))
                    throw new Exception($"The blur material did not use the Win32 accent path (path {WindowsBackdrop.LastPath}).");

                _settings.BackdropMaterial = "off"; await ApplyThemeAsync(); await Task.Delay(400);
                if (ResourceAlpha("SurfaceContainer") != 255)
                    throw new Exception("Turning the backdrop off did not make the chrome panels opaque again.");
                if (WindowAlpha() != 255)
                    throw new Exception("Turning the backdrop off did not restore an opaque window.");
                if (WindowFrameAlpha() != 255)
                    throw new Exception($"Turning the backdrop off left the window frame translucent (alpha {WindowFrameAlpha()}).");
                if (WindowsBackdrop.LastPath != "none")
                    throw new Exception("Turning the backdrop off left a window material active.");
                _settings.BackdropMaterial = "transparent";
            }
            // Windows Terminal parity: the material can be cycled live, and scroll top/bottom goes through the
            // terminal's own commands instead of a private implementation.
            var materialBeforeCycle = _settings.BackdropMaterial;
            await CycleBackdropMaterialAsync();
            if (_settings.BackdropMaterial == materialBeforeCycle)
                throw new Exception("Cycling the window material did not change it.");
            _settings.BackdropMaterial = materialBeforeCycle;
            await ApplyThemeAsync();
            RunTerminal(terminal => terminal.ScrollToTop());
            RunTerminal(terminal => terminal.ScrollToBottom());
            RunTerminal(terminal => terminal.ScrollPageUp());
            RunTerminal(terminal => terminal.ScrollPageDown());
            checks.Add("Material cycle shortcut and terminal scroll commands run against the live pane");

            // Terminal marker dot: click cycles the colour, and the choice survives a layout reload.
            var markerBefore = PaneMarkerColor(a.Id);
            var markerAfter = CyclePaneMarker(a.Id);
            if (markerAfter == markerBefore)
                throw new Exception("Cycling the terminal marker colour did not change it.");
            var storedMarker = _layout.SessionColors.GetValueOrDefault(a.Id);
            if (storedMarker is not { Length: 7 } || !storedMarker.StartsWith('#'))
                throw new Exception($"The terminal marker colour was not stored as #RRGGBB (got '{storedMarker}').");
            if (_store.LoadLayout().SessionColors.GetValueOrDefault(a.Id) != storedMarker)
                throw new Exception("The terminal marker colour did not reach the layout store.");
            CyclePaneMarker(a.Id);
            checks.Add("Terminal marker colour cycles on click and persists with the layout");

            // Windows Terminal parity: Ctrl+Shift+wheel steps the background opacity by one percent per
            // notch, Ctrl+wheel zooms, F11 (and Alt+Enter) toggle full screen.
            _settings.TerminalBackgroundOpacity = 50; await ApplyThemeAsync();
            HandleWheel(KeyModifiers.Control | KeyModifiers.Shift, 1);
            if (_settings.TerminalBackgroundOpacity != 51)
                throw new Exception($"Ctrl+Shift+wheel did not step the background opacity by 1% (got {_settings.TerminalBackgroundOpacity}).");
            HandleWheel(KeyModifiers.Control | KeyModifiers.Shift, -1);
            if (_settings.TerminalBackgroundOpacity != 50)
                throw new Exception("Ctrl+Shift+wheel did not step the background opacity back.");
            // X11 reports state changes asynchronously through the window manager.
            async Task VerifyFullScreenAsync(bool expected)
            {
                ToggleFullScreen();
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while ((WindowState == WindowState.FullScreen) != expected && elapsed.ElapsedMilliseconds < 3000)
                    await Task.Delay(40);
                if ((WindowState == WindowState.FullScreen) != expected)
                    throw new Exception($"Full screen request failed: expected={expected}, state={WindowState}, active={IsActive}.");
            }
            await VerifyFullScreenAsync(true);
            await VerifyFullScreenAsync(false);
            checks.Add("Windows Terminal parity gestures: Ctrl+Shift+wheel opacity step and F11 full screen");

            _settings.TerminalBackground = "theme"; _settings.TerminalBackgroundOpacity = 40; await ApplyThemeAsync();
            if (ResourceAlpha("SurfaceTerminal") is < 100 or > 104)
                throw new Exception($"Theme background ignored the opacity setting (alpha {ResourceAlpha("SurfaceTerminal")}).");
            _settings.TerminalBackground = "theme"; _settings.TerminalBackgroundOpacity = 100; await ApplyThemeAsync();
            checks.Add("Window-wide transparency, backdrop materials and opacity shortcuts apply live");
            var originalColorTheme = _settings.ColorTheme;
            var originalAppearance = _settings.Theme;
            var presetLooks = new HashSet<(Color Layout, Color Container, Color Primary)>();
            foreach (var preset in ColorThemes.Ids)
            foreach (var appearance in new[] { "dark", "light" })
            {
                _settings.ColorTheme = preset; _settings.Theme = appearance; await ApplyThemeAsync();
                var manager = Application.Current!.GetThemeManager();
                if (manager?.CurrentSelection is not { } selection || selection.ThemeId != preset
                    || selection.Appearance != (appearance == "dark" ? ThemeAppearance.Dark : ThemeAppearance.Light)
                    || selection.Density != AtomUI.Theme.Languages.DesignDensity.Compact)
                    throw new Exception($"AtomUI did not commit preset {preset} ({appearance}, compact).");
                var layoutToken = Token(SharedTokenKey.ColorBgLayout, Colors.Transparent);
                if (Application.Current.Resources["SurfaceLayout"] is not SolidColorBrush surface || surface.Color != layoutToken)
                    throw new Exception($"Window surfaces do not follow the ColorBgLayout token for {preset} ({appearance}).");
                presetLooks.Add((layoutToken, Token(SharedTokenKey.ColorBgContainer, Colors.Transparent), Token(SharedTokenKey.ColorPrimary, Colors.Transparent)));
            }
            if (presetLooks.Count != ColorThemes.Ids.Count * 2)
                throw new Exception($"Colour presets do not produce distinct looks ({presetLooks.Count} of {ColorThemes.Ids.Count * 2}).");
            _settings.ColorTheme = originalColorTheme; _settings.Theme = originalAppearance; await ApplyThemeAsync();
            checks.Add("All five colour presets commit through the AtomUI theme manager in light and dark, compact density");

            await ExecuteShortcutAsync("pane.split-vertical");
            var b = Session ?? throw new InvalidOperationException("Vertical split did not select its new terminal."); created.Add(b.Id);
            await ExecuteShortcutAsync("pane.split-horizontal");
            var c = Session ?? throw new InvalidOperationException("Horizontal split did not select its new terminal."); created.Add(c.Id);
            var ids = PaneLayout.SessionIds(_layout.Panes).ToArray();
            if(ids.Length != 3 || !ids.SequenceEqual(new[]{a.Id,b.Id,c.Id}) || _layout.Panes?.Orientation != "vertical" || _layout.Panes.Second?.Orientation != "horizontal")
                throw new Exception($"Recursive shortcut split tree is incorrect: ids=[{string.Join(',', ids)}], expected=[{a.Id},{b.Id},{c.Id}], root={_layout.Panes?.Orientation}, second={_layout.Panes?.Second?.Orientation}, selected={_layout.SelectedSessionId}.");
            checks.Add("Alt+Shift split shortcuts create nested vertical and horizontal panes");
            if (SidebarWorkspaceRows() != 1) throw new Exception("Splits added workspace nodes.");
            ToggleBroadcastInput([b.Id, c.Id]);
            var templateMarker = "tpl" + Guid.NewGuid().ToString("N")[..8];
            var localMarker = "local" + Guid.NewGuid().ToString("N")[..8];
            await SendTextToActivePaneAsync($"echo {localMarker}\r");
            await SendTextToActivePaneAsync($"echo {templateMarker}\r", broadcastTemplate: true);
            await UntilAsync(async () => (await _client.ReadAsync(b.Id)).Contains(templateMarker)
                && (await _client.ReadAsync(c.Id)).Contains(templateMarker));
            if ((await _client.ReadAsync(b.Id)).Contains(localMarker) || (await _client.ReadAsync(a.Id)).Contains(templateMarker))
                throw new Exception("A template or local command reached an unintended pane.");
            ToggleBroadcastInput();
            checks.Add("Templates follow selected broadcast panes while local commands stay in the active pane");
            await VerifyPasteAsync(a.Id, b.Id, c.Id, checks);
            ToggleBroadcastInput([a.Id, b.Id]);
            var marker = "tf" + Guid.NewGuid().ToString("N")[..8];
            var probeBytes = System.Text.Encoding.UTF8.GetBytes($"echo {marker}\r");
            if (await BroadcastToSiblingPanesAsync(a.Id, probeBytes) != probeBytes.Length)
                throw new Exception("Broadcast byte counter missed the selected pane.");
            await UntilAsync(async () => (await _client.ReadAsync(b.Id)).Contains(marker));
            if ((await _client.ReadAsync(c.Id)).Contains(marker))
                throw new Exception("An unselected pane received broadcast input.");
            if (!_connections.Remove(b.Id, out var heldConnection)) throw new Exception("Missing broadcast connection.");
            try { await BroadcastToSiblingPanesAsync(a.Id, new byte[] { 13 }); }
            finally { _connections.Add(b.Id, heldConnection); }
            if (_broadcastInput) throw new Exception("A missing connection did not disarm broadcast.");
            checks.Add("Selected sibling received real shell input, third pane excluded, missing connection disarmed broadcast");
            var firstWorkspace = WorkspaceLayout.Current(_layout)!;
            AdjustActiveSplit(Key.Down);
            var adjustedRatio = _layout.Panes!.Second!.Ratio;
            if (adjustedRatio <= 0.5 || _store.LoadLayout().Panes!.Second!.Ratio != adjustedRatio) throw new Exception("Split resize was not persisted.");
            // Windows Terminal's duplicateTab, adapted to panes.
            var duplicateSource = Session ?? throw new InvalidOperationException("Duplicate pane needs a focused terminal.");
            await DuplicateSessionAsync();
            await Task.Delay(200); // let the Loaded-priority focus move settle before reading the selection
            var duplicated = Session ?? throw new Exception("Duplicating the pane did not select the clone.");
            if (duplicated.Id == duplicateSource.Id || duplicated.WorkingDirectory != duplicateSource.WorkingDirectory
                || duplicated.Executable != duplicateSource.Executable)
                throw new Exception($"The duplicated pane did not repeat the executable and directory (source id={duplicateSource.Id} exe={duplicateSource.Executable} dir={duplicateSource.WorkingDirectory} args={string.Join(' ', duplicateSource.Launch.Arguments)}; clone id={duplicated.Id} exe={duplicated.Executable} dir={duplicated.WorkingDirectory} args={string.Join(' ', duplicated.Launch.Arguments)}).");
            if (PaneLayout.SessionIds(_layout.Panes).Count() != 4)
                throw new Exception("The duplicated pane did not join the workspace tree.");
            created.Add(duplicated.Id);
            await CloseSessionAsync(duplicated.Id);
            if (!PaneLayout.SessionIds(_layout.Panes).SequenceEqual(ids))
                throw new Exception("Closing the duplicated pane did not restore the pane tree.");
            // Closing the clone moves the focus; keep the pane the later assertions expect selected.
            _layout.SelectedSessionId = duplicateSource.Id; SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();
            checks.Add("Ctrl+Shift+D duplicates the focused terminal in the same directory and closes cleanly");
            // Windows Terminal's ctrl+alt+left: back to the pane used before the current one.
            ActivatePane(ids[1]);
            ActivatePane(ids[2]);
            await FocusPreviousPaneAsync();
            if (_layout.SelectedSessionId != ids[1])
                throw new Exception($"Focusing the previously used pane went to {_layout.SelectedSessionId} instead of {ids[1]}.");
            await VerifyFocusedInputAsync(ids[1]);
            await FocusPaneAsync(ids[2]);
            await VerifyFocusedInputAsync(ids[2]);
            // A zoomed pane must give way to the one that is chosen, or the keys go to a pane nobody sees.
            TogglePaneZoom();
            await Task.Delay(300);
            await FocusPaneAsync(ids[1]);
            await VerifyFocusedInputAsync(ids[1]);
            // Every waiting terminal is reached in turn, and typing arrives at the one that was jumped to.
            foreach (var id in ids)
            {
                await _client.NotifyAsync(id, "verification", true);
            }
            await RefreshAsync(skipGit: true); // the event subscription is off here
            if (!ids.All(id => _sessions.Any(s => s.Id == id && s.AgentState == AgentStates.Blocked))) throw new Exception("A notification did not mark its terminal as waiting.");
            var reached = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < ids.Length; i++)
            {
                await JumpToNextAttentionAsync();
                reached.Add(_layout.SelectedSessionId!);
                await VerifyFocusedInputAsync(_layout.SelectedSessionId!);
            }
            foreach (var id in ids)
            {
                await _client.SetStateAsync(id, AgentStates.Idle);
            }
            await RefreshAsync(skipGit: true);
            if (reached.Count != ids.Length) throw new Exception($"Next attention reached {reached.Count} of {ids.Length} waiting panes.");
            checks.Add("Ctrl+Alt+Left returns to the previously used pane; typed text reaches the focused pane, also after zoom and next attention");
            // Leaving another pane selected would be persisted into this workspace and break the checks below.
            _layout.SelectedSessionId = c.Id; SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();

            var opacityBeforeShortcut = _settings.TerminalBackgroundOpacity;
            OnKeyDown(this, new KeyEventArgs { Key = Key.Down, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt });
            if (_settings.TerminalBackgroundOpacity >= opacityBeforeShortcut) throw new Exception("Opacity shortcut did not lower the window background opacity.");
            if (ResourceAlpha("SurfaceContainer") >= 255)
                throw new Exception("Opacity shortcut did not reach the chrome panels.");
            OnKeyDown(this, new KeyEventArgs { Key = Key.D0, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt });
            if (_settings.TerminalBackgroundOpacity != 100) throw new Exception("Opacity reset failed.");
            if (ResourceAlpha("SurfaceContainer") != 255)
                throw new Exception("Opacity reset did not restore opaque panels.");
            await CreateShellAsync(newWorkspace: true); var other = Session!; created.Add(other.Id);
            var otherWorkspace = WorkspaceLayout.Current(_layout)!;
            if (SidebarWorkspaceRows() != 2) throw new Exception("New workspace did not add one sidebar node.");
            // Windows Terminal's ctrl+alt+1..8 activates tab N, here workspace N.
            await ActivateWorkspaceIndexAsync(0);
            if (_layout.SelectedWorkspaceId != firstWorkspace.Id) throw new Exception("Workspace 1 was not activated by index.");
            await ActivateWorkspaceIndexAsync(1);
            if (_layout.SelectedWorkspaceId != otherWorkspace.Id) throw new Exception("Workspace 2 was not activated by index.");
            checks.Add("Ctrl+Alt+1..8 activates workspace N");
            // Held Ctrl+Tab: the panel opens on the previous workspace, nothing switches until Ctrl is released.
            _settings.WorkspaceSwitcher = WorkspaceSwitcherModes.Mru;
            OnKeyDown(this, new KeyEventArgs { Key = Key.Tab, KeyModifiers = KeyModifiers.Control });
            if (!SwitcherActive || _layout.SelectedWorkspaceId != otherWorkspace.Id) throw new Exception("Ctrl+Tab switched before Ctrl was released.");
            await Task.Delay(SwitcherRevealDelay + TimeSpan.FromMilliseconds(150));
            if (!Switcher.IsOpen || Switcher.Selected?.Id != firstWorkspace.Id) throw new Exception("Held Ctrl+Tab did not show the switcher on the most recent workspace.");
            using (var switcherShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
            { switcherShot.Render(this); switcherShot.Save(Path.Combine(output, "workspace-switcher.png"), PngBitmapEncoderOptions.Default); }
            OnSwitcherKeyUp(this, new KeyEventArgs { Key = Key.LeftCtrl });
            await UntilAsync(() => Task.FromResult(_layout.SelectedWorkspaceId == firstWorkspace.Id && !Switcher.IsOpen));
            OnKeyDown(this, new KeyEventArgs { Key = Key.Tab, KeyModifiers = KeyModifiers.Control });
            OnKeyDown(this, new KeyEventArgs { Key = Key.Escape, KeyModifiers = KeyModifiers.Control });
            if (SwitcherActive || _layout.SelectedWorkspaceId != firstWorkspace.Id) throw new Exception("Esc did not cancel the workspace switcher.");
            checks.Add("Held Ctrl+Tab previews workspaces and switches once on release; Esc cancels");
            // With the sidebar hidden the status bar lists the workspaces and which one has news.
            var otherFirstPane = PaneLayout.SessionIds(otherWorkspace.Panes).First();
            _unreadSessions[otherFirstPane] = "done";
            ToggleSidebar();
            var strip = C<StackPanel>("WorkspaceStrip");
            if (!strip.IsVisible || strip.Children.Count != 2) throw new Exception("Collapsing the sidebar did not show one status chip per workspace.");
            if (ActivityOf(otherWorkspace) != WorkspaceActivity.Done) throw new Exception("An unread finished terminal did not mark its workspace chip.");
            await Task.Delay(300);
            using (var stripShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
            { stripShot.Render(this); stripShot.Save(Path.Combine(output, "workspace-strip.png"), PngBitmapEncoderOptions.Default); }
            // Full screen keeps the status bar, so the chips stay where a full-screen user looks for them.
            ToggleFullScreen();
            await Task.Delay(800);
            if (!strip.IsEffectivelyVisible || strip.Bounds.Height <= 0 || strip.TranslatePoint(new Point(0, 0), this) is not { } stripAt || stripAt.Y + strip.Bounds.Height > Bounds.Height + 1)
                throw new Exception("The workspace chips are not on screen in full screen.");
            using (var fullShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
            { fullShot.Render(this); fullShot.Save(Path.Combine(output, "workspace-strip-fullscreen.png"), PngBitmapEncoderOptions.Default); }
            ToggleFullScreen();
            await Task.Delay(500);
            ToggleSidebar();
            _unreadSessions.Remove(otherFirstPane);
            if (strip.IsVisible) throw new Exception("The workspace chips stayed with the sidebar shown again.");
            checks.Add("Hidden sidebar shows workspace status chips in the status bar, in full screen too");
            await SelectWorkspaceAsync(firstWorkspace);
            if (!PaneLayout.SessionIds(_layout.Panes).SequenceEqual(ids) || _layout.SelectedSessionId != c.Id) throw new Exception("Switching workspace lost splits or focus.");
            var alternate = _catalog.Rename(_catalog.OpenOrAdd(output).Id, "Other directory fixture");
            SaveWorkspaceSnapshot(); RestoreWorkspaceSnapshot(alternate.Id);
            await CreateShellAsync(newWorkspace: true); var alternateSession = Session!; created.Add(alternateSession.Id);
            SaveWorkspaceSnapshot(); RestoreWorkspaceSnapshot(project.Id); SaveLayout();
            await RenderWorkspaceAsync(); RenderNavigation();
            if (!PaneLayout.SessionIds(_layout.Panes).SequenceEqual(ids) || _layout.SelectedSessionId != c.Id || _layout.Panes!.Second!.Ratio != adjustedRatio)
                throw new Exception("Directory switch lost recursive splits, resize or focus.");
            // Held next-project lists the projects and switches on release; Up/Down in the workspace panel changes project.
            OnKeyDown(this, new KeyEventArgs { Key = Key.OemCloseBrackets, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift });
            await Task.Delay(SwitcherRevealDelay + TimeSpan.FromMilliseconds(150));
            if (!Switcher.IsOpen || !_switcherListsProjects || Switcher.Selected?.Id != alternate.Id) throw new Exception("Held next-project did not list the projects on the next one.");
            using (var projectShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
            { projectShot.Render(this); projectShot.Save(Path.Combine(output, "project-switcher.png"), PngBitmapEncoderOptions.Default); }
            ToggleBroadcastInput([a.Id, b.Id]);
            OnSwitcherKeyUp(this, new KeyEventArgs { Key = Key.LeftCtrl });
            await UntilAsync(() => Task.FromResult(_layout.SelectedProjectId == alternate.Id && !Switcher.IsOpen));
            if (await BroadcastToSiblingPanesAsync(a.Id, probeBytes) != 0 || _broadcastInput)
                throw new Exception("Project change forwarded input from the old pane.");
            OnKeyDown(this, new KeyEventArgs { Key = Key.Tab, KeyModifiers = KeyModifiers.Control });
            OnKeyDown(this, new KeyEventArgs { Key = Key.Down, KeyModifiers = KeyModifiers.Control });
            if (!Switcher.IsOpen || _switcherProjectId != project.Id) throw new Exception("Down in the workspace switcher did not move to the next project.");
            OnSwitcherKeyUp(this, new KeyEventArgs { Key = Key.LeftCtrl });
            await UntilAsync(() => Task.FromResult(_layout.SelectedProjectId == project.Id && !Switcher.IsOpen));
            await RenderWorkspaceAsync();
            if (!PaneLayout.SessionIds(_layout.Panes).SequenceEqual(ids) || _layout.SelectedSessionId != c.Id)
                throw new Exception("Switching projects through the switcher lost the workspace layout.");
            checks.Add("Held next-project lists projects; Up/Down in the workspace switcher changes project");
            var reloadedWorkspaces = _store.LoadLayout();
            if (reloadedWorkspaces.WorkspaceTabs.Count != 3 || reloadedWorkspaces.SelectedWorkspaceId != firstWorkspace.Id) throw new Exception("Workspace restart data lost.");
            ToggleBroadcastInput([a.Id, b.Id]);
            await SelectWorkspaceAsync(otherWorkspace);
            if (await BroadcastToSiblingPanesAsync(a.Id, probeBytes) != 0 || _broadcastInput ||
                await BroadcastToSiblingPanesAsync(other.Id, probeBytes) != 0)
                throw new Exception("Workspace change forwarded input.");
            checks.Add("Project and workspace switches wrote zero broadcast bytes after a positive control");
            // Text the window already read is pasted as is: the terminal does not open the clipboard again.
            var inputProbe = _terminals[other.Id];
            var pasteReads = 0;
            var produced = new System.Collections.Concurrent.ConcurrentQueue<TerminalInputEventArgs>();
            void CountPasteRead(object? sender, ClipboardTimedEventArgs e) => pasteReads++;
            void CaptureInput(object? sender, TerminalInputEventArgs e) => produced.Enqueue(e);
            inputProbe.ClipboardTimed += CountPasteRead;
            inputProbe.InputProduced += CaptureInput;
            try
            {
                await inputProbe.PasteTextAsync("echo WB_PASTE_ONCE_OK");
                await UntilAsync(async () => await inputProbe.FindInBufferAsync("WB_PASTE_ONCE_OK") > 0);
                await inputProbe.SendInputAsync("\r");
                if (pasteReads != 0) throw new Exception("Pasting text that was already read opened the clipboard again.");
                checks.Add("A paste hands over the text it read instead of reading the clipboard twice");
                if (produced.Count(e => e.Kind == TerminalInputKind.Paste && e.Data.Contains("WB_PASTE_ONCE_OK")) != 1)
                    throw new Exception("Expected one paste event for the pasted command.");

                inputProbe.Terminal.Write("\u001b[5n");
                await UntilAsync(() => Task.FromResult(produced.Any(e => e.Kind == TerminalInputKind.Reply)));
                await inputProbe.SendInputAsync("x");
                await UntilAsync(() => Task.FromResult(produced.Any(e => e.Kind == TerminalInputKind.Host && e.Data == "x")));
                await inputProbe.SendInputAsync("\u007f");
                var reply = produced.First(e => e.Kind == TerminalInputKind.Reply);
                var host = produced.First(e => e.Data == "x");
                if (TerminalBroadcastPolicy.IsBroadcast(reply.Kind) || !TerminalBroadcastPolicy.IsBroadcast(host.Kind))
                    throw new Exception("Terminal replies and host input were not distinguished for broadcast.");
                checks.Add("Broadcast accepts host input and excludes replies to terminal queries");
            }
            finally
            {
                inputProbe.ClipboardTimed -= CountPasteRead;
                inputProbe.InputProduced -= CaptureInput;
            }

            // Recently used workspaces stay loaded: same control, same attachment, still following its program.
            var keptBefore = _settings.KeptWorkspaces;
            _settings.KeptWorkspaces = 1;
            if (!_terminals.TryGetValue(a.Id, out var keptTerm) || !keptTerm.IsLive || keptTerm.IsAttachedToVisualTree())
                throw new Exception("Leaving a workspace did not keep its terminal loaded.");
            var keptAttachment = keptTerm.SessionId;
            await keptTerm.SendInputAsync("echo WB_KEPT_HIDDEN_OK\r");
            await UntilAsync(async () => await keptTerm.FindInBufferAsync("WB_KEPT_HIDDEN_OK") > 1);
            // The same subscriptions carry the answers to a program's queries.
            keptTerm.Terminal.Write("\u001b]7;file:///C:/WB_KEPT\u0007");
            await UntilAsync(() => Task.FromResult(keptTerm.CurrentDirectory?.Contains("WB_KEPT", StringComparison.Ordinal) == true));
            await SelectWorkspaceAsync(firstWorkspace);
            if (!ReferenceEquals(_terminals[a.Id], keptTerm) || keptTerm.SessionId != keptAttachment)
                throw new Exception("Returning to a kept workspace attached its terminal again.");
            await UntilAsync(() => Task.FromResult(keptTerm.IsAttachedToVisualTree() && keptTerm.Bounds.Width > 0));
            // A third workspace pushes the oldest one out; a hidden terminal whose process ends is not kept.
            await CreateShellAsync(newWorkspace: true); var keptProbe = Session!; created.Add(keptProbe.Id);
            var probeWorkspace = WorkspaceById(_layout.SelectedWorkspaceId!)!;
            if (_terminals.ContainsKey(other.Id) || !_terminals.ContainsKey(a.Id)) throw new Exception("The kept workspaces are not the most recently used ones.");
            await UntilAsync(() => Task.FromResult(_terminals.TryGetValue(keptProbe.Id, out var probeTerm) && probeTerm.IsLive));
            await SelectWorkspaceAsync(firstWorkspace);
            await _client.StopAsync(keptProbe.Id);
            await UntilAsync(async () => { await RefreshAsync(skipGit: true); return !_terminals.ContainsKey(keptProbe.Id) && !_connections.ContainsKey(keptProbe.Id); });
            if (_layout.WorkspaceTabs.Contains(probeWorkspace)) await CloseWorkspaceAsync(probeWorkspace);
            _settings.KeptWorkspaces = 0;
            await SelectWorkspaceAsync(otherWorkspace);
            if (_terminals.ContainsKey(a.Id) || _connections.ContainsKey(a.Id)) throw new Exception("Keeping no workspaces still kept a hidden terminal.");
            _settings.KeptWorkspaces = keptBefore;
            checks.Add("Recently used workspaces keep their terminals running while hidden; older ones and ended processes are released");
            await CreateShellAsync("vertical"); var otherSplit = Session!; created.Add(otherSplit.Id);
            ActivatePane(other.Id);
            _settings.ConfirmCloseRunningSessions = true;
            var projectBefore = RunningProcess.Capture(await _client.ListAsync());
            var projectTabs = _layout.WorkspaceTabs.Select(w => w.Id).ToArray();
            var closingProject = CloseProjectWorkspacesAsync(project);
            await DismissRunningPromptAsync();
            if (await closingProject || !projectBefore.SetEquals(RunningProcess.Capture(await _client.ListAsync())) ||
                !projectTabs.SequenceEqual(_layout.WorkspaceTabs.Select(w => w.Id)))
                throw new Exception("Cancelling project close changed a workspace or process.");
            checks.Add("Cancelling project close preserves every workspace and running process");
            _settings.ConfirmCloseRunningSessions = false;
            ActivatePane(other.Id);
            if (_layout.SelectedSessionId != other.Id) throw new Exception("Could not focus the original pane after cancellation.");
            var staleApproval = new Dictionary<string, SessionInfo?>
            {
                [otherSplit.Id] = otherSplit,
                [other.Id] = other with { CreatedAt = other.CreatedAt.AddSeconds(-1) }
            };
            var dropClose = Path.Combine(Program.DataDirectory, "verification-host-state.json.drop-close");
            File.WriteAllText(dropClose, otherSplit.Id);
            if (await CloseApprovedAsync(new() { [otherWorkspace] = [otherSplit.Id, other.Id] }, staleApproval, null) ||
                !PaneLayout.SessionIds(_store.LoadLayout().Panes).SequenceEqual(new[] { other.Id }) ||
                !(await _client.ListAsync()).Any(s => s.Id == other.Id && s.State == SessionStates.Running) ||
                _connections.ContainsKey(otherSplit.Id) || _recentlyClosed.First().Id != otherSplit.Id)
                throw new Exception("Partial close failed to preserve the remaining pane.");
            checks.Add("Host refused stale close after first deletion and saved the remaining pane for retry");
            if (!File.Exists(dropClose + ".consumed") || (await _client.ListAsync()).Any(s => s.Id == otherSplit.Id) ||
                _recentlyClosed.Count(s => s.Id == otherSplit.Id) != 1 ||
                _recentlyClosed.Any(s => s.Id == other.Id) ||
                _store.LoadLayout().WorkspaceTabs.Any(w => PaneLayout.SessionIds(w.Panes).Contains(otherSplit.Id)))
                throw new Exception("Lost close reply left inconsistent layout or reopen history.");
            checks.Add("Lost reply after actual Host deletion leaves one reopen entry and no persisted pane");
            await CloseWorkspaceAsync(otherWorkspace);
            if (!_recentlyClosed.Take(2).Select(s => s.Id).SequenceEqual(new[] { other.Id, otherSplit.Id }))
                throw new Exception("Closing a workspace did not preserve both panes with the focused pane first.");
            checks.Add("Recently closed includes all workspace panes and prioritizes the focused pane");
            if ((await _client.ListAsync()).Any(s => s.Id == other.Id || s.Id == otherSplit.Id)) throw new Exception("Closing workspace left panes alive.");
            await SelectWorkspaceAsync(firstWorkspace);
            checks.Add("Workspace tabs, directory restoration, persisted focus/resize, opacity reset and multi pane workspace close");
            await UntilAsync(() => Task.FromResult(_paneBorders.Count == 3));
            await _terminals[b.Id].SendInputAsync("echo WB_UI_VERTICAL_OK\r");
            await UntilAsync(async () => await _terminals[b.Id].FindInBufferAsync("WB_UI_VERTICAL_OK") > 0);
            await _terminals[c.Id].SendInputAsync("echo WB_UI_HORIZONTAL_OK\r");
            await UntilAsync(async () => await _terminals[c.Id].FindInBufferAsync("WB_UI_HORIZONTAL_OK") > 0);
            checks.Add("Three live terminals attach and recursively nested split tree renders");
            var splitRepo = Path.Combine(output, $"git-pane-{Guid.NewGuid():N}");
            Directory.CreateDirectory(splitRepo);
            await RunGitAsync(splitRepo, "init", "-b", "git-pane-fixture");
            var bIndex = _sessions.FindIndex(session => session.Id == b.Id);
            var originalB = _sessions[bIndex];
            _sessions[bIndex] = originalB with { WorkingDirectory = splitRepo };
            ActivatePane(b.Id);
            await RefreshGitStatusAsync(force: true);
            if (_gitStatusDirectory is null || !PathEquals(_gitStatusDirectory, splitRepo) || C<TextBlock>("GitStatusLabel").Text?.Contains("git-pane-fixture", StringComparison.Ordinal) != true)
                throw new Exception("Git status did not follow the active split pane working directory.");
            await RunGitAsync(splitRepo, "branch", "-m", "中文分支验证");
            await RefreshGitStatusAsync(force: true);
            if (C<TextBlock>("GitStatusLabel").Text?.Contains("中文分支验证", StringComparison.Ordinal) != true)
                throw new Exception("Git branch output was not decoded as UTF-8.");
            checks.Add("Git status preserves UTF-8 branch names");            ActivatePane(a.Id);
            await RefreshGitStatusAsync(force: true);
            if (_gitStatusDirectory is null || !PathEquals(_gitStatusDirectory, a.WorkingDirectory))
                throw new Exception("Git status did not switch back to the newly active pane directory.");
            _sessions[bIndex] = originalB;
            var selectedBeforeFallback = _layout.SelectedSessionId;
            var panesBeforeFallback = _layout.Panes;
            _layout.SelectedSessionId = null; _layout.Panes = null;
            var fallbackDirectory = ResolveGitStatusDirectory();
            _layout.SelectedSessionId = selectedBeforeFallback; _layout.Panes = panesBeforeFallback;
            if (fallbackDirectory is null || !PathEquals(fallbackDirectory, project.Directory))
                throw new Exception("Git status did not fall back to project root without an active pane.");
            checks.Add("Git status follows active split terminal directory and falls back to project root");
            await _client.RenameAsync(b.Id, "分屏标题验证"); _workspaceKey = ""; await RefreshAsync();
            if (!_paneTitles.TryGetValue(b.Id, out var splitTitle) || splitTitle.Text != "分屏标题验证") throw new Exception("Renaming a split pane did not update its displayed title.");
            await SelectSessionAsync(b);
            var expectedTitle = $"{Project!.Name} / {WorkspaceLayout.Current(_layout)!.Name} — TermFold{(AppVersion.IsPreview ? " Preview" : "")}";
            if (Title != expectedTitle)
                throw new Exception($"The window title does not show project and workspace. expected={expectedTitle}; actual={Title}");
            if (C<Grid>("TerminalArea").GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .Any(button => button.Content?.ToString() == "✎"))
                throw new Exception("Pane headers still expose a rename button.");
            var paneTitleButton = _paneTitles[b.Id];
            BeginPaneTitleEdit(b.Id);
            if (!_paneTitles.TryGetValue(b.Id, out var inlineEditor) || !inlineEditor.IsFocused)
                throw new Exception("Clicking a pane title did not open inline editing.");
            inlineEditor.Text = "就地改名验证";
            await CommitPaneTitleAsync(b.Id, inlineEditor);
            await UntilAsync(() => Task.FromResult(_sessions.Any(session => session.Id == b.Id && session.Name == "就地改名验证")));
            if (!_paneTitles.TryGetValue(b.Id, out var renamedTitle) || renamedTitle.Text != "就地改名验证")
                throw new Exception("Inline terminal rename did not update the pane title.");
            // The Enter path must commit through the real key route (not only the direct commit helper)
            // and must leave the live process untouched.
            var livePid = _sessions.First(session => session.Id == b.Id).Pid;
            BeginPaneTitleEdit(b.Id);
            var enterEditor = _paneTitles[b.Id];
            enterEditor.Text = "回车提交就地改名";
            enterEditor.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
            await Task.Delay(1200);
            var entered = _sessions.FirstOrDefault(session => session.Id == b.Id);
            if (entered is null || entered.Name != "回车提交就地改名" || entered.Pid != livePid || entered.State != "running")
                throw new Exception($"Enter did not commit a live pane's inline rename in place. name={entered?.Name}; pid={entered?.Pid}; state={entered?.State}");
            checks.Add("Enter commits a live pane's inline rename without restarting it");
            var paneMenu = _paneBorders[a.Id].ContextMenu;
            var paneMenuHeaders = paneMenu?.ItemsSource?.Cast<object>().Select(item => item is MenuItem menuItem ? menuItem.Header?.ToString() : null).ToArray() ?? [];
            if (paneMenu is null || !paneMenuHeaders.Contains("关闭终端") || !paneMenuHeaders.Contains("向右分屏") || !paneMenuHeaders.Contains("重启终端"))
                throw new Exception("Pane context menu is missing the common terminal commands.");
            checks.Add("Pane title click edits the terminal name inline without a rename button");
            await ExecuteShortcutAsync("session.rename");
            if (!_paneTitles[b.Id].IsFocused)
                throw new Exception("F2 did not open the inline pane title editor.");
            using (var editShot = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height)))
            { editShot.Render(this); editShot.Save(Path.Combine(output, "pane-title-inline.png"), PngBitmapEncoderOptions.Default); }
            CancelPaneTitleEdit(b.Id);
            await RenameSelectedSessionAsync();
            if (!_paneTitles[b.Id].IsFocused)
                throw new Exception("The palette rename command did not use the inline editor.");
            CancelPaneTitleEdit(b.Id);
            checks.Add("F2 and the command palette both edit the pane title in place");
            await Task.Delay(150);
            var inlineTitleButton = _paneTitles[b.Id];
            var titlePoint = inlineTitleButton.TranslatePoint(new Avalonia.Point(inlineTitleButton.Bounds.Width / 2, inlineTitleButton.Bounds.Height / 2), this) ?? default;
            var hitControl = this.InputHitTest(titlePoint) as Avalonia.Visual;
            if (hitControl is null || (hitControl != inlineTitleButton && !hitControl.GetVisualAncestors().Contains(inlineTitleButton)))
            {
                var chain = string.Join(" <- ", hitControl is null ? [] : hitControl.GetSelfAndVisualAncestors().Take(6)
                    .Select(v => $"{v.GetType().Name}({v.Name},{(v as Control)?.Classes.ToString()})"));
                throw new Exception($"A real pointer press on the pane title would miss the editor trigger: hit={chain}; border={inlineTitleButton.Bounds}; point={titlePoint}.");
            }
            checks.Add("Pointer hit-testing reaches the pane title editor trigger");
            checks.Add("Pane right-click menu exposes rename, split, restart and close");
            checks.Add("Split pane title is editable and the window title shows folder and workspace");
            // Replay can wrap differently after a split. Join only soft continuations.
            bool ReplayContainsMarker()
            {
                var buffer = _terminals[a.Id].Terminal.Buffer;
                var logical = new System.Text.StringBuilder();
                for (int row = 0; row < buffer.Length; row++)
                {
                    var line = buffer.GetLine(row);
                    if (line is null || !line.IsWrapped) logical.Clear();
                    if (line is null) continue;
                    logical.Append(line.TranslateToString(trimRight: true));
                    if (logical.ToString().Contains("WB_UI_NATIVE_OK_你好", StringComparison.Ordinal)) return true;
                }
                return false;
            }
            try { await UntilAsync(() => Task.FromResult(ReplayContainsMarker())); }
            catch (TimeoutException)
            {
                var replay = ReadTerminalBufferText(a.Id);
                var fragments = System.Text.RegularExpressions.Regex.Matches(replay, @"WB_UI_NATIVE_[OK_你好\s']{0,14}");
                File.WriteAllLines(Path.Combine(output, "replay-markers.txt"), fragments.Select(m => m.Value.Replace("\n", "<LF>").Replace("\r", "<CR>")));
                var current = (await ListWindowSessionsAsync()).SingleOrDefault(session => session.Id == a.Id);
                throw new Exception($"Replay marker missing: original PID={a.Pid}, current PID={current?.Pid}, state={current?.State}, chars={replay.Length}, prefix={replay.Contains("WB_UI_NATIVE_")}, Chinese={replay.Contains("你好")}, later output={replay.Contains("KITTY_LEFT_ON")}.");
            }
            checks.Add("Terminal replay recovered output after view recreation");

            await SelectSessionAsync(c);
            SaveLayout(); var restored = _store.LoadLayout();
            if(restored.SelectedSessionId != c.Id || !PaneLayout.SessionIds(restored.Panes).SequenceEqual(ids)) throw new Exception("Layout persistence failed.");
            checks.Add("Recursive pane tree and active session persisted");

            RenderNavigation(); C<Border>("Inspector").IsVisible = true;
            await Task.Delay(700);
            using(var bitmap = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width,(int)Bounds.Height)))
            { bitmap.Render(this); bitmap.Save(Path.Combine(output,"desktop-dark.png"), PngBitmapEncoderOptions.Default); }
            _settings.Theme = "light"; await ApplyThemeAsync(); await Task.Delay(500);
            if (Application.Current!.Resources["SurfaceContainer"] is not SolidColorBrush lightSurface
                || lightSurface.Color != Token(SharedTokenKey.ColorBgContainer, Colors.Transparent))
                throw new Exception("Window surfaces kept the dark-theme colour after switching to light.");
            using(var lightBitmap = new RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width,(int)Bounds.Height)))
            { lightBitmap.Render(this); lightBitmap.Save(Path.Combine(output,"desktop-light.png"), PngBitmapEncoderOptions.Default); }
            _settings.Theme = "dark"; await ApplyThemeAsync(); await Task.Delay(500); checks.Add("Light and dark themes applied");
            var shellId = OperatingSystem.IsWindows() ? "cmd" : "sh";
            _settings.DefaultShell = shellId; SaveSettings();
            var workspacesBeforeTerminal = SidebarWorkspaceRows();
            var panesBeforeTerminal = PaneLayout.SessionIds(_layout.Panes).Count();
            await ExecuteShortcutAsync("terminal.new");
            var cmd = Session ?? throw new InvalidOperationException("Ctrl+Shift+T did not create a shell."); created.Add(cmd.Id);
            var expectedDefaultShell = OperatingSystem.IsWindows() ? "cmd.exe" : "sh";
            if (!Path.GetFileName(cmd.Executable).Equals(expectedDefaultShell, StringComparison.OrdinalIgnoreCase)
                || _store.LoadSettings().DefaultShell != shellId)
                throw new Exception($"Default shell setting did not persist or launch. expected={expectedDefaultShell} actual={cmd.Executable}");
            if (SidebarWorkspaceRows() != workspacesBeforeTerminal
                || PaneLayout.SessionIds(_layout.Panes).Count() != panesBeforeTerminal + 1)
                throw new Exception("A new terminal added a workspace node instead of a pane in the current workspace.");
            if (C<Grid>("TerminalArea").GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .Any(button => button.Content?.ToString() == "重启"))
                throw new Exception("Pane headers still expose a frequent restart button.");
            checks.Add("Ctrl+Shift+T adds a pane of the current workspace and pane headers have no restart button");

            if (_settings.ShowSidebarTerminals || SidebarTerminalsShown())
                throw new Exception("Terminal nodes under workspaces must stay hidden by default.");
            if (SidebarWorkspaceRows() != _layout.WorkspaceTabs.Count)
                throw new Exception($"Sidebar workspace nodes ({SidebarWorkspaceRows()}) do not mirror the {_layout.WorkspaceTabs.Count} workspace tabs.");
            bool ChevronShown() => SidebarDescendants().OfType<Avalonia.Controls.Button>()
                .Any(button => button.Classes.Contains("workspace-toggle") && button.IsVisible);
            if (ChevronShown()) throw new Exception("A collapse chevron is shown while terminal nodes are hidden.");
            _settings.ShowSidebarTerminals = true; RenderNavigation();
            if (!SidebarTerminalsShown()) throw new Exception("Enabling sidebar terminal nodes did not render them.");
            if (SidebarDescendants().OfType<Avalonia.Controls.Button>().Count(button => button.Classes.Contains("workspace-toggle") && button.IsVisible) != SidebarWorkspaceRows())
                throw new Exception("Each workspace with terminal nodes should expose exactly one collapse chevron.");
            _settings.ShowSidebarTerminals = false; RenderNavigation();
            if (SidebarTerminalsShown()) throw new Exception("Disabling sidebar terminal nodes did not hide them again.");
            if (ChevronShown()) throw new Exception("Collapse chevrons remained after hiding terminal nodes.");
            checks.Add("Sidebar lists each workspace once, hides terminal nodes by default and shows them when enabled");
            await ApplyWorkspaceRenameAsync(firstWorkspace, "重命名的工作区");
            if (C<TextBox>("WorkspaceTitleEdit").Text != "重命名的工作区"
                || !(Title ?? "").Contains("重命名的工作区", StringComparison.Ordinal)
                || _store.LoadLayout().WorkspaceTabs.All(workspace => workspace.Name != "重命名的工作区"))
                throw new Exception("Renaming a workspace did not update the title bar and persisted layout.");
            if (!SidebarDescendants().OfType<Avalonia.Controls.Button>()
                .Any(button => button.Content is Grid row && row.Children.OfType<TextBlock>().Any(text => (text.Text ?? "").Contains("重命名的工作区", StringComparison.Ordinal))))
                throw new Exception("Renaming a workspace did not update its sidebar node.");
            checks.Add("Workspace rename updates the title bar, sidebar node and persisted layout");
            // Real mouse and keyboard input takes over the desktop for a second and would swallow anything the
            // person at the machine types meanwhile, so it runs only on request: verify-ui.ps1 -RealInput.
            if (Environment.GetEnvironmentVariable("TERMFOLD_VERIFY_REAL_INPUT") == "1")
            {
                if (await ProbeProjectRenameWithRealInputAsync(project.Id) is { } keyProblem)
                    throw new Exception($"Editing keys do not reach the project alias field: {keyProblem}");
                checks.Add("A click into a dialog's name field leaves arrows, Backspace and Delete working (real input)");
            }
            await VerifyProjectRenameThroughMenuAsync(project.Id, "项目别名验证");
            await VerifyProjectRenameThroughMenuAsync(project.Id, project.Name);
            checks.Add("Project rename from the sidebar menu updates the sidebar node and the saved project");
            var cmdName = cmd.Name;
            await CloseSessionAsync(cmd.Id);
            await UntilAsync(() => Task.FromResult(!_sessions.Any(session => session.Id == cmd.Id)
                && !PaneLayout.SessionIds(_layout.Panes).Contains(cmd.Id)));
            if (SidebarWorkspaceRows() != workspacesBeforeTerminal)
                throw new Exception("Closing a pane changed the workspace node count.");
            if (SidebarDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && (text.Text ?? "").Contains(cmdName, StringComparison.Ordinal)))
                throw new Exception("Closing a session failed to remove its sidebar node.");
            checks.Add("Closing a terminal pane ends its process and removes it from the tree, tab and sidebar");
            _settings.DefaultShell = OperatingSystem.IsWindows() ? "powershell" : "bash"; SaveSettings();
            await _client.RenameAsync(a.Id,"重命名验证"); await RefreshAsync();
            if(!_sessions.Any(s => s.Id == a.Id && s.Name == "重命名验证")) throw new Exception("Session rename failed.");
            checks.Add("Renamed session reflected in navigation");

            var testShell = OperatingSystem.IsWindows() ? "pwsh.exe" : "/bin/bash";
            var exiting = await _client.CreateAsync(new LaunchSpec { Name = "退出自动关闭验证", ProjectId = project.Id, Executable = testShell,
                Arguments = OperatingSystem.IsWindows() ? ["-NoLogo", "-NoProfile"] : [], WorkingDirectory = project.Directory });
            created.Add(exiting.Id);
            _layout.SelectedSessionId = exiting.Id; _layout.Panes = PaneLayout.Single(exiting.Id); _layout.SecondarySessionId = null; SaveLayout();
            await RefreshAsync();
            await UntilAsync(() => Task.FromResult(_terminals.ContainsKey(exiting.Id)));
            await _terminals[exiting.Id].SendInputAsync("exit\r");
            await UntilAsync(async () => !_sessions.Any(session => session.Id == exiting.Id)
                && !(await _client.ListAsync()).Any(session => session.Id == exiting.Id)
                && !PaneLayout.SessionIds(_layout.Panes).Contains(exiting.Id) && !_terminals.ContainsKey(exiting.Id));
            if(SidebarDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && (block.Text ?? "").Contains("退出自动关闭验证", StringComparison.Ordinal)))
                throw new Exception("Exited session remained in the project sidebar.");
            checks.Add("Typing exit closes its pane and removes the session from sidebar and persisted host history");
            var failed = await _client.CreateAsync(new LaunchSpec { Name = "失败退出保留验证", ProjectId = project.Id, Executable = testShell,
                Arguments = OperatingSystem.IsWindows() ? ["-NoLogo", "-NoProfile"] : [], WorkingDirectory = project.Directory });
            created.Add(failed.Id); _sessions = await ListWindowSessionsAsync(); await SelectSessionAsync(failed);
            await _terminals[failed.Id].SendInputAsync(OperatingSystem.IsWindows()
                ? "Write-Output ('WB_' + 'FAILURE_DETAIL'); exit 7\r" : "printf '%s%s\\n' WB_ FAILURE_DETAIL; exit 7\r");
            await UntilAsync(async () => { await RefreshAsync(); return _sessions.Any(s => s.Id == failed.Id && s.State == "exited"); });
            if (!PaneLayout.SessionIds(_layout.Panes).Contains(failed.Id) || !_terminals.ContainsKey(failed.Id)
                || await _terminals[failed.Id].FindInBufferAsync("WB_FAILURE_DETAIL") == 0)
                throw new Exception("A failed process lost its pane or error output.");
            checks.Add("Nonzero exit retains pane and terminal output with graceful close policy");
            await CloseSessionAsync(failed.Id);

            await VerifyErrorExplainFillAsync(project, testShell, created);
            checks.Add("Error diagnosis masks credentials in the prompt and fills in one command line without running it");
            VerifySftpMetricsResume();
            checks.Add("Hiding the SFTP panel stops its host metrics and showing it again resumes them");

            await CreateShellAsync(newWorkspace: true); created.Add(Session!.Id);
            await CreateShellAsync("vertical"); created.Add(Session!.Id);
            await CreateShellAsync("horizontal"); created.Add(Session!.Id);
            var beforeRecovery = PaneLayout.SessionIds(_layout.Panes).Select(id => _sessions.First(s => s.Id == id)).ToArray();
            var savedTree = JsonSerializer.Serialize(_layout.Panes, DesktopJsonContext.Instance.PaneNode);
            SaveLayout();
            await Task.Delay(1200); // Allow the host's debounced state snapshot to reach disk before a crash.
            var hostInfo = await _client.GetHostInfoAsync();
            using (var host = Process.GetProcessById(hostInfo.ProcessId)) { host.Kill(true); await host.WaitForExitAsync(); }
            foreach (var id in _terminals.Keys.ToArray()) ReleaseTerminal(id);
            await _client.EnsureHostAsync(); _hostConnected = true;
            _layout = _store.LoadLayout(); _sessions = await ListWindowSessionsAsync();
            RestoreRunningWorkspaces(); RestoreWorkspaceSnapshot(project.Id); _workspaceKey = "";
            await RefreshAsync();
            if (JsonSerializer.Serialize(_layout.Panes, DesktopJsonContext.Instance.PaneNode) != savedTree
                || beforeRecovery.Any(old => !_sessions.Any(s => s.Id == old.Id && s.Name == old.Name
                    && s.WorkingDirectory == old.WorkingDirectory && s.RestoredFromState && s.State == "exited")))
                throw new Exception($"Host crash recovery mismatch. ExpectedTree={savedTree}; ActualTree={JsonSerializer.Serialize(_layout.Panes, DesktopJsonContext.Instance.PaneNode)}; Expected={string.Join(";", beforeRecovery.Select(s => $"{s.Id},{s.Name},{s.WorkingDirectory}"))}; Actual={string.Join(";", _sessions.Select(s => $"{s.Id},{s.Name},{s.WorkingDirectory},{s.State},{s.RestoredFromState}"))}");
            // Real key routing in a restored pane: the pane-level "Enter restarts / Escape closes"
            // handler tunnels before the inline title editor and used to steal both keys, so renaming
            // a restored (exited) terminal restarted or closed it instead of committing the name.
            var renameId = PaneLayout.SessionIds(_layout.Panes).First();
            if (!_paneTitles.TryGetValue(renameId, out var restoredEditor))
                throw new Exception("A restored pane did not render an inline title editor.");
            BeginPaneTitleEdit(renameId);
            if (!restoredEditor.IsVisible) throw new Exception("Inline rename did not open in a restored pane.");
            restoredEditor.Text = "崩溃恢复后就地改名";
            restoredEditor.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
            await Task.Delay(1500);
            var committed = (await _client.ListAsync()).FirstOrDefault(s => s.Id == renameId);
            if (committed is null || committed.Name != "崩溃恢复后就地改名" || committed.State != "exited" || committed.Pid != 0)
                throw new Exception($"Enter in the inline title editor did not commit in place. name={committed?.Name}; state={committed?.State}; pid={committed?.Pid}");
            if (!_paneTitles.TryGetValue(renameId, out var escapeEditor))
                throw new Exception("The renamed pane did not re-render its inline title editor.");
            BeginPaneTitleEdit(renameId);
            escapeEditor.Text = "不应保存";
            escapeEditor.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
            await Task.Delay(800);
            var cancelled = (await _client.ListAsync()).FirstOrDefault(s => s.Id == renameId);
            if (cancelled is null || cancelled.Name != "崩溃恢复后就地改名")
                throw new Exception($"Escape in the inline title editor closed the restored session instead of cancelling the rename. name={cancelled?.Name}");
            checks.Add("Enter and Escape in a restored pane's inline title editor commit or cancel without restarting or closing it");
            var recoveredWorkspace = WorkspaceLayout.Current(_layout)!;
            await RestartWorkspaceAsync(recoveredWorkspace);
            if (beforeRecovery.Any(old => !_sessions.Any(s => s.Id == old.Id && s.State == "running"
                    && s.WorkingDirectory == old.WorkingDirectory)))
                throw new Exception("Restart all did not restart each restored pane in its saved directory.");
            checks.Add("Host crash preserves three-pane layout, titles and cwd; restart workspace restores all processes");
            for (var i = 0; i < 40 && _notices.Current is not null; i++) { HideNotice(); }
            Notice("自动消失验证");
            if (!C<Alert>("NoticeAlert").IsVisible) throw new Exception("A success notice was not shown.");
            await Task.Delay(6800); // six seconds and the leave motion
            if (C<Alert>("NoticeAlert").IsVisible) throw new Exception($"A success notice did not clear itself. Shown: {_notices.Text}");
            Notice("错误保留验证", true);
            Notice("自动消失验证");
            await Task.Delay(6800);
            if (!C<Alert>("NoticeAlert").IsVisible || _notices.Text != "错误保留验证") throw new Exception($"A message replaced an error. Shown: {_notices.Text}");
            HideNotice();
            checks.Add("Success notices clear themselves while errors stay until dismissed");
            // An agent rewrites its terminal title several times a second, and each update rebuilds the
            // sidebar. Unchanged rows must stay the same controls, so a context menu open on one survives.
            var rowsBefore = NavRows();
            for (var i = 0; i < _sessions.Count; i++) _sessions[i] = _sessions[i] with { OscTitle = $"✳ agent working {i}" };
            RenderNavigation(); RenderNavigation();
            if (!rowsBefore.SequenceEqual(NavRows())) throw new Exception("Rebuilding the sidebar for a title-only change replaced rows.");
            var menuRow = NavRows().OfType<Border>().First(row => row.ContextMenu is not null);
            menuRow.ContextMenu!.Open(menuRow);
            await Task.Delay(300);
            if (!menuRow.ContextMenu.IsOpen) throw new Exception("The sidebar context menu did not open.");
            for (var i = 0; i < 5; i++)
            {
                _sessions[0] = _sessions[0] with { OscTitle = $"✳ agent step {i}" };
                RenderNavigation();
                await Task.Delay(60);
            }
            var stillOpen = menuRow.ContextMenu.IsOpen && NavRows().Contains(menuRow);
            if (!stillOpen) { menuRow.ContextMenu.Close(); throw new Exception("A sidebar context menu closed while an agent updated its title."); }
            // An agent waiting for the user adds attention rows at the top, shifting every row below.
            // Rows are matched by key, so the shifted rows (and the open menu) stay.
            var rowsBeforeAttention = NavRows();
            var blockedIndex = _sessions.FindIndex(s => s.State == SessionStates.Running);
            var originalBlocked = _sessions[blockedIndex];
            _sessions[blockedIndex] = originalBlocked with { AgentState = AgentStates.Blocked };
            RenderNavigation();
            await Task.Delay(100);
            var attentionAdded = NavRows().Count > rowsBeforeAttention.Count;
            var shiftedRowsKept = rowsBeforeAttention.All(NavRows().Contains);
            var openThroughAttention = menuRow.ContextMenu.IsOpen;
            _sessions[blockedIndex] = originalBlocked;
            menuRow.ContextMenu.Close();
            RenderNavigation();
            if (!attentionAdded) throw new Exception("A blocked agent did not add an attention row to the sidebar.");
            if (!shiftedRowsKept) throw new Exception("Rows shifted by a new attention entry were replaced instead of kept.");
            if (!openThroughAttention) throw new Exception("A sidebar context menu closed when an attention entry appeared above it.");
            checks.Add("Sidebar rows survive agent title updates and attention entries appearing above them, so an open context menu stays open");
            // TF-P0-4: verify the active TerminalControl's visual tree exposes a TextInputMethodClient for IME composition.
            var activeTerminal = _terminals.Values.First();
            var imeArgs = new Avalonia.Input.TextInput.TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            foreach (var visual in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(activeTerminal).OfType<InputElement>().Prepend(activeTerminal))
            {
                visual.RaiseEvent(imeArgs);
                if (imeArgs.Client is not null) break;
            }
            if (imeArgs.Client is null)
                throw new Exception("TerminalControl did not expose a TextInputMethodClient for IME composition.");
            _ = imeArgs.Client.CursorRectangle;
            checks.Add("Active terminal pane exposes a TextInputMethodClient with readable CursorRectangle for IME");

            var diagZip = Path.Combine(output, "diagnostics-verify.zip");
            var sentinelInvalid = Path.Combine(Program.DataDirectory, "session-host-state.json.invalid-sentinel");
            File.WriteAllText(sentinelInvalid, "SENSITIVE_ENV_TOKEN=should_never_be_exported");
            var exportedLogs = await DiagnosticsExporter.ExportAsync(diagZip, Program.DataDirectory, AppVersion.Current, "connected", _sessions.Count, _updates.State);
            using (var diagArchive = System.IO.Compression.ZipFile.OpenRead(diagZip))
            {
                var names = diagArchive.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!names.Contains("diagnostics-summary.txt") || exportedLogs == 0 || !names.Any(n => n.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Diagnostics bundle did not include summary and active log files.");
                if (names.Any(n => n.Contains("workbench.db", StringComparison.OrdinalIgnoreCase)
                        || n.Contains("session-host-state", StringComparison.OrdinalIgnoreCase)
                        || n.Contains(".invalid-", StringComparison.OrdinalIgnoreCase)))
                    throw new Exception("Diagnostics bundle leaked excluded database or state files.");
            }
            File.Delete(sentinelInvalid);
            checks.Add("Diagnostics bundle exports active logs and summary while excluding database and state backups");

            // A minimized window stops polling Git and resumes on restore; a timer it did not stop stays stopped.
            var gitWasRunning = _gitTimer.IsEnabled;
            _gitTimer.Start();
            WindowState = WindowState.Minimized;
            await UntilAsync(() => Task.FromResult(!_gitTimer.IsEnabled));
            WindowState = WindowState.Normal;
            await UntilAsync(() => Task.FromResult(_gitTimer.IsEnabled));
            _gitTimer.Stop();
            WindowState = WindowState.Minimized;
            WindowState = WindowState.Normal;
            await Task.Delay(200);
            if (_gitTimer.IsEnabled) throw new Exception("Restoring a window started a Git timer that minimizing had not stopped.");
            if (gitWasRunning) _gitTimer.Start();
            Activate(); FocusActiveTerminal();
            checks.Add("Minimizing pauses Git status polling and restoring resumes it, without starting a timer it did not stop");

            // Regression: tray hide/restore must not re-run InitializeAsync or create duplicate tray icons.
            var trayBeforeHide = _windowsTray;
            Hide();
            SetPolling(false);
            if (_terminals.Count != 0) throw new Exception("SetPolling(false) did not release terminal views while hidden.");
            Show();
            SetPolling(true);
            for (var i = 0; i < 80 && _terminals.Count == 0; i++) await Task.Delay(100);
            if (_terminals.Count == 0) throw new Exception("Terminal views did not re-attach after tray restore.");
            // Re-attached controls get their template (and with it the underlying Terminal) on a later
            // layout pass; checks below read TerminalControl.Terminal, which throws until then.
            for (var i = 0; i < 80 && _terminals.Values.Any(t => !t.GetVisualChildren().Any()); i++) await Task.Delay(100);
            if (_terminals.Values.Any(t => !t.GetVisualChildren().Any()))
                throw new Exception("Re-attached terminal views never applied their template after tray restore.");
            if (!ReferenceEquals(trayBeforeHide, _windowsTray))
                throw new Exception("Restoring from tray created a duplicate WindowsTrayIcon.");
            checks.Add("Tray hide/restore re-attaches terminals without re-running initialization or duplicating tray icons");

            // Regression: TerminalFindBar opens, searches, and closes cleanly.
            var findBar = C<Controls.TerminalFindBar>("TerminalFindBarControl");
            OpenTerminalFind();
            if (!findBar.IsVisible) throw new Exception("Ctrl+F did not open TerminalFindBar.");
            findBar.Close(restoreFocus: true);
            if (findBar.IsVisible) throw new Exception("TerminalFindBar did not hide on Close().");
            checks.Add("TerminalFindBar opens on terminal.search and closes cleanly");

            // Regression: the inline AI command bar opens on its shortcut and Escape dismisses it.
            var aiBar = C<Controls.AiCommandBar>("AiCommandBarControl");
            OpenTerminalAiCommand();
            if (!aiBar.IsVisible) throw new Exception("terminal.ai-command did not open AiCommandBar.");
            aiBar.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
            if (aiBar.IsVisible) throw new Exception("Escape did not close AiCommandBar.");
            checks.Add("AiCommandBar opens on terminal.ai-command and Escape closes it");

            // Regression: Light theme applies readable One Half Light ANSI 16-color palette and MinimumContrastRatio.
            var savedTheme = _settings.Theme;
            _settings.Theme = "light";
            await ApplyThemeAsync();
            var lightPalette = BuildTerminalTheme();
            if (lightPalette.Yellow != "#C18401" || lightPalette.BrightYellow != "#986801"
                || _terminals.Values.First().Terminal.Options.MinimumContrastRatio < 4.49)
                throw new Exception("Light theme did not apply high-contrast ANSI palette and MinimumContrastRatio.");
            _settings.Theme = savedTheme;
            await ApplyThemeAsync();
            checks.Add("Light theme applies readable ANSI 16-color palette and MinimumContrastRatio=4.5");

            // Regression: CjkFontFamily fallback chain and Settings NumericUpDown width/reset.
            var savedCjk = _settings.CjkFontFamily;
            _settings.CjkFontFamily = "Microsoft YaHei UI";
            if (!EffectiveTerminalFontFamily().Contains(", Microsoft YaHei UI", StringComparison.Ordinal))
                throw new Exception($"EffectiveTerminalFontFamily did not append CJK fallback: {EffectiveTerminalFontFamily()}");
            _settings.CjkFontFamily = savedCjk;
            var resetDialog = CreateSettingsDialog();
            var numericFields = resetDialog.GetLogicalDescendants()
                .OfType<AtomUI.Desktop.Controls.TabControl>()
                .SelectMany(tc => tc.Items.OfType<AtomUI.Desktop.Controls.TabItem>())
                .SelectMany(t => (t.Content as Avalonia.LogicalTree.ILogical)?.GetLogicalDescendants() ?? [])
                .OfType<AtomUI.Desktop.Controls.Form>()
                .SelectMany(f => f.Items.OfType<AtomUI.Desktop.Controls.FormItem>())
                .Select(fi => fi.Content)
                .OfType<AtomUI.Desktop.Controls.NumericUpDown>()
                .ToList();
            if (numericFields.Count < 2 || numericFields.Any(n => n.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Stretch))
                throw new Exception($"Settings dialog NumericUpDown controls are missing or not horizontally stretched (found {numericFields.Count}).");
            checks.Add("CJK fallback font chain and stretched Settings NumericUpDown controls verified");

            // Oh My Posh / Nerd Font icons resolve in the effective font chain, as the renderer looks them up,
            // on every machine: the app ships a Nerd Font, so this holds with none installed too.
            var effectiveChain = EffectiveTerminalFontFamily();
            var chainNames = new Avalonia.Media.FontFamily(effectiveChain).FamilyNames;
            {
                // Powerline, Font Awesome, Codicons, Octicons, Seti, Material Design, Windows logo.
                int[] ompCodePoints = [0xE0A0, 0xE0B0, 0xE0B4, 0xE0B6, 0xF07C, 0xF00D, 0xEA83, 0xF408, 0xE5FF, 0xF0A0B, 0xE62A];
                foreach (var cp in ompCodePoints)
                {
                    var foundGlyph = false;
                    foreach (var fname in chainNames)
                    {
                        if (Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(
                                new Avalonia.Media.Typeface(Iciclecreek.Terminal.TerminalView.ResolveChainFamily(fname)), out var gt)
                            && gt.CharacterToGlyphMap.TryGetGlyph(cp, out var g) && g != 0)
                        {
                            foundGlyph = true;
                            break;
                        }
                    }
                    if (!foundGlyph)
                        throw new Exception($"Oh My Posh glyph U+{cp:X4} did not resolve in font chain: {effectiveChain}");
                }
                // On a machine without any Nerd Font only the bundled one is left: it alone must cover them.
                if (!Avalonia.Media.FontManager.Current.TryGetGlyphTypeface(
                        new Avalonia.Media.Typeface(Iciclecreek.Terminal.TerminalView.ResolveChainFamily(BundledSymbolFont)), out var bundled)
                    || !string.Equals(bundled.FamilyName, BundledSymbolFont, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"The bundled Nerd Font did not load (got {bundled?.FamilyName ?? "nothing"}).");
                var bundledMissing = ompCodePoints.Where(cp => !bundled.CharacterToGlyphMap.TryGetGlyph(cp, out var g) || g == 0).ToList();
                if (bundledMissing.Count > 0)
                    throw new Exception("The bundled Nerd Font lacks " + string.Join(", ", bundledMissing.Select(cp => $"U+{cp:X4}")));
                checks.Add($"Oh My Posh Nerd Font glyphs verified in font chain ({effectiveChain}) and in the bundled font alone");
            }

            // Regression: UpdateDownloadWindow hide + re-open reuses the same instance instead of leaking hidden windows.
            ShowDownloadWindow();
            var firstDownloadWindow = _downloadWindow ?? throw new Exception("ShowDownloadWindow did not create window.");
            firstDownloadWindow.Hide();
            ShowDownloadWindow();
            if (!ReferenceEquals(firstDownloadWindow, _downloadWindow) || !_downloadWindow.IsVisible)
                throw new Exception("Re-opening a hidden UpdateDownloadWindow leaked a second window instance.");
            HideDownloadWindow();
            checks.Add("UpdateDownloadWindow reuses hidden instance on re-open without leaking windows");

            // Regression: URL safety filter, DragDrop path quoting, ShellDiscovery, TerminalPalettes, Buffer export, and Pane Zoom.
            if (!IsSafeExternalUrl("https://github.com/AtomUICommunity/TermFold", out _)
                || IsSafeExternalUrl("file:///C:/Windows/System32/cmd.exe", out _)
                || IsSafeExternalUrl("javascript:alert(1)", out _))
                throw new Exception("External URL safety filter failed.");
            var quotedPaths = FormatDroppedPaths(["C:\\simple\\a.txt", "C:\\my folder\\b.txt"]);
            if (quotedPaths != "C:\\simple\\a.txt \"C:\\my folder\\b.txt\"")
                throw new Exception($"FormatDroppedPaths produced unexpected output: {quotedPaths}");
            var discoveredProfiles = ShellDiscovery.Discover();
            if (discoveredProfiles.Count == 0)
                throw new Exception("ShellDiscovery returned no shell profiles.");
            if (TerminalPalettes.Resolve("dracula", false).Background != "#282A36"
                || TerminalPalettes.Resolve("tokyo-night", false).Background != "#1A1B26"
                || TerminalPalettes.Resolve("catppuccin-mocha", false).Background != "#1E1E2E")
                throw new Exception("TerminalPalettes did not resolve curated schemes.");
            var bufferText = ReadTerminalBufferText(_terminals.Keys.First());
            if (string.IsNullOrWhiteSpace(bufferText))
                throw new Exception("ReadTerminalBufferText returned empty content for a live terminal.");
            checks.Add("URL safety filter, drag-drop quoting, Shell/WSL/SSH discovery, terminal color schemes, and buffer export verified");

            // Regression: DefaultShell supports custom/discovered tools, ProjectFilter keeps text on Enter & matches workspace names, and Broadcast input forwards to siblings.
            var shellChoices = BuildDefaultShellChoices();
            if (shellChoices.Count < 2)
                throw new Exception("BuildDefaultShellChoices returned fewer than 2 shell choices.");
            var savedDefaultShell = _settings.DefaultShell;
            var customTool = new ToolProfile { Id = "custom-cmd-test", Name = "Custom CMD", Executable = "cmd.exe", Arguments = ["/c", "echo", "WB_CUSTOM_SHELL_OK"] };
            _tools.Add(customTool);
            try
            {
                _settings.DefaultShell = customTool.Id;
                SaveSettings();
                if (!string.Equals(ResolveDefaultToolProfile().Id, customTool.Id, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("ResolveDefaultToolProfile did not resolve a custom ToolProfile assigned to DefaultShell.");
            }
            finally
            {
                _tools.Remove(customTool);
                _settings.DefaultShell = savedDefaultShell;
                SaveSettings();
            }
            var filterBox = C<TextBox>("ProjectFilter");
            var targetWorkspace = _layout.WorkspaceTabs.First(w => w.ProjectId == project.Id);
            var originalWsName = targetWorkspace.Name;
            targetWorkspace.Name = "UniqueWorkspaceFilterTarget";
            filterBox.Text = "UniqueWorkspaceFilterTarget";
            RenderNavigation();
            if (C<StackPanel>("ProjectEmptyState").IsVisible)
                throw new Exception("Sidebar project filter did not match renamed workspace name.");
            FilterKeyDown(filterBox, new KeyEventArgs { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent });
            if (filterBox.Text != "UniqueWorkspaceFilterTarget")
                throw new Exception("Pressing Enter in ProjectFilter cleared the filter text.");
            FilterKeyDown(filterBox, new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent });
            targetWorkspace.Name = originalWsName;
            RenderNavigation();

            // Regression: HideSinglePaneHeader hides inline TitleEditor on single-pane mode so F2 falls back instead of focusing an invisible box.
            var savedHideSingle = _settings.HideSinglePaneHeader;
            _settings.HideSinglePaneHeader = true;
            await RenderWorkspaceAsync();
            if (PaneLayout.SessionIds(_layout.Panes).Count() == 1 && _paneTitles.TryGetValue(_layout.SelectedSessionId!, out var hiddenTitleEd) && hiddenTitleEd.IsEffectivelyVisible)
                throw new Exception("HideSinglePaneHeader=true did not hide the single-pane TitleEditor.");
            _settings.HideSinglePaneHeader = savedHideSingle;
            await RenderWorkspaceAsync();

            // Regression: Broadcast input toggle updates status and BroadcastToSiblingPanesAsync runs cleanly.
            var wsCountBeforeNew = _layout.WorkspaceTabs.Count;
            await CreateShellAsync(newWorkspace: true);
            created.Add(_layout.SelectedSessionId!);
            if (_layout.WorkspaceTabs.Count != wsCountBeforeNew + 1)
                throw new Exception("CreateShellAsync(newWorkspace: true) did not create a new workspace.");
            ToggleBroadcastInput();
            if (!_broadcastInput) throw new Exception("ToggleBroadcastInput did not enable broadcast mode.");
            await BroadcastToSiblingPanesAsync(_layout.SelectedSessionId!, System.Text.Encoding.UTF8.GetBytes(""));
            var broadcastWorkspace = _layout.SelectedWorkspaceId;
            try
            {
                _layout.SelectedWorkspaceId = Guid.NewGuid().ToString("N");
                ValidateBroadcast();
                if (_broadcastInput || _broadcastTargets.Count != 0)
                    throw new Exception("Workspace change did not disarm broadcast.");
            }
            finally { _layout.SelectedWorkspaceId = broadcastWorkspace; }

            checks.Add("DefaultShell custom tool resolution, sidebar filter, single-pane header auto-hide, newWorkspace, and broadcast toggle verified");

            var missingPath = Path.Combine(output, "retry-" + Guid.NewGuid().ToString("N"));
            var retryRecord = a with { Launch = a.Launch with { WorkingDirectory = missingPath } };
            _recentlyClosed.Insert(0, retryRecord);
            try
            {
                await ReopenLastClosedAsync();
                throw new Exception("Reopening in a missing directory unexpectedly succeeded.");
            }
            catch (TermFold.Sessions.SessionException ex) when (ex.Code == ErrorCodes.InvalidDirectory) { }
            if (_recentlyClosed.FirstOrDefault() != retryRecord) throw new Exception("Failed reopen lost the retry record.");
            Directory.CreateDirectory(missingPath);
            await ReopenLastClosedAsync();
            var retried = Session ?? throw new Exception("Reopen retry left no session selected.");
            created.Add(retried.Id);
            if (_recentlyClosed.Contains(retryRecord) || retried.WorkingDirectory != missingPath)
                throw new Exception("Retry did not consume the correct record.");
            checks.Add("Missing working directory preserves reopen history until successful retry");

            var removedSsh = retried with { Id = Guid.NewGuid().ToString("N"), Executable = "ssh", State = SessionStates.Exited, ExitCode = 255 };
            Notice("ssh-cancel-probe");
            ScheduleSshReconnect(removedSsh);
            if (!_sshReconnectAttempts.ContainsKey(removedSsh.Id)) throw new Exception("Reconnect was never scheduled.");
            await UntilAsync(() => Task.FromResult(!_sshReconnectAttempts.ContainsKey(removedSsh.Id)));
            if (C<AtomUI.Desktop.Controls.Alert>("NoticeAlert").Message?.ToString() != "ssh-cancel-probe")
                throw new Exception("Removed SSH pane generated a reconnect notice.");
            checks.Add("Removed SSH pane cancels pending reconnect without success notice");

            if (int.TryParse(Environment.GetEnvironmentVariable("TERMFOLD_VERIFY_SSH_PORT"), out var port))
            {
                var previousTab = WorkspaceLayout.Current(_layout)!;
                var known = Environment.GetEnvironmentVariable("TERMFOLD_VERIFY_SSH_KNOWN")!;
                var probe = await _client.CreateAsync(new LaunchSpec
                {
                    Name = "SSH loopback", ProjectId = project.Id, WorkingDirectory = project.Directory,
                    Executable = "ssh.exe", Arguments = ["-F", "none", "-T", "-o", "BatchMode=yes",
                        "-o", "IdentityAgent=none", "-o", "IdentitiesOnly=yes", "-o", "IdentityFile=none",
                        "-o", "StrictHostKeyChecking=yes", "-o", "UserKnownHostsFile=" + known.Replace('\\', '/'),
                        "-p", port.ToString(), "fixture@127.0.0.1", "probe"]
                });
                created.Add(probe.Id);
                _sftpDismissedSessionId = probe.Id;
                _sessions = await ListWindowSessionsAsync();
                await SelectSessionAsync(probe);
                var holdReply = Path.Combine(Program.DataDirectory, "verification-host-state.json.hold-restart");
                MainWindow MoveProbe()
                {
                    var tab = _layout.WorkspaceTabs.Single(w => PaneLayout.SessionIds(w.Panes).Contains(probe.Id));
                    var receiver = ((App)Application.Current!).OpenSecondaryWindow(this, workspaceId: tab.Id)
                        ?? throw new Exception("Could not transfer SSH workspace.");
                    receiver._sftpDismissedSessionId = probe.Id;
                    return receiver;
                }
                for (int round = 1; round <= 6; round++)
                {
                    if (round == 4) File.WriteAllText(holdReply, probe.Id);
                    await UntilAsync(async () => (await _client.ReadAsync(probe.Id)).Contains($"CONNECTED_{round}"));
                    if (round == 5)
                    {
                        var moved = MoveProbe();
                        try
                        {
                            await UntilAsync(() => Task.FromResult(moved._connections.ContainsKey(probe.Id)));
                            await RefreshAsync(skipGit: true);
                            if (_sshRetries.ContainsKey(probe.Id) || moved._sshRetries.GetValueOrDefault(probe.Id).Attempts != 2)
                                throw new Exception("SSH retry budget lost on detach.");
                        }
                        finally { moved.Close(); }
                        await UntilAsync(() => Task.FromResult(_sessions.Any(s => s.Id == probe.Id)));
                        if (moved._sshRetries.ContainsKey(probe.Id) || _sshRetries.GetValueOrDefault(probe.Id).Attempts != 2)
                            throw new Exception("SSH retry budget lost on return.");
                        checks.Add("Running SSH session kept two previous retries across workspace detach and return");
                    }
                    await _client.WriteInputAsync(probe.Id, System.Text.Encoding.ASCII.GetBytes("drop\r"));
                    await UntilAsync(async () => (await _client.ListAsync()).Any(s => s.Id == probe.Id && s.State == SessionStates.Exited));
                    var dropped = (await _client.ListAsync()).Single(s => s.Id == probe.Id);
                    File.AppendAllText(Path.Combine(output, "ssh.txt"), $"{round} pid={dropped.Pid} exit={dropped.ExitCode}\n{await _client.ReadAsync(probe.Id)}\n");
                    await RefreshAsync(skipGit: true);
                    if (round == 6)
                    {
                        if (_sshReconnectAttempts.ContainsKey(probe.Id) ||
                            C<AtomUI.Desktop.Controls.Alert>("NoticeAlert").Message?.ToString() != Localization.Strings.T("Ssh.RetryLimit"))
                            throw new Exception("SSH rapid failures exceeded the retry limit.");
                        await CloseSessionAsync(probe.Id);
                        break;
                    }
                    if (!_sshReconnectAttempts.ContainsKey(probe.Id)) throw new Exception("SSH poll missed exit.");
                    if (round is 3 or 4 or 5)
                    {
                        var pending = _sshReconnectAttempts[probe.Id];
                        if (round == 4) await UntilAsync(() => Task.FromResult(File.Exists(holdReply + ".waiting")));
                        var receiver = MoveProbe();
                        try
                        {
                            if (_sshReconnectAttempts.ContainsKey(probe.Id) || receiver._sshReconnectAttempts.GetValueOrDefault(probe.Id) != pending)
                                throw new Exception("Pending retry did not follow SSH workspace.");
                            if (round == 4)
                            {
                                await UntilAsync(() => Task.FromResult(receiver._sessions.Any(s => s.Id == probe.Id &&
                                    s.Pid != dropped.Pid && s.State == SessionStates.Running)));
                                if (!receiver._sshReconnectAttempts.ContainsKey(probe.Id))
                                    throw new Exception("Restart reply escaped the verification barrier.");
                                File.Delete(holdReply + ".waiting");
                            }
                            if (round != 3)
                                await UntilAsync(() => Task.FromResult(!receiver._sshReconnectAttempts.ContainsKey(probe.Id)));
                        }
                        finally
                        {
                            File.Delete(holdReply + ".waiting");
                            receiver.Close();
                        }
                        if (round == 3 && _sshReconnectAttempts.GetValueOrDefault(probe.Id) != pending)
                            throw new Exception("Closing secondary lost the pending SSH retry.");
                        await UntilAsync(() => Task.FromResult(!_sshReconnectAttempts.ContainsKey(probe.Id)));
                        await RefreshAsync(skipGit: true);
                        var live = _sessions.Single(s => s.Id == probe.Id);
                        var budget = _sshRetries.GetValueOrDefault(probe.Id);
                        if (live.State != SessionStates.Running || live.Pid == dropped.Pid ||
                            budget.Process != new RunningProcess(live.Id, live.Pid, live.CreatedAt) || budget.Attempts != round - 2)
                            throw new Exception($"SSH transfer lost retry identity or budget in round {round}.");
                        checks.Add(round switch
                        {
                            3 => "Closing secondary during SSH backoff returned the same pending retry to primary",
                            4 => "Workspace transferred before Host restart reply retained the replacement SSH process and second retry",
                            _ => "Pending SSH backoff completed in the receiving window and preserved the third retry"
                        });
                    }
                    else if (round != 2)
                    {
                        await UntilAsync(() => Task.FromResult(!_sshReconnectAttempts.ContainsKey(probe.Id)));
                        if (!_sessions.Any(s => s.Id == probe.Id && s.Pid != probe.Pid && s.State == SessionStates.Running))
                            throw new Exception("SSH process was not replaced.");
                    }
                    else
                    {
                        Notice("cancel-loopback");
                        await CloseSessionAsync(probe.Id);
                        await UntilAsync(() => Task.FromResult(!_sshReconnectAttempts.ContainsKey(probe.Id)));
                        if ((await _client.ListAsync()).Any(s => s.Id == probe.Id) ||
                            C<AtomUI.Desktop.Controls.Alert>("NoticeAlert").Message?.ToString() == Localization.Strings.T("Ssh.Reconnected"))
                            throw new Exception("Cancelled SSH session returned.");
                        probe = await _client.CreateAsync(probe.Launch with { Id = null });
                        created.Add(probe.Id);
                        _sftpDismissedSessionId = probe.Id;
                        _sessions = await ListWindowSessionsAsync();
                        await SelectSessionAsync(probe);
                    }
                }
                await SelectWorkspaceAsync(previousTab);
                checks.Add("OpenSSH loopback reconnected after transport loss and closing the pane cancelled the second retry; rapid failures stopped after three retries");
                var remote = await _client.CreateAsync(probe.Launch with { Id = null });
                created.Add(remote.Id);
                _sftpDismissedSessionId = remote.Id;
                _sessions = await ListWindowSessionsAsync();
                await SelectSessionAsync(remote);
                var sshWindow = ((App)Application.Current!).OpenSecondaryWindow(this, workspaceId: _layout.SelectedWorkspaceId)
                    ?? throw new Exception("Could not transfer SSH workspace.");
                try
                {
                    sshWindow._sftpDismissedSessionId = remote.Id;
                    sshWindow._pollOnlySession = remote.Id;
                    var ticks = 0;
                    sshWindow._timer.Tick += (_, _) => ticks++;
                    await UntilAsync(() => Task.FromResult(sshWindow._connections.ContainsKey(remote.Id)));
                    await UntilAsync(async () => (await _client.ReadAsync(remote.Id)).Contains("CONNECTED_7"));
                    var elapsed = Stopwatch.StartNew();
                    await _client.WriteInputAsync(remote.Id, "drop\r"u8.ToArray());
                    await UntilAsync(async () => (await _client.ReadAsync(remote.Id)).Contains("CONNECTED_8"), 45);
                    var replacement = sshWindow._sessions.Single(s => s.Id == remote.Id);
                    if (ticks == 0 || replacement.Pid == remote.Pid || !sshWindow._timer.IsEnabled ||
                        _sshReconnectAttempts.ContainsKey(remote.Id) || (await ListWindowSessionsAsync()).Any(s => s.Id == remote.Id))
                        throw new Exception("Secondary SSH reconnect lost ownership.");
                    File.AppendAllText(Path.Combine(output, "ssh.txt"),
                        $"secondary pid={remote.Pid} -> {replacement.Pid} ticks={ticks} elapsed_ms={elapsed.ElapsedMilliseconds}\n");
                    await _client.WriteInputAsync(remote.Id, "drop\r"u8.ToArray());
                    await UntilAsync(async () => (await _client.ListAsync()).Any(s => s.Id == remote.Id && s.ExitCode == 255));
                    var ended = (await _client.ListAsync()).Single(s => s.Id == remote.Id);
                    if (ended.ExitedAt is not { } stopped || stopped < ended.CreatedAt || stopped - ended.CreatedAt >= TimeSpan.FromSeconds(30))
                        throw new Exception("Missing or inconsistent SSH exit timestamp.");
                    sshWindow._settings.ConfirmCloseRunningSessions = false;
                    await sshWindow.CloseSessionAsync(remote.Id);
                    await UntilAsync(() => Task.FromResult(!sshWindow._sshReconnectAttempts.ContainsKey(remote.Id)));
                    if ((await _client.ListAsync()).Any(s => s.Id == remote.Id))
                        throw new Exception("Secondary SSH pane remained after close.");
                    checks.Add("Secondary window recovered SSH without manual refresh and accepted input after reconnect");
                }
                finally { sshWindow._quitting = true; sshWindow.Close(); }
                for (var index = 9; index <= 10; index++)
                {
                    var eof = await _client.CreateAsync(probe.Launch with { Id = null });
                    created.Add(eof.Id);
                    _sftpDismissedSessionId = eof.Id;
                    _sessions = await ListWindowSessionsAsync();
                    await SelectSessionAsync(eof);
                    await UntilAsync(async () => (await _client.ReadAsync(eof.Id)).Contains($"CONNECTED_{index}"));
                    using var process = Process.GetProcessById(eof.Pid);
                    _ = process.Handle; // Retain the native process handle across exit.
                    await _client.WriteInputAsync(eof.Id, "drop\r"u8.ToArray());
                    await UntilAsync(async () => (await _client.ListAsync()).Any(s => s.Id == eof.Id && s.State == SessionStates.Exited));
                    var exit = (await _client.ListAsync()).Single(s => s.Id == eof.Id);
                    File.AppendAllText(Path.Combine(output, "ssh.txt"),
                        $"{index} pid={eof.Pid} host={exit.ExitCode} native={(process.HasExited ? process.ExitCode : (int?)null)}\n");
                    if (!process.HasExited || exit.ExitCode != process.ExitCode || exit.ExitCode is not (-1 or 255))
                        throw new Exception("Host missed the native OpenSSH exit code.");
                    await RefreshAsync(skipGit: true);
                    if (_sshReconnectAttempts.ContainsKey(eof.Id) != (exit.ExitCode == 255))
                        throw new Exception("Incorrect retry decision for EOF without SSH exit-status.");
                    await CloseSessionAsync(eof.Id);
                    await UntilAsync(() => Task.FromResult(!_sshReconnectAttempts.ContainsKey(eof.Id)));
                    checks.Add($"SSH EOF case {index} matched native exit {exit.ExitCode} and applied the retry policy");
                }
                await SelectWorkspaceAsync(previousTab);
            }
            var transferredWorkspace = _layout.SelectedWorkspaceId ?? throw new Exception("Missing workspace before transfer.");
            if (HasTray)
            {
                var beforeHide = RunningProcess.Capture(await _client.ListAsync());
                _settings.CloseToTray = true;
                Close();
                if (IsVisible || _quitting || _timer.IsEnabled || _gitTimer.IsEnabled || _sshChildTimer?.IsEnabled == true || _connections.Count != 0)
                    throw new Exception("Tray close did not hide, pause and detach.");
                SingleInstance.ShowRequested?.Invoke();
                await UntilAsync(() => Task.FromResult(IsVisible && _connections.ContainsKey(retried.Id)));
                if (!_timer.IsEnabled || !_gitTimer.IsEnabled || _sshChildTimer?.IsEnabled == false || !beforeHide.SetEquals(RunningProcess.Capture(await _client.ListAsync())))
                    throw new Exception("Tray restore failed to resume polling with original processes.");
                _settings.CloseToTray = false;
                _timer.Stop();
                _gitTimer.Stop();
                checks.Add("Tray close releases connections and restore reattaches without replacing processes");
            }

            var secondary = ((App)Application.Current!).OpenSecondaryWindow(this, workspaceId: transferredWorkspace)
                ?? throw new Exception("Failed to create secondary window.");
            try
            {
                await UntilAsync(() => Task.FromResult(secondary._connections.ContainsKey(retried.Id)));
                if ((await ListWindowSessionsAsync()).Any(s => s.Id == retried.Id))
                    throw new Exception("Transferred session still visible in primary.");
                _settings.ConfirmCloseRunningSessions = true;
                var beforeCancel = RunningProcess.Capture(await _client.ListAsync());
                var sharedProject = _catalog.Find(secondary._layout.SelectedProjectId)!;
                await RemoveProjectFromListAsync(sharedProject);
                if (_catalog.Find(sharedProject.Id) is null || !beforeCancel.SetEquals(RunningProcess.Capture(await _client.ListAsync())))
                    throw new Exception("Removing a shared project affected another window.");
                checks.Add("Project removal blocked while the other window owns its workspace");
                var pendingQuit = QuitAllAsync();
                await DismissRunningPromptAsync();
                await pendingQuit;
                _settings.ConfirmCloseRunningSessions = false;
                if (_quitting || !beforeCancel.SetEquals(RunningProcess.Capture(await _client.ListAsync())))
                    throw new Exception("Cancelling global exit changed the running processes.");
                checks.Add("Escape cancels the real quit-all prompt and preserves both windows' processes");
                if (await TryShutdownHostAsync(RunningProcess.Capture(await ListWindowSessionsAsync())) != "Recovery.TasksChanged")
                    throw new Exception("Local approval ended another window's process.");
            }
            finally { secondary._quitting = true; secondary.Close(); }
            await UntilAsync(async () => (await ListWindowSessionsAsync()).Any(s => s.Id == retried.Id));
            if (secondary._connections.Count != 0 || secondary._terminals.Count != 0 ||
                SessionWindowClaimTable.ClaimsOf(secondary).Count != 0 || ((App)Application.Current!).Windows.Contains(secondary))
                throw new Exception("Closed window retained live terminal resources or ownership.");
            checks.Add("Secondary claims hide the transferred session, prevent local shutdown and release on close");

            var cycles = int.TryParse(Environment.GetEnvironmentVariable("TERMFOLD_VERIFY_WINDOW_CYCLES"), out var requestedCycles)
                ? Math.Clamp(requestedCycles, 1, 5000) : 3;
            var originalProcesses = RunningProcess.Capture(await _client.ListAsync());
            using var memory = new StreamWriter(Path.Combine(output, "window-cycles.csv"));
            var cycleTime = System.Diagnostics.Stopwatch.StartNew();
            memory.WriteLine("cycle,managed_bytes,private_bytes,handles,elapsed_ms,gen2_collections");
            using var currentProcess = Process.GetCurrentProcess();
            for (var cycle = 1; cycle <= cycles; cycle++)
            {
                var detached = ((App)Application.Current!).OpenSecondaryWindow(this, workspaceId: transferredWorkspace)
                    ?? throw new Exception("Workspace transfer failed.");
                try { await UntilAsync(() => Task.FromResult(detached._connections.ContainsKey(retried.Id))); }
                finally { detached.Close(); }
                await UntilAsync(() => Task.FromResult(_layout.WorkspaceTabs.Any(ws => ws.Id == transferredWorkspace)));
                if (detached._connections.Count != 0 || detached._terminals.Count != 0 ||
                    detached._timer.IsEnabled || detached._gitTimer.IsEnabled || detached._sshChildTimer?.IsEnabled == true ||
                    SessionWindowClaimTable.ClaimsOf(detached).Count != 0 || ((App)Application.Current!).Windows.Contains(detached))
                    throw new Exception($"Cycle {cycle} retained a secondary window resource.");
                await Task.Delay(150);
                var managed = GC.GetTotalMemory(forceFullCollection: false);
                currentProcess.Refresh();
                memory.WriteLine($"{cycle},{managed},{currentProcess.PrivateMemorySize64},{currentProcess.HandleCount},{cycleTime.ElapsedMilliseconds},{GC.CollectionCount(2)}");
                memory.Flush();
            }
            if (!originalProcesses.SetEquals(RunningProcess.Capture(await _client.ListAsync())))
                throw new Exception("Window transfer changed the running processes.");
            checks.Add($"{cycles} repeated window transfers released connections, timers and claims without replacing PTYs");

            var onlyWindow = ((App)Application.Current!).OpenSecondaryWindow(this, workspaceId: transferredWorkspace)
                ?? throw new Exception("Could not isolate secondary window.");
            try
            {
                await UntilAsync(() => Task.FromResult(onlyWindow._connections.ContainsKey(retried.Id)));
                foreach (var local in await ListWindowSessionsAsync())
                    await _client.CloseConfirmedAsync(local.Id, local);
                await RefreshAsync(skipGit: true);
                var remaining = RunningProcess.Capture(await _client.ListAsync());
                if ((await ListWindowSessionsAsync()).Count != 0 || !remaining.Any(p => p.Id == retried.Id))
                    throw new Exception("Primary window did not empty.");
                _settings.ConfirmCloseRunningSessions = true;
                var emptyQuit = QuitAllAsync();
                await DismissRunningPromptAsync();
                await emptyQuit;
                if (_quitting || !remaining.SetEquals(RunningProcess.Capture(await _client.ListAsync())))
                    throw new Exception("Empty window did not preserve the secondary process.");
                checks.Add("Empty primary confirms quit-all and Escape preserves the secondary process");

                Notice("与错误同时出现的消息"); // The bar shows it below the error, which must stay readable.
                var staleQuit = QuitAllAsync();
                var prompt = await RunningPromptAsync();
                var late = await _client.CreateAsync(new LaunchSpec
                {
                    ProjectId = project.Id, Name = "Started during confirmation",
                    WorkingDirectory = project.Directory, Executable = "pwsh.exe", Arguments = ["-NoProfile", "-NoLogo"]
                });
                created.Add(late.Id);
                remaining.Add(new RunningProcess(late.Id, late.Pid, late.CreatedAt));
                var approve = prompt.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Button>().Single(b => b.IsDefault);
                approve.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                await staleQuit.WaitAsync(TimeSpan.FromSeconds(8));
                if (_quitting || !remaining.SetEquals(RunningProcess.Capture(await _client.ListAsync())))
                    throw new Exception("A stale approval did not preserve both processes.");
                var explained = C<AtomUI.Desktop.Controls.Alert>("NoticeAlert").Message?.ToString() ?? "";
                if (explained.Split('\n')[0] != Localization.Strings.T("Recovery.TasksChanged"))
                    throw new Exception($"A stale approval did not explain the change. Shown: {explained}");
                var retryQuit = QuitAllAsync();
                var retryPrompt = await RunningPromptAsync();
                if (!retryPrompt.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>()
                    .Any(t => t.Text == Localization.Strings.F("Recovery.CloseRunningNote", remaining.Count)))
                    throw new Exception("Retry prompt did not include the newly started process.");
                await DismissRunningPromptAsync();
                await retryQuit;
                checks.Add("New process during quit confirmation prevents shutdown and retry counts both processes");
            }
            finally { onlyWindow._quitting = true; onlyWindow.Close(); }

            // The update flow stops the host before the installer replaces host binaries; without it the
            // installer has to ask again (or fails on a locked file). Run last: it ends the isolated host.
            var hostBeforeInstall = _client.HostProcessId;
            hostStoppedForUpdate = await TryShutdownHostAsync(RunningProcess.Capture(await _client.ListAsync())) is null;
            if (!hostStoppedForUpdate)
                throw new Exception("The update flow could not stop the background host.");
            if (hostBeforeInstall is int staleHostPid)
            {
                var stillRunning = false;
                try { using var staleHost = Process.GetProcessById(staleHostPid); stillRunning = !staleHost.HasExited; }
                catch (ArgumentException) { }
                if (stillRunning) throw new Exception($"The background host (pid {staleHostPid}) is still running after the update shutdown.");
            }
            checks.Add("Update install stops the background host before opening the installer");
            File.WriteAllText(Path.Combine(output,"ui-result.json"),JsonSerializer.Serialize(new UiVerificationResult(true, checks), DesktopJsonContext.Instance.UiVerificationResult));
        }
        catch(Exception ex)
        { File.WriteAllText(Path.Combine(output,"ui-result.json"),JsonSerializer.Serialize(new UiVerificationResult(false, checks, ex.ToString()), DesktopJsonContext.Instance.UiVerificationResult)); Environment.ExitCode = 1; }
        finally
        {
            if (!hostStoppedForUpdate)
            {
                foreach(var id in created) { try { await _client.StopAsync(id); } catch { } }
            }
            var hostPid = _client.HostProcessId;
            Quit();
            if(hostPid is > 0) { try { Process.GetProcessById(hostPid.Value).Kill(true); } catch { } }
        }
    }
    private async Task DismissRunningPromptAsync() =>
        (await RunningPromptAsync()).RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });

    private async Task<FormDialog> RunningPromptAsync()
    {
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            throw new Exception("Verification requires a desktop lifetime.");
        var title = Localization.Strings.T("Recovery.CloseRunningTitle");
        await UntilAsync(() => Task.FromResult(desktop.Windows.OfType<FormDialog>().Any(w => w.Title == title)));
        return desktop.Windows.OfType<FormDialog>().Single(w => w.Title == title);
    }

    private static async Task RunGitAsync(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = workingDirectory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start git for UI verification.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}{output}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out PixelPoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PixelPoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    /// <summary>
    /// Opens the project alias dialog with real OS input (right-click the sidebar name, click the menu item)
    /// and then presses End and Backspace for real. Editing keys reach a field only through its window's
    /// keyboard focus, which raised events cannot show: typed text came through the IME while arrows,
    /// Backspace and Delete did nothing. Returns a description of what went wrong, or null.
    /// </summary>
    private async Task<string?> ProbeProjectRenameWithRealInputAsync(string projectId)
    {
        if (!OperatingSystem.IsWindows()) return null;
        RenderNavigation();
        var row = ProjectRowControl(projectId)
            ?? throw new Exception("The project has no sidebar row.");
        var nameButton = row.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Button>().First(b => b.Content is DockPanel);
        GetCursorPos(out var savedCursor);
        var ownWindows = new HashSet<IntPtr>();
        void Click(Visual target, bool right)
        {
            var at = target.PointToScreen(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2));
            // Never click into another application: only when one of this app's windows is under the point.
            var hit = GetAncestor(WindowFromPoint(at), 2);
            if (TopLevel.GetTopLevel(target)?.TryGetPlatformHandle()?.Handle is { } own) ownWindows.Add(own);
            if (!ownWindows.Contains(hit) && !ownWindows.Contains(WindowFromPoint(at)))
                throw new Exception($"Another window covers the click point {at}; no click was sent.");
            SetCursorPos(at.X, at.Y);
            mouse_event(right ? 0x0008u : 0x0002u, 0, 0, 0, UIntPtr.Zero);
            mouse_event(right ? 0x0010u : 0x0004u, 0, 0, 0, UIntPtr.Zero);
        }
        void Press(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); }
        var wasTopmost = Topmost;
        try
        {
            Topmost = true;
            Activate();
            await Task.Delay(300);
            if (TryGetPlatformHandle()?.Handle is { } mainHandle) ownWindows.Add(mainHandle);
            Click(nameButton, right: true);
            await UntilAsync(() => Task.FromResult(row.ContextMenu!.IsOpen));
            await Task.Delay(400);
            var renameItem = row.ContextMenu!.Items.OfType<MenuItem>().First(item => ReferenceEquals(item.Command, (row.DataContext as ViewModels.ProjectRow)?.RenameCommand));
            Click(renameItem, right: false);
            FormDialog? dialog = null;
            await UntilAsync(() => Task.FromResult((dialog = (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
                .Windows.OfType<FormDialog>().FirstOrDefault(w => w.Title == Localization.Strings.T("Project.RenameTitle") && w.IsVisible)) is not null));
            await Task.Delay(800);
            try
            {
                ArgumentNullException.ThrowIfNull(dialog);
                var input = dialog.GetVisualDescendants().OfType<Avalonia.Controls.TextBox>().First(box => box.IsEffectivelyVisible);
                var state = $"dialogActive={dialog.IsActive}; inputFocused={input.IsFocused}; dialogFocus={dialog.FocusManager?.GetFocusedElement()?.GetType().Name ?? "null"}; mainFocus={FocusManager?.GetFocusedElement()?.GetType().Name ?? "null"}";
                if (GetForegroundWindow() != dialog.TryGetPlatformHandle()?.Handle)
                    return $"the alias dialog is not the foreground window, so no key was sent ({state})";
                // Click into the field first, as a user does: the click used to focus the field's frame.
                if (dialog.TryGetPlatformHandle()?.Handle is { } dialogHandle) ownWindows.Add(dialogHandle);
                Click(input, right: false);
                await Task.Delay(300);
                state += $"; afterClick={dialog.FocusManager?.GetFocusedElement()?.GetType().Name ?? "null"}";
                var before = input.Text ?? "";
                Press(0x23); // End
                Press(0x08); // Backspace
                await Task.Delay(300);
                var after = input.Text ?? "";
                return after == before[..^1] ? null : $"End + Backspace left the name as \"{after}\" (was \"{before}\"; {state})";
            }
            finally { dialog?.Close(false); }
        }
        finally { SetCursorPos(savedCursor.X, savedCursor.Y); Topmost = wasTopmost; }
    }

    /// <summary>
    /// Renames a project the way a user does: the sidebar row's context menu, the alias dialog, Save. Then
    /// checks the sidebar row and the saved profile carry the new name.
    /// </summary>
    private async Task VerifyProjectRenameThroughMenuAsync(string projectId, string newName)
    {
        RenderNavigation();
        Control? ProjectRow() => ProjectRowControl(projectId);
        var row = ProjectRow() ?? throw new Exception("The project has no sidebar row.");
        // A right-click on the name lands on the row's button: it takes focus first, then opens its own menu,
        // which remembers that focus and gives it back when it closes.
        var nameButton = row.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Button>().FirstOrDefault(b => b.Content is DockPanel)
            ?? throw new Exception("The project sidebar row has no name button.");
        var menu = row.ContextMenu ?? throw new Exception("The project sidebar row has no context menu.");
        nameButton.Focus(NavigationMethod.Pointer);
        await Task.Delay(100);
        // As a real click does: the menu is open, the item's Click runs, and only then does the menu close.
        // The menu's items are bound to the row once it opens, so the item is looked up after that.
        menu.Open(row);
        await Task.Delay(300);
        var renameItem = menu.Items.OfType<MenuItem>().FirstOrDefault(item => ReferenceEquals(item.Command, (row.DataContext as ViewModels.ProjectRow)?.RenameCommand))
            ?? throw new Exception("The project context menu has no rename item.");
        renameItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        FormDialog? dialog = null;
        await UntilAsync(() => Task.FromResult((dialog = (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
            .Windows.OfType<FormDialog>().FirstOrDefault(w => w.Title == Localization.Strings.T("Project.RenameTitle") && w.IsVisible)) is not null));
        await Task.Delay(600);
        ArgumentNullException.ThrowIfNull(dialog);
        var input = dialog.GetVisualDescendants().OfType<Avalonia.Controls.TextBox>().FirstOrDefault(box => box.IsEffectivelyVisible)
            ?? throw new Exception("The project rename dialog has no name field.");
        // Arrow keys, Backspace and Delete reach only the focused control of the active window. Typed text
        // still arrives through the IME without it, which is how this broke unnoticed.
        var focused = dialog.FocusManager?.GetFocusedElement();
        if (!dialog.IsActive || !input.IsFocused || !ReferenceEquals(focused, input))
            throw new Exception($"The project rename field does not have keyboard focus after the menu closes. dialogActive={dialog.IsActive}; inputFocused={input.IsFocused}; focused={focused?.GetType().Name ?? "null"}; mainFocused={FocusManager?.GetFocusedElement()?.GetType().Name ?? "null"}");
        input.Text = newName;
        var save = dialog!.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.Button>().FirstOrDefault(button => button.ButtonType == ButtonType.Primary)
            ?? throw new Exception("The project rename dialog has no Save button.");
        save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        await UntilAsync(() => Task.FromResult(!dialog.IsVisible));
        await Task.Delay(200);
        var saved = _store.LoadProjects().FirstOrDefault(p => p.Id == projectId);
        if (saved?.Name != newName)
            throw new Exception($"Project rename was not saved. expected={newName}; saved={saved?.Name}");
        if (_projects.FirstOrDefault(p => p.Id == projectId)?.Name != newName)
            throw new Exception("Project rename did not update the in-memory project list.");
        var shown = ProjectRow()?.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToList() ?? [];
        if (!shown.Contains(newName))
            throw new Exception($"Project rename did not update the sidebar row. expected={newName}; shown={string.Join(" | ", shown)}");
    }

    /// <summary>The sidebar's row controls on screen, top to bottom, after a layout pass.</summary>
    private List<Control> NavRows()
    {
        var list = C<ItemsControl>("ProjectList");
        list.UpdateLayout();
        return list.GetRealizedContainers().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Select(c => c.Child).OfType<Control>().ToList();
    }

    private IEnumerable<Visual> SidebarDescendants()
    {
        C<ItemsControl>("ProjectList").UpdateLayout();
        return C<ItemsControl>("ProjectList").GetVisualDescendants();
    }

    private Control? ProjectRowControl(string projectId) =>
        NavRows().FirstOrDefault(row => row.DataContext is ViewModels.ProjectRow project && project.ProjectId == projectId);

    /// <summary>Types into whatever has the keyboard focus and checks which terminal got it; the selection alone can differ.</summary>
    private async Task VerifyFocusedInputAsync(string id)
    {
        await Task.Delay(150); // focus moves at Loaded priority
        var focused = FocusManager?.GetFocusedElement() as InputElement ?? throw new Exception("Nothing has the keyboard focus.");
        var marker = "k" + Guid.NewGuid().ToString("N")[..8];
        focused.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = focused, Text = marker });
        try { await UntilAsync(async () => (await _client.ReadAsync(id)).Contains(marker), 8); }
        catch (TimeoutException) { throw new Exception($"Typed text did not reach the selected terminal {id}; the focus is on {focused.GetType().Name}."); }
        foreach (var other in _terminals.Keys.Where(key => key != id).ToArray())
        {
            if ((await _client.ReadAsync(other)).Contains(marker)) throw new Exception("Typed text reached a pane that is not selected.");
        }
        // Leave the prompt as it was found.
        await _client.WriteInputAsync(id, Enumerable.Repeat((byte)0x7f, marker.Length).ToArray());
    }

    private static async Task UntilAsync(Func<Task<bool>> condition, int timeoutSeconds = 20)
    {
        var timer = Stopwatch.StartNew();
        while(timer.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
        { if(await condition()) { return; } await Task.Delay(100); }
        throw new TimeoutException("Timed out waiting for terminal render/output.");
    }
}

#endif
