using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TermFold.Data;
using AButton = AtomUI.Desktop.Controls.Button;
using TermFold.Protocol;

namespace TermFold.Desktop;
public sealed partial class MainWindow
{
    private static readonly string[] PreferredNerdFonts =
    [
        "Symbols Nerd Font Mono", "Symbols Nerd Font",
        "CaskaydiaMono Nerd Font", "CaskaydiaMono NF", "CaskaydiaMono NFM",
        "CaskaydiaCove Nerd Font", "CaskaydiaCove NF",
        "JetBrainsMono Nerd Font", "JetBrainsMono NF",
        "MesloLGS NF", "MesloLGS Nerd Font",
        "FiraCode Nerd Font", "FiraCode NF",
        "Hack Nerd Font", "Hack NF"
    ];

    /// <summary>The Nerd Font icon font shipped in the app, named in the chain like an installed one.</summary>
    internal const string BundledSymbolFont = "Symbols Nerd Font Mono";
    private static readonly Lazy<bool> _bundledSymbolFontRegistered = new(() =>
    {
        try
        {
            var family = new Avalonia.Media.FontFamily(new Uri("avares://TermFold/"), $"avares://TermFold/Assets/Fonts#{BundledSymbolFont}");
            Iciclecreek.Terminal.TerminalView.RegisterBundledFont(family);
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "The bundled Nerd Font could not be registered");
            return false;
        }
    });

    private string EffectiveTerminalFontFamily()
    {
        _ = _bundledSymbolFontRegistered.Value;
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? name)
        {
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name.Trim()))
                chain.Add(name.Trim());
        }

        Add(_settings.FontFamily);
        // The stored default is Cascadia Mono, which Linux and macOS rarely have: the platform's own
        // monospace font comes next, so the grid never falls through to a proportional face.
        Add(PlatformMonospaceFont());
        Add(_settings.CjkFontFamily);

        if (!string.IsNullOrWhiteSpace(_settings.SymbolFontFamily))
        {
            Add(_settings.SymbolFontFamily);
            // A chosen font that lacks an icon still leaves it to the bundled one rather than a box.
            Add(BundledSymbolFont);
        }
        else
        {
            var installed = Avalonia.Media.FontManager.Current.SystemFonts
                .Select(f => f.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList();
            var installedSet = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);

            // A Nerd Font the user installed draws first; the one shipped in the app covers every machine
            // without one (oh-my-posh and starship themes otherwise show boxes), and comes before Segoe UI
            // Symbol, whose private-use glyphs are other icons at the same code points.
            Add(PreferredNerdFonts.FirstOrDefault(nf =>
                    !nf.StartsWith("Symbols ", StringComparison.OrdinalIgnoreCase) && installedSet.Contains(nf))
                ?? installed.FirstOrDefault(IsNerdOrSymbolFont));
            Add(BundledSymbolFont);

            if (OperatingSystem.IsWindows() && installedSet.Contains("Segoe UI Symbol"))
                Add("Segoe UI Symbol");
        }

        return chain.Count > 0 ? string.Join(", ", chain) : PlatformMonospaceFont();
    }

    private static string? _platformMonospaceFont;

    /// <summary>The first installed monospace font this OS ships with by default.</summary>
    internal static string PlatformMonospaceFont()
    {
        if (_platformMonospaceFont is not null) return _platformMonospaceFont;
        string[] candidates = OperatingSystem.IsWindows() ? ["Cascadia Mono", "Consolas"]
            : OperatingSystem.IsMacOS() ? ["SF Mono", "Menlo", "Monaco"]
            : ["Ubuntu Mono", "DejaVu Sans Mono", "Noto Sans Mono", "Liberation Mono", "monospace"];
        try
        {
            var installed = Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return _platformMonospaceFont = candidates.FirstOrDefault(installed.Contains) ?? candidates[^1];
        }
        catch { return candidates[0]; }
    }

    private static bool IsNerdOrSymbolFont(string name) =>
        name.Contains("Nerd Font", StringComparison.OrdinalIgnoreCase)
        || name.Contains(" NF ", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(" NF", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(" NFM", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(" NFP", StringComparison.OrdinalIgnoreCase);

    /// <summary>The terminal's inset: the setting on all four sides, or the default when it is 0.</summary>
    internal static Thickness TerminalPaddingThickness(double padding) =>
        padding > 0 && double.IsFinite(padding) ? new Thickness(Math.Clamp(padding, 1, 48)) : new Thickness(12, 6, 8, 8);

    private static double NormalizeLineHeight(double value) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, 0.8, 2.5) : 1.0;

    private static (IReadOnlyList<string> Choices, int SelectedIndex) BuildFontChoices(
        string? currentFont,
        IReadOnlyList<string> preferred,
        string? defaultLabel = null,
        string? fallbackItem = null)
    {
        var installed = Avalonia.Media.FontManager.Current.SystemFonts
            .Select(f => f.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var installedSet = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (defaultLabel is not null) ordered.Add(defaultLabel);
        if (!string.IsNullOrWhiteSpace(currentFont) && seen.Add(currentFont))
            ordered.Add(currentFont);
        foreach (var p in preferred)
        {
            if (installedSet.Contains(p) && seen.Add(p)) ordered.Add(p);
        }
        foreach (var name in installed)
        {
            if (seen.Add(name)) ordered.Add(name);
        }
        if (fallbackItem is not null && seen.Add(fallbackItem)) ordered.Add(fallbackItem);
        var index = string.IsNullOrWhiteSpace(currentFont)
            ? 0
            : Math.Max(0, ordered.FindIndex(x => string.Equals(x, currentFont, StringComparison.OrdinalIgnoreCase)));
        return (ordered, index);
    }

    private static (IReadOnlyList<string> Choices, int SelectedIndex) BuildTerminalFontChoices(string? currentFont) =>
        BuildFontChoices(currentFont,
        [
            "Cascadia Mono", "Cascadia Code", "CaskaydiaMono Nerd Font", "CaskaydiaMono NF",
            "JetBrains Mono", "JetBrainsMono Nerd Font", "JetBrainsMono NF", "MesloLGS NF",
            "Fira Code", "FiraCode Nerd Font", "Consolas", "SF Mono", "Menlo", "Ubuntu Mono",
            "Sarasa Mono SC", "Noto Sans Mono"
        ], fallbackItem: PlatformMonospaceFont());

    private static (IReadOnlyList<string> Choices, int SelectedIndex) BuildSymbolFontChoices(string? currentSymbolFont)
    {
        var installedNerd = Avalonia.Media.FontManager.Current.SystemFonts
            .Select(f => f.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n) && IsNerdOrSymbolFont(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var preferred = PreferredNerdFonts.Concat(installedNerd).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return BuildFontChoices(currentSymbolFont, preferred, defaultLabel: Localization.Strings.T("Settings.SymbolFontAuto"));
    }

    private static (IReadOnlyList<string> Choices, int SelectedIndex) BuildCjkFontChoices(string? currentCjkFont) =>
        BuildFontChoices(currentCjkFont,
        [
            "Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC",
            "Sarasa Mono SC", "Source Han Sans SC", "SimSun"
        ], defaultLabel: Localization.Strings.T("Settings.CjkFontDefault"));

    private async void SettingsClick(object? s,RoutedEventArgs e) => await Guard(async () => await CreateSettingsDialog().ShowDialog<bool>(this));
    private FormDialog CreateSettingsDialog(int initialTab = -1)
    {
        var d = new FormDialog(Localization.Strings.T("Settings.Title"), 760) { SideTabs = true, MinHeight = 640 };
        d.AddSearch(Localization.Strings.T("Settings.Search"));
        string T(string key) => Localization.Strings.T(key);
        var generalTab = d.AddTab(T("Settings.Tab.General"));
        var appearanceTab = d.AddTab(T("Settings.Tab.Look"));
        var terminalTab = d.AddTab(T("Settings.Tab.Terminal"));
        var workspaceTab = d.AddTab(T("Settings.Tab.Workspace"));
        var notifyTab = d.AddTab(T("Settings.Tab.Notify"));
        var sessionTab = d.AddTab(T("Settings.Tab.Session"));
        var networkTab = d.AddTab(T("Settings.Tab.Network"));
        var advancedTab = d.AddTab(T("Settings.Tab.Advanced"));
        var agentTab = d.AddTab(T("Settings.Tab.Agents"));
        PopulateAgentIntegrationTab(agentTab);
        if (initialTab >= 0) d.SelectTab(initialTab);

        // General: what most people change once, first.
        generalTab.Group(T("Settings.Group.Language"));
        var language = generalTab.Select(T("Settings.Language"), Localization.Strings.DisplayLabels(), Localization.Strings.IndexOf(_settings.Language));
        var theme = generalTab.Select(T("Settings.Appearance"), new[] { T("Settings.Dark"), T("Settings.Light") }, _settings.Theme == "light" ? 1 : 0);
        var colorTheme = generalTab.Select(T("Settings.ColorTheme"), ColorThemes.Ids.Select(ColorThemes.Name), ColorThemes.IndexOf(_settings.ColorTheme));
        generalTab.Note(T("Settings.ThemeNote"));
        generalTab.Group(T("Settings.Group.Startup"));
        var tray = generalTab.Check(T("Settings.CloseToTray"), _settings.CloseToTray);
        ChoiceField? globalHotkey = null;
        if (Interop.WindowsGlobalHotkey.Presets.Length > 0 && OperatingSystem.IsWindows())
        {
            var hotkeyIds = Interop.WindowsGlobalHotkey.Presets.Select(p => p.Id).ToArray();
            var hotkeyLabels = hotkeyIds.Select(Interop.WindowsGlobalHotkey.DisplayLabel).ToArray();
            var hotkeyIndex = Math.Max(0, Array.IndexOf(hotkeyIds, _settings.GlobalHotkey));
            globalHotkey = generalTab.Select(T("Settings.GlobalHotkey"), hotkeyLabels, hotkeyIndex);
        }
        else if (OperatingSystem.IsLinux())
        {
            generalTab.Note(T("Settings.GlobalHotkeyLinuxNote"));
        }
        generalTab.Group(T("Settings.Group.Shortcuts"));
        generalTab.Action(T("Settings.Action.Shortcuts"), T("Settings.Btn.Edit"), () => { d.Close(true); ShortcutsClick(this, new RoutedEventArgs()); });

        // Appearance: the window itself.
        appearanceTab.Group(T("Settings.Group.Window"));
        var terminalOpacity = appearanceTab.Number(T("Settings.Opacity"), _settings.TerminalBackgroundOpacity, 0, 100, 5);
        // Only what this OS can draw; a stored material it cannot (a profile synced from Windows) shows as transparent.
        var backdropModes = SupportedMaterials;
        var backdropIndex = Array.IndexOf(backdropModes, _settings.BackdropMaterial);
        var backdrop = appearanceTab.Select(T("Settings.Backdrop"),
            backdropModes.Select(m => T("Settings.Backdrop." + char.ToUpperInvariant(m[0]) + m[1..])),
            backdropIndex >= 0 ? backdropIndex : Array.IndexOf(backdropModes, "transparent"));
        if (OperatingSystem.IsWindows()) appearanceTab.Note(T("Settings.BackdropNote"));
        var animations = appearanceTab.Check(T("Settings.Animations"), _settings.EnableAnimations);
        // A material only shows through a translucent window, so it is greyed out at 100% opacity
        // instead of explained in a note; and software rendering has no compositor to draw one at all.
        void SyncBackdropEnabled() => backdrop.Control.IsEnabled = (terminalOpacity.Value ?? 100) < 100 && !Program.SoftwareRendering;
        terminalOpacity.ValueChanged += (_, _) => SyncBackdropEnabled();
        SyncBackdropEnabled();
        appearanceTab.Group(T("Settings.Group.BackgroundImage"));
        var bgImage = appearanceTab.Path(T("Settings.BackgroundImage"), _settings.TerminalBackgroundImage, T("Settings.BackgroundImageHint"), d, folder: false);
        var bgImageOpacity = appearanceTab.Number(T("Settings.BackgroundImageOpacity"), _settings.TerminalBackgroundImageOpacity, 0, 100, 5);
        // Rendering is chosen when the process starts, so the option says it applies after a restart.
        CheckBox? lowMemory = null;
        if (OperatingSystem.IsWindows())
        {
            appearanceTab.Group(T("Settings.Group.Performance"));
            lowMemory = appearanceTab.Check(T("Settings.LowMemoryRendering"), _settings.LowMemoryRendering);
            appearanceTab.Note(T("Settings.LowMemoryRenderingNote"));
        }

        // Terminal: what runs and how its text looks.
        terminalTab.Group(T("Settings.Group.Shell"));
        var shellChoices = BuildDefaultShellChoices();
        var shellIndex = shellChoices.FindIndex(c => string.Equals(c.Id, _settings.DefaultShell, StringComparison.OrdinalIgnoreCase));
        var shell = terminalTab.Select(T("Settings.DefaultShell"), shellChoices.Select(c => c.Label), shellIndex < 0 ? 0 : shellIndex);
        terminalTab.Group(T("Settings.Group.Font"));
        var (fontChoices, fontIndex) = BuildTerminalFontChoices(_settings.FontFamily);
        var font = terminalTab.Select(T("Settings.FontFamily"), fontChoices, fontIndex, searchable: true);
        var (cjkChoices, cjkIndex) = BuildCjkFontChoices(_settings.CjkFontFamily);
        var cjkFont = terminalTab.Select(T("Settings.CjkFontFamily"), cjkChoices, cjkIndex, searchable: true);
        var (symbolChoices, symbolIndex) = BuildSymbolFontChoices(_settings.SymbolFontFamily);
        var symbolFont = terminalTab.Select(T("Settings.SymbolFontFamily"), symbolChoices, symbolIndex, searchable: true);
        var size = terminalTab.Number(T("Settings.FontSize"), _settings.FontSize, 9, 32, 1);
        var lineHeight = terminalTab.Number(T("Settings.LineHeight"), NormalizeLineHeight(_settings.TerminalLineHeight), 0.8, 2.5, 0.05, "0.00");
        var padding = terminalTab.Number(T("Settings.TerminalPadding"), _settings.TerminalPadding, 0, 48, 1);
        terminalTab.Group(T("Settings.Group.Colors"));
        var terminalColorScheme = terminalTab.Select(
            T("Settings.TerminalColorScheme"),
            TerminalPalettes.Ids.Select(TerminalPalettes.DisplayLabel),
            TerminalPalettes.IndexOf(_settings.TerminalColorScheme));
        var terminalBackground = terminalTab.Text(T("Settings.TerminalBg"), _settings.TerminalBackground, T("Settings.TerminalBgHint"));
        if (terminalBackground is AtomUI.Desktop.Controls.LineEdit bgEdit)
        {
            var swatches = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            foreach (var hex in new[] { "#1E1E1E", "#0C0C0C", "#181825", "#282C34", "#FAFAFA" })
            {
                var swatch = new AButton
                {
                    Width = 18, Height = 18, Padding = new Thickness(0),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(hex)),
                    BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(90, 128, 128, 128)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4)
                };
                ToolTip.SetTip(swatch, hex);
                swatch.Click += (_, _) => bgEdit.Text = hex;
                swatches.Children.Add(swatch);
            }
            var resetThemeBg = new AButton
            {
                Content = "theme",
                ButtonType = AtomUI.Desktop.Controls.ButtonType.Text,
                SizeType = AtomUI.CustomizableSizeType.Small,
                Height = 20,
                Padding = new Thickness(6, 0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            resetThemeBg.Click += (_, _) => bgEdit.Text = "theme";
            swatches.Children.Add(resetThemeBg);
            bgEdit.InnerRightContent = swatches;
        }
        terminalTab.Group(T("Settings.Group.Behavior"));
        var cursorBlink = terminalTab.Check(T("Settings.CursorBlink"), _settings.CursorBlink);
        var copyOnSelect = terminalTab.Check(T("Settings.CopyOnSelect"), _settings.CopyOnSelect);
        var scrollbackLines = terminalTab.Number(T("Settings.ScrollbackLines"), _settings.ScrollbackLines,
            TerminalAppearanceSettings.MinScrollbackLines, TerminalAppearanceSettings.MaxScrollbackLines, 500);
        var keptWorkspaces = terminalTab.Number(T("Settings.KeptWorkspaces"), KeptWorkspaceLimit, 0, MaxKeptWorkspaces);
        terminalTab.Note(T("Settings.KeptWorkspacesNote"));
        var ligatures = terminalTab.Check(T("Settings.TerminalLigatures"), _settings.TerminalLigatures);
        var cursorStyleChoices = new[]
        {
            T("Settings.CursorStyle.Bar"), T("Settings.CursorStyle.Block"), T("Settings.CursorStyle.Underline")
        };
        var cursorStyle = terminalTab.Select(T("Settings.CursorStyle"), cursorStyleChoices,
            Math.Max(0, Array.IndexOf(TerminalAppearanceSettings.CursorStyleIds,
                TerminalAppearanceSettings.NormalizeCursorStyle(_settings.CursorStyle))));
        var cursorColor = terminalTab.Text(T("Settings.CursorColor"), _settings.CursorColor, T("Settings.CursorColorHint"));
        var confirmMultiLinePaste = terminalTab.Check(T("Settings.ConfirmMultiLinePaste"), _settings.ConfirmMultiLinePaste);
        var showPromptGutter = terminalTab.Check(T("Settings.ShowPromptGutter"), _settings.ShowPromptGutter);
        var enableImages = terminalTab.Check(T("Settings.EnableTerminalImages"), _settings.EnableTerminalImages);
        terminalTab.Note(T("Settings.EnableTerminalImagesNote"));
        terminalTab.Group(T("Settings.Group.Ai"));
        var aiApiEndpoint = terminalTab.Text(T("Settings.AiApiEndpoint"), _settings.AiApiEndpoint, T("Settings.AiApiEndpointHint"));
        var aiApiKey = terminalTab.Text(T("Settings.AiApiKey"), _settings.AiApiKey, T("Settings.AiApiKeyHint"));
        if (aiApiKey is AtomUI.Desktop.Controls.LineEdit keyEdit) keyEdit.PasswordChar = '•';
        var aiModel = terminalTab.Text(T("Settings.AiModel"), _settings.AiModel, T("Settings.AiModelHint"));
        var errorExplainCommand = terminalTab.Text(T("Settings.ErrorExplainCommand"), _settings.ErrorExplainCommand, T("Settings.ErrorExplainHint"));
        terminalTab.Note(T("Settings.AiNote"));
        terminalTab.Note(T("Settings.AiEndpointWarning"));
        CheckBox hideSinglePaneHeader = null!;
        // One click to the look of a Windows Terminal profile on its defaults: Cascadia Mono at 12pt (16px), the
        // font's own line height, Campbell on #0C0C0C, WT's 8px padding and no pane header over a lone pane.
        // It only fills the form: the dialog's live apply and autosave take it from there, like any other edit.
        terminalTab.Action(T("Settings.Action.WtPreset"), T("Settings.Btn.Apply"), () =>
        {
            var cascadia = Array.FindIndex(fontChoices.ToArray(), f => string.Equals(f, "Cascadia Mono", StringComparison.OrdinalIgnoreCase));
            if (cascadia >= 0) font.SelectedIndex = cascadia;
            size.Value = 16;
            lineHeight.Value = 1.0m;
            padding.Value = 8;
            terminalColorScheme.SelectedIndex = TerminalPalettes.IndexOf("campbell");
            terminalBackground.Text = "#0C0C0C";
            hideSinglePaneHeader.IsChecked = true;
        });

        // Workspace: panes, the sidebar and status bar, and moving between workspaces.
        workspaceTab.Group(T("Settings.Group.Panes"));
        var showPaneHeaderActions = workspaceTab.Check(T("Settings.ShowPaneHeaderActions"), _settings.ShowPaneHeaderActions);
        hideSinglePaneHeader = workspaceTab.Check(T("Settings.HideSinglePaneHeader"), _settings.HideSinglePaneHeader);
        workspaceTab.Group(T("Settings.Group.Navigation"));
        var sidebarTerminals = workspaceTab.Check(T("Settings.SidebarTerminals"), _settings.ShowSidebarTerminals);
        var workspaceStrip = workspaceTab.Select(T("Settings.WorkspaceStrip"),
            WorkspaceStripModes.All.Select(m => T("Settings.WorkspaceStrip." + char.ToUpperInvariant(m[0]) + m[1..])),
            Math.Max(0, Array.IndexOf(WorkspaceStripModes.All, _settings.WorkspaceStrip)));
        workspaceTab.Group(T("Settings.Group.Switching"));
        var workspaceSwitcher = workspaceTab.Select(T("Settings.WorkspaceSwitcher"),
            WorkspaceSwitcherModes.All.Select(m => T("Settings.WorkspaceSwitcher." + char.ToUpperInvariant(m[0]) + m[1..])),
            Math.Max(0, Array.IndexOf(WorkspaceSwitcherModes.All, _settings.WorkspaceSwitcher)));
        var switcherAcrossProjects = workspaceTab.Check(T("Settings.WorkspaceSwitcherAcross"), _settings.WorkspaceSwitcherAcrossProjects);

        // Notifications: every way TermFold says a terminal needs you.
        notifyTab.Group(T("Settings.Group.Notify"));
        var inAppNotices = notifyTab.Check(T("Settings.InAppWorkspaceNotices"), _settings.InAppWorkspaceNotices);
        var systemNotifications = notifyTab.Check(T("Settings.SystemNotifications"), _settings.SystemNotifications);
        var flashTaskbar = OperatingSystem.IsWindows() ? notifyTab.Check(T("Settings.FlashTaskbar"), _settings.FlashTaskbarOnAttention) : null;
        var playSound = notifyTab.Check(T("Settings.PlaySoundOnAttention"), _settings.PlaySoundOnAttention);

        // Sessions & recovery: what happens when terminals exit and when the computer restarts.
        sessionTab.Group(T("Settings.Group.Restore"));
        var restoreModes = new[] { "ask", "auto", "never" };
        var restore = sessionTab.Select(T("Settings.RestoreOnRestart"), new[] { T("Settings.Restore.Ask"), T("Settings.Restore.Auto"), T("Settings.Restore.Never") }, Math.Max(0, Array.IndexOf(restoreModes, _settings.RestoreOnHostRestart)));
        var exitModes = new[] { "graceful", "always", "never" };
        var closeOnExit = sessionTab.Select(T("Settings.CloseOnExit"), new[] { T("Settings.CloseOnExit.Graceful"), T("Settings.CloseOnExit.Always"), T("Settings.CloseOnExit.Never") }, Math.Max(0, Array.IndexOf(exitModes, _settings.CloseOnExit)));
        var confirmClose = sessionTab.Check(T("Settings.ConfirmClose"), _settings.ConfirmCloseRunningSessions);
        sessionTab.Group(T("Settings.Group.History"));
        sessionTab.Action(T("History.Retention"), T("History.Clear"), () => _ = Guard(async () =>
        {
            if (await ConfirmAsync(T("History.Clear"), T("History.Confirm"), d))
                await Task.Run(_store.ClearCommandHistory);
        }));
        var persistScrollback = sessionTab.Check(T("Settings.PersistScrollback"), _settings.PersistScrollback);
        var replay = sessionTab.Check(T("Settings.Replay"), _settings.ReplayEnabled);
        var logging = sessionTab.Check(T("Settings.Logging"), _settings.LogEnabled);

        // Network & environment: applied to new terminals.
        networkTab.Group(T("Settings.Group.Proxy"));
        var proxy = networkTab.Text(T("Settings.Proxy"), _settings.GlobalProxy, "http://127.0.0.1:7890");
        networkTab.Action(T("Settings.Action.RegionGuard"), T("Settings.Btn.Open"), () => { d.Close(true); RegionGuardClick(this, new RoutedEventArgs()); });
        networkTab.Group(T("Settings.Group.Env"));
        var env = networkTab.Text(T("Settings.Env"), FormDialog.FormatEnvironment(_settings.GlobalEnvironment), T("Settings.EnvHint"), true);
        networkTab.Note(T("Settings.EnvNote"));

        // Advanced: tools, data and system integration, then versions.
        advancedTab.Group(T("Settings.Group.Tools"));
        advancedTab.Action(T("Settings.Action.Tools"), T("Settings.Btn.Manage"), () => { d.Close(true); ToolsClick(this, new RoutedEventArgs()); });
        advancedTab.Action(T("Settings.Action.Transfer"), T("Settings.Btn.Open"), () => { d.Close(true); TransferClick(this, new RoutedEventArgs()); });
        advancedTab.Action(T("Settings.Action.ExportBundle"), T("Settings.Btn.Export"), () => { d.Close(true); _ = Guard(ExportSettingsBundleAsync); });
        advancedTab.Action(T("Settings.Action.ImportBundle"), T("Settings.Btn.Import"), () => { d.Close(true); _ = Guard(ImportSettingsBundleAsync); });
        advancedTab.Action(T("Settings.Action.DataDir"), T("Settings.Btn.Open"), () =>
        {
            var start = new ProcessStartInfo(_store.DataDirectory) { UseShellExecute = true };
            Process.Start(start);
        });
        advancedTab.Group(T("Settings.Group.System"));
        var cliDir = GetBundledCliDirectory();
        var cliExe = cliDir is null ? null : Path.Combine(cliDir, OperatingSystem.IsWindows() ? "termfold.exe" : "termfold");
        var cliAvailable = cliExe is not null && File.Exists(cliExe);
        var cliRegistered = cliAvailable && IsCliOnUserPath(cliDir!);
        Button? cliPathButton = null;
        cliPathButton = advancedTab.Action(T("Settings.Action.Cli"), T(cliRegistered ? "Settings.Btn.Added" : "Settings.Btn.Add"), () =>
        {
            if (cliDir is null || !File.Exists(cliExe)) return;
            var message = RegisterCliOnUserPath(cliDir);
            cliPathButton!.Content = T("Settings.Btn.Added");
            cliPathButton.IsEnabled = false;
            Notice(message);
        });
        cliPathButton.IsEnabled = cliAvailable && !cliRegistered;
        if (!cliAvailable) advancedTab.Note(T("Settings.CliPathMissing"));
        if (Interop.WindowsExplorerContextMenu.IsSupported())
        {
            Button? explorerButton = null;
            explorerButton = advancedTab.Action(T("Settings.Action.Explorer"),
                T(Interop.WindowsExplorerContextMenu.IsInstalled() ? "Settings.Btn.Remove" : "Settings.Btn.Add"), () =>
            {
                if (Interop.WindowsExplorerContextMenu.IsInstalled())
                {
                    Interop.WindowsExplorerContextMenu.Uninstall();
                    explorerButton!.Content = T("Settings.Btn.Add");
                    Notice(T("Settings.ExplorerMenuRemoved"));
                }
                else if (Environment.ProcessPath is { Length: > 0 } exePath)
                {
                    Interop.WindowsExplorerContextMenu.Install(exePath, T("Explorer.MenuLabel"));
                    explorerButton!.Content = T("Settings.Btn.Remove");
                    Notice(T("Settings.ExplorerMenuAdded"));
                }
            });
        }
        advancedTab.Group(T("Settings.Group.Updates"));
        advancedTab.Action(T("Settings.Action.Updates"), T("Settings.Btn.Open"), () => { d.Close(true); UpdatesClick(this, new RoutedEventArgs()); });
        advancedTab.Action(T("Settings.Action.About"), T("Settings.Btn.View"), () => { d.Close(true); AboutClick(this, new RoutedEventArgs()); });
        // Settings apply as they are edited (see FormDialog.LiveActions): every apply below is cheap now
        // that surfaces recolour their brushes in place, and font changes are debounced with the rest.
        var form = SettingsMerge.Clone(_settings);
        d.LiveActions(() =>
        {
            if (size.Value is not { } rawSize || rawSize < 9 || rawSize > 32) { throw new ArgumentException(Localization.Strings.T("Settings.FontSizeErr")); }
            if (lineHeight.Value is not { } rawLineHeight || rawLineHeight < 0.8m || rawLineHeight > 2.5m) { throw new ArgumentException(Localization.Strings.T("Settings.LineHeightErr")); }
            if (terminalOpacity.Value is not { } rawOpacity || rawOpacity < 0 || rawOpacity > 100) { throw new ArgumentException(Localization.Strings.T("Settings.OpacityErr")); }
            var value = (double)rawSize;
            var lineHeightValue = Math.Round((double)rawLineHeight, 2);
            var opacity = (double)rawOpacity;
            var bg = (terminalBackground.Text ?? "theme").Trim();
            if(bg.Equals("theme",StringComparison.OrdinalIgnoreCase)) bg = "theme";
            if(bg != "theme" && !System.Text.RegularExpressions.Regex.IsMatch(bg,@"^#[0-9A-Fa-f]{6}$")) { throw new ArgumentException(Localization.Strings.T("Settings.BgErr")); }
            // Start from the form as last applied: only what the user changes in it is stored, so fields another
            // window or a shortcut changed meanwhile survive.
            var updated = SettingsMerge.Clone(form);
            updated.Language = Localization.Strings.Codes[Math.Clamp(language.SelectedIndex, 0, Localization.Strings.Codes.Count - 1)];
            updated.Theme = theme.SelectedIndex == 1 ? "light" : "dark";
            updated.ColorTheme = ColorThemes.Ids[Math.Clamp(colorTheme.SelectedIndex, 0, ColorThemes.Ids.Count - 1)];
            updated.DefaultShell = shellChoices[Math.Clamp(shell.SelectedIndex, 0, shellChoices.Count - 1)].Id;
            updated.FontFamily = string.IsNullOrWhiteSpace(font.SelectedText) ? PlatformMonospaceFont() : font.SelectedText; updated.FontSize = value;
            updated.TerminalLineHeight = lineHeightValue;
            updated.TerminalPadding = padding.Value is { } rawPadding ? Math.Round((double)rawPadding) : 0;
            updated.CjkFontFamily = cjkFont.SelectedIndex <= 0 ? "" : (cjkFont.SelectedText ?? "").Trim();
            updated.SymbolFontFamily = symbolFont.SelectedIndex <= 0 ? "" : (symbolFont.SelectedText ?? "").Trim();
            updated.CursorBlink = cursorBlink.IsChecked == true;
            updated.ScrollbackLines = TerminalAppearanceSettings.ClampScrollbackLines(
                scrollbackLines.Value is { } rawScrollback ? (int)Math.Round((double)rawScrollback) : 10000);
            updated.TerminalLigatures = ligatures.IsChecked == true;
            updated.CursorStyle = TerminalAppearanceSettings.CursorStyleIds[
                Math.Clamp(cursorStyle.SelectedIndex, 0, TerminalAppearanceSettings.CursorStyleIds.Length - 1)];
            var cursorColorText = (cursorColor.Text ?? "").Trim();
            if (cursorColorText.Length > 0 && TerminalAppearanceSettings.NormalizeCursorColor(cursorColorText).Length == 0)
                throw new ArgumentException(Localization.Strings.T("Settings.CursorColorErr"));
            updated.CursorColor = TerminalAppearanceSettings.NormalizeCursorColor(cursorColorText);
            updated.ConfirmMultiLinePaste = confirmMultiLinePaste.IsChecked == true;
            updated.ShowPromptGutter = showPromptGutter.IsChecked == true;
            updated.EnableTerminalImages = enableImages.IsChecked == true;
            updated.AiApiEndpoint = (aiApiEndpoint.Text ?? "").Trim();
            updated.AiApiKey = (aiApiKey.Text ?? "").Trim();
            updated.AiModel = (aiModel.Text ?? "").Trim();
            updated.ErrorExplainCommand = (errorExplainCommand.Text ?? "").Trim();
            updated.EnableAnimations = animations.IsChecked == true;
            updated.ShowPaneHeaderActions = showPaneHeaderActions.IsChecked == true;
            updated.HideSinglePaneHeader = hideSinglePaneHeader.IsChecked == true;
            updated.CopyOnSelect = copyOnSelect.IsChecked == true;
            updated.TerminalColorScheme = TerminalPalettes.Ids[Math.Clamp(terminalColorScheme.SelectedIndex, 0, TerminalPalettes.Ids.Length - 1)];
            updated.TerminalBackground = bg; updated.TerminalBackgroundOpacity = opacity;
            updated.TerminalBackgroundImage = (bgImage.Text ?? "").Trim();
            updated.TerminalBackgroundImageOpacity = bgImageOpacity.Value is { } rawImgOp ? (double)rawImgOp : 20;
            updated.CloseToTray = tray.IsChecked == true; updated.ReplayEnabled = replay.IsChecked == true;
            updated.CloseOnExit = exitModes[Math.Clamp(closeOnExit.SelectedIndex, 0, 2)];
            updated.RestoreOnHostRestart = restoreModes[Math.Clamp(restore.SelectedIndex, 0, 2)];
            updated.ConfirmCloseRunningSessions = confirmClose.IsChecked == true;
            updated.ShowSidebarTerminals = sidebarTerminals.IsChecked == true;
            updated.BackdropMaterial = backdropModes[Math.Clamp(backdrop.SelectedIndex, 0, backdropModes.Length - 1)];
            if (lowMemory is not null) updated.LowMemoryRendering = lowMemory.IsChecked == true;
            if (globalHotkey is not null)
            {
                var hotkeyIds = Interop.WindowsGlobalHotkey.Presets.Select(p => p.Id).ToArray();
                updated.GlobalHotkey = hotkeyIds[Math.Clamp(globalHotkey.SelectedIndex, 0, hotkeyIds.Length - 1)];
            }
            updated.LogEnabled = logging.IsChecked == true; updated.GlobalProxy = proxy.Text?.Trim() ?? "";
            updated.PersistScrollback = persistScrollback.IsChecked == true;
            if (keptWorkspaces.Value is { } rawKept) updated.KeptWorkspaces = Math.Clamp((int)Math.Round((double)rawKept), 0, MaxKeptWorkspaces);
            updated.SystemNotifications = systemNotifications.IsChecked == true;
            if (flashTaskbar is not null) updated.FlashTaskbarOnAttention = flashTaskbar.IsChecked == true;
            updated.PlaySoundOnAttention = playSound.IsChecked == true;
            updated.WorkspaceSwitcher = WorkspaceSwitcherModes.All[Math.Clamp(workspaceSwitcher.SelectedIndex, 0, WorkspaceSwitcherModes.All.Length - 1)];
            updated.WorkspaceSwitcherAcrossProjects = switcherAcrossProjects.IsChecked == true;
            updated.WorkspaceStrip = WorkspaceStripModes.All[Math.Clamp(workspaceStrip.SelectedIndex, 0, WorkspaceStripModes.All.Length - 1)];
            updated.InAppWorkspaceNotices = inAppNotices.IsChecked == true;
            updated.GlobalEnvironment = FormDialog.ParseEnvironment(env.Text);
            // Live apply runs on every reported change, and controls also report re-templating after a
            // theme switch: a form equal to the last applied one is not a change and costs nothing.
            if (SettingsMerge.Same(form, updated))
            {
                return Task.CompletedTask;
            }
            var before = form;
            SaveSettingsEdit(before, updated);
            form = updated;
            return Task.CompletedTask;
        }, page => ResetSettingsPageAsync(d, page), SettingsResets.ContainsKey);
        return d;
    }

    /// <summary>
    /// What each page of the settings resets, by page index. The AI access, the proxy and the variables hold
    /// credentials: no reset touches them, and a page with nothing else to reset has no entry.
    /// </summary>
    internal static readonly IReadOnlyDictionary<int, Action<AppSettings, AppSettings>> SettingsResets = new Dictionary<int, Action<AppSettings, AppSettings>>
    {
        [0] = (now, defaults) =>
        {
            now.Language = defaults.Language; now.Theme = defaults.Theme; now.ColorTheme = defaults.ColorTheme;
            now.CloseToTray = defaults.CloseToTray; now.GlobalHotkey = defaults.GlobalHotkey;
        },
        [1] = (now, defaults) =>
        {
            now.TerminalBackgroundOpacity = defaults.TerminalBackgroundOpacity; now.BackdropMaterial = defaults.BackdropMaterial;
            now.EnableAnimations = defaults.EnableAnimations; now.TerminalBackgroundImage = defaults.TerminalBackgroundImage;
            now.TerminalBackgroundImageOpacity = defaults.TerminalBackgroundImageOpacity; now.LowMemoryRendering = defaults.LowMemoryRendering;
        },
        [2] = (now, defaults) =>
        {
            now.DefaultShell = defaults.DefaultShell; now.FontFamily = PlatformMonospaceFont(); now.CjkFontFamily = defaults.CjkFontFamily;
            now.SymbolFontFamily = defaults.SymbolFontFamily; now.FontSize = defaults.FontSize; now.TerminalLineHeight = defaults.TerminalLineHeight;
            now.TerminalPadding = defaults.TerminalPadding; now.TerminalColorScheme = defaults.TerminalColorScheme;
            now.TerminalBackground = defaults.TerminalBackground; now.CursorBlink = defaults.CursorBlink; now.CopyOnSelect = defaults.CopyOnSelect;
            now.ScrollbackLines = defaults.ScrollbackLines; now.KeptWorkspaces = defaults.KeptWorkspaces; now.TerminalLigatures = defaults.TerminalLigatures;
            now.CursorStyle = defaults.CursorStyle; now.CursorColor = defaults.CursorColor; now.ConfirmMultiLinePaste = defaults.ConfirmMultiLinePaste;
            now.ShowPromptGutter = defaults.ShowPromptGutter; now.EnableTerminalImages = defaults.EnableTerminalImages;
        },
        [3] = (now, defaults) =>
        {
            now.ShowPaneHeaderActions = defaults.ShowPaneHeaderActions; now.HideSinglePaneHeader = defaults.HideSinglePaneHeader;
            now.ShowSidebarTerminals = defaults.ShowSidebarTerminals; now.WorkspaceStrip = defaults.WorkspaceStrip;
            now.WorkspaceSwitcher = defaults.WorkspaceSwitcher; now.WorkspaceSwitcherAcrossProjects = defaults.WorkspaceSwitcherAcrossProjects;
        },
        [4] = (now, defaults) =>
        {
            now.InAppWorkspaceNotices = defaults.InAppWorkspaceNotices; now.SystemNotifications = defaults.SystemNotifications;
            now.FlashTaskbarOnAttention = defaults.FlashTaskbarOnAttention; now.PlaySoundOnAttention = defaults.PlaySoundOnAttention;
        },
        [5] = (now, defaults) =>
        {
            now.RestoreOnHostRestart = defaults.RestoreOnHostRestart; now.CloseOnExit = defaults.CloseOnExit;
            now.ConfirmCloseRunningSessions = defaults.ConfirmCloseRunningSessions; now.PersistScrollback = defaults.PersistScrollback;
            now.ReplayEnabled = defaults.ReplayEnabled; now.LogEnabled = defaults.LogEnabled;
        }
    };

    private async Task ResetSettingsPageAsync(FormDialog dialog, int page)
    {
        if (!SettingsResets.TryGetValue(page, out var reset)
            || !await ConfirmAsync(Localization.Strings.T("Settings.ResetPage"), Localization.Strings.T("Settings.ResetPageConfirm"), dialog))
        {
            return;
        }
        FlushPendingSettings();
        var before = SettingsMerge.Clone(_settings);
        var after = SettingsMerge.Clone(_settings);
        reset(after, new AppSettings());
        // The form shows the old values: open it again on the same page rather than set every field by hand.
        dialog.Close(true);
        SaveSettingsEdit(before, after);
        Notice(() => Localization.Strings.T("Settings.ResetPageDone"), () => Localization.Strings.T("Common.Undo"), () =>
        {
            SaveSettingsEdit(after, before);
            return Task.CompletedTask;
        }, persist: true);
        await CreateSettingsDialog(page).ShowDialog<bool>(this);
    }

    /// <summary>Brings the running window in line with settings that changed here, in another window or by an import.</summary>
    /// <param name="editedHere">False for a change made in another window, which shows its own notices.</param>
    private void ApplySettingsChange(AppSettings previous, AppSettings updated, bool editedHere)
    {
        var themeChanged = !string.Equals(previous.Theme, updated.Theme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(previous.ColorTheme, updated.ColorTheme, StringComparison.OrdinalIgnoreCase)
            || previous.EnableAnimations != updated.EnableAnimations;
        var languageChanged = !string.Equals(previous.Language, updated.Language, StringComparison.OrdinalIgnoreCase);
        var headerActionsChanged = previous.ShowPaneHeaderActions != updated.ShowPaneHeaderActions
            || previous.HideSinglePaneHeader != updated.HideSinglePaneHeader;
        var fontChanged = !string.Equals(previous.FontFamily, updated.FontFamily, StringComparison.Ordinal)
            || !string.Equals(previous.CjkFontFamily, updated.CjkFontFamily, StringComparison.Ordinal)
            || !string.Equals(previous.SymbolFontFamily, updated.SymbolFontFamily, StringComparison.Ordinal)
            || Math.Abs(previous.FontSize - updated.FontSize) > 0.01
            || Math.Abs(previous.TerminalPadding - updated.TerminalPadding) > 0.01
            || Math.Abs(NormalizeLineHeight(previous.TerminalLineHeight) - updated.TerminalLineHeight) > 0.001
            || previous.CursorBlink != updated.CursorBlink;
        var terminalOptionsChanged = previous.ScrollbackLines != updated.ScrollbackLines
            || previous.TerminalLigatures != updated.TerminalLigatures
            || !string.Equals(previous.CursorStyle, updated.CursorStyle, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(previous.CursorColor, updated.CursorColor, StringComparison.OrdinalIgnoreCase)
            || previous.ShowPromptGutter != updated.ShowPromptGutter;
        var imagesChanged = previous.EnableTerminalImages != updated.EnableTerminalImages;
        var hostFlagsChanged = previous.ReplayEnabled != updated.ReplayEnabled || previous.LogEnabled != updated.LogEnabled
            || previous.PersistScrollback != updated.PersistScrollback;
        var renderingChanged = previous.LowMemoryRendering != updated.LowMemoryRendering;
        var saveWatch = System.Diagnostics.Stopwatch.StartNew();
        TrimHiddenTerminals(PaneLayout.SessionIds(_layout.Panes).ToHashSet());
        Serilog.Log.Debug("perf settings.store {Ms}ms", saveWatch.ElapsedMilliseconds); saveWatch.Restart();
        _client.UpdateHostFlags(updated.ReplayEnabled, updated.LogEnabled, updated.PersistScrollback);
        // Replay and logging are read by the host when it starts: say so at the moment it matters,
        // with the restart one click away, instead of only in the option's label.
        if (hostFlagsChanged && editedHere)
            Notice(() => Localization.Strings.T("Settings.HostRestartNeeded"), () => Localization.Strings.T("Settings.RestartHostNow"), RestartIdleHostAsync, persist: true);
        // Terminals run in the host, so reopening the window loses nothing; the notice says when it applies.
        if (renderingChanged && editedHere)
            Notice(Localization.Strings.T(updated.LowMemoryRendering == Program.SoftwareRendering
                ? "Settings.LowMemoryRenderingCurrent" : "Settings.LowMemoryRenderingRestart"));
        if (fontChanged || terminalOptionsChanged || imagesChanged)
        {
            var family = new Avalonia.Media.FontFamily(EffectiveTerminalFontFamily());
            var themeCursor = BuildTerminalTheme().Cursor;
            foreach (var (sessionId, term) in _terminals)
            {
                if (fontChanged)
                {
                    term.FontFamily = family;
                    term.FontSize = updated.FontSize;
                    term.LineHeight = updated.TerminalLineHeight;
                    term.Padding = TerminalPaddingThickness(updated.TerminalPadding);
                    term.CursorBlink = updated.CursorBlink && IsActive && sessionId == _layout.SelectedSessionId;
                }
                if (terminalOptionsChanged)
                {
                    term.BufferSize = TerminalAppearanceSettings.ClampScrollbackLines(updated.ScrollbackLines);
                    term.Ligatures = updated.TerminalLigatures;
                    term.CursorStyle = TerminalAppearanceSettings.ParseCursorStyle(updated.CursorStyle);
                    term.CursorColor = TerminalAppearanceSettings.ResolveCursorColor(updated.CursorColor, themeCursor);
                    term.GutterWidth = updated.ShowPromptGutter ? 4 : 0;
                }
                if (imagesChanged) term.EnableImages = updated.EnableTerminalImages;
            }
            Serilog.Log.Debug("perf settings.font {Ms}ms terminals={Count}", saveWatch.ElapsedMilliseconds, _terminals.Count); saveWatch.Restart();
        }
        if (languageChanged)
        {
            Localization.Strings.SetLanguage(updated.Language, Application.Current);
            this.FindControl<Controls.TerminalFindBar>("TerminalFindBarControl")?.RefreshLocalization();
            this.FindControl<Controls.AiCommandBar>("AiCommandBarControl")?.RefreshLocalization();
            this.FindControl<Controls.GitDiffDrawer>("GitDiffDrawerControl")?.RefreshLocalization();
            RenderNotice();
            UpdateUpdateChip();
            ApplySidebarState();
            RebuildTray();
            _workspaceKey = "";
            _ = RenderWorkspaceAsync();
        }
        else if (headerActionsChanged)
        {
            _ = RenderWorkspaceAsync();
        }
        else if (previous.SidebarCollapsed != updated.SidebarCollapsed || previous.SidebarWidth != updated.SidebarWidth
            || previous.WorkspaceStrip != updated.WorkspaceStrip)
        {
            ApplySidebarState();
        }
        RefreshShortcuts();
        if (OperatingSystem.IsWindows() && _globalHotkey is not null && !_globalHotkey.Apply(updated.GlobalHotkey))
            Notice(() => Localization.Strings.T("Settings.GlobalHotkeyFailed"), error: true);
        if (themeChanged) _ = ApplyThemeAsync();
        else { _backdropSignature = ""; ApplySurfaceAppearance(); }
        Serilog.Log.Debug("perf settings.apply {Ms}ms", saveWatch.ElapsedMilliseconds); saveWatch.Restart();
        RenderNavigation();
        Serilog.Log.Debug("perf settings.navigation {Ms}ms", saveWatch.ElapsedMilliseconds);
        // Only the language shows in Git status text; any other change would run git for nothing.
        if (languageChanged) _ = RefreshGitStatusAsync(force: true);
    }

    private void PopulateAgentIntegrationTab(FormSection tab)
    {
        string T(string key) => Localization.Strings.T(key);
        tab.Note(T("Settings.AgentsNote"));
        void AddHookRow(string rowTitle, Func<AgentIntegrationStatus> detect, Action<bool> toggle, Func<AgentHookChange> preview)
        {
            var status = new TextBlock { Classes = { "secondary", "status" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var install = new Button { Content = T("Settings.AgentInstall"), SizeType = AtomUI.CustomizableSizeType.Small };
            var uninstall = new Button { Content = T("Settings.AgentUninstall"), SizeType = AtomUI.CustomizableSizeType.Small };
            var previewButton = new Button { Content = T("Settings.AgentPreview"), SizeType = AtomUI.CustomizableSizeType.Small, ButtonType = AtomUI.Desktop.Controls.ButtonType.Text };
            void Refresh()
            {
                var s = detect();
                var stateKey = s.IsInstalled ? "Settings.AgentStatus.Installed"
                    : s.IsConflict ? "Settings.AgentStatus.Conflict" : "Settings.AgentStatus.NotInstalled";
                status.Text = $"{rowTitle} · {T(stateKey)}" + (string.IsNullOrWhiteSpace(s.Detail) ? "" : $"  ({s.Detail})");
                install.IsEnabled = !s.IsInstalled;
                uninstall.IsEnabled = s.IsInstalled;
            }
            install.Click += (_, _) => { try { toggle(false); } catch (Exception ex) { Notice(() => ex.Message, true); } Refresh(); };
            uninstall.Click += (_, _) => { try { toggle(true); } catch (Exception ex) { Notice(() => ex.Message, true); } Refresh(); };
            previewButton.Click += async (_, _) =>
            {
                try
                {
                    // The file as it would become, not as it is.
                    var change = preview();
                    var dialog = new FormDialog($"{rowTitle} · {T("Settings.AgentPreview")}", 720);
                    dialog.Note(change.Path);
                    dialog.Text(T("Settings.AgentPreviewAfter"), change.After ?? "", multiline: true).IsReadOnly = true;
                    dialog.Actions(() => Task.CompletedTask, T("Dialog.Close"));
                    await dialog.ShowDialog<bool>((TopLevel.GetTopLevel(previewButton) as Window) ?? this);
                }
                catch (Exception ex) { Notice(() => ex.Message, true); }
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 6, Margin = new Thickness(0, 2, 0, 2) };
            row.Children.Add(status);
            Grid.SetColumn(install, 1); row.Children.Add(install);
            Grid.SetColumn(uninstall, 2); row.Children.Add(uninstall);
            Grid.SetColumn(previewButton, 3); row.Children.Add(previewButton);
            tab.Add(row, rowTitle + " Agent Hook");
            Refresh();
        }

        void AddAgent(string title, string kind, Func<AgentIntegrationStatus> detect) => AddHookRow(title, detect, uninstall =>
        {
            AgentHookFiles.Write(AgentHookFiles.Plan(kind, AgentIntegration.PathOf(kind), uninstall));
            Notice(T(uninstall ? "Settings.AgentUninstalled" : "Settings.AgentInstalled"));
        }, () => AgentHookFiles.Plan(kind, AgentIntegration.PathOf(kind), detect().IsInstalled));
        AddAgent("Claude Code", "claude", () => AgentIntegration.DetectClaude());
        AddAgent("Codex", "codex", () => AgentIntegration.DetectCodex());
        AddAgent("Gemini CLI", "gemini", () => AgentIntegration.DetectGemini());
        foreach (var preset in TermFoldStore.BuiltInAgentPresets)
        {
            var found = AgentIntegration.IsOnPath(preset.Executable);
            tab.Add(new TextBlock
            {
                Text = $"{preset.Name} · {T(found ? "Settings.AgentStatus.Installed" : "Settings.AgentStatus.NotInstalled")}",
                Classes = { "secondary", "status" },
                Margin = new Thickness(0, 2, 0, 2)
            }, preset.Name + " Agent");
        }
    }

    private static string? GetBundledCliDirectory()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "cli");
        return Directory.Exists(dir) ? dir : null;
    }

    private static bool IsCliOnUserPath(string cliDir)
    {
        if (OperatingSystem.IsWindows())
        {
            var normalizedTarget = cliDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rawPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
            return rawPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                .Any(p => string.Equals(p, normalizedTarget, StringComparison.OrdinalIgnoreCase));
        }
        var localBin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "termfold");
        return File.Exists(localBin);
    }

    private static string RegisterCliOnUserPath(string cliDir)
    {
        if (OperatingSystem.IsWindows())
        {
            var normalizedTarget = cliDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var current = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
            if (!IsCliOnUserPath(cliDir))
            {
                var updated = string.IsNullOrWhiteSpace(current) ? normalizedTarget
                    : current.TrimEnd().EndsWith(Path.PathSeparator) ? current + normalizedTarget : current + Path.PathSeparator + normalizedTarget;
                Environment.SetEnvironmentVariable("PATH", updated, EnvironmentVariableTarget.User);
            }
            return Localization.Strings.F("Settings.CliPathAddedNotice", normalizedTarget);
        }
        var binDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        Directory.CreateDirectory(binDir);
        var linkPath = Path.Combine(binDir, "termfold");
        if (File.Exists(linkPath)) File.Delete(linkPath);
        File.CreateSymbolicLink(linkPath, Path.Combine(cliDir, "termfold"));
        return Localization.Strings.F("Settings.CliPathLinkedNotice", linkPath);
    }
    private async void ProjectSettingsClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        if(Project is not {} project) { return; }
        var d = new FormDialog(Localization.Strings.T("Project.Title"));
        var name = d.Text(Localization.Strings.T("Project.Name"),project.Name); var directory = d.Path(Localization.Strings.T("Project.Dir"), project.Directory, null, d, folder: true);
        var favorite = d.Check(Localization.Strings.T("Project.Favorite"),project.IsFavorite);
        var worktreeSetup = d.Text(Localization.Strings.T("Project.WorktreeSetup"), project.WorktreeSetupCommand, Localization.Strings.T("Project.WorktreeSetupHint"));
        var env = d.Text(Localization.Strings.T("Project.Env"),FormDialog.FormatEnvironment(project.Environment),Localization.Strings.T("Settings.EnvHint"),true);
        var remove = new Button { Content = Localization.Strings.T("Project.Remove"), IsDanger = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        // One confirmation, the same one the sidebar menu asks, shown over this dialog.
        remove.Click += async (_,_) => await Guard(async () =>
        {
            var before = _projects.Count;
            await RemoveProjectFromListAsync(project, d);
            if (_projects.Count < before) d.Close(false);
        });
        d.Add(remove);
        d.Actions(() =>
        {
            if(!Directory.Exists(directory.Text)) { throw new DirectoryNotFoundException(Localization.Strings.T("Project.DirMissing")); }
            // The same rules as the rename dialog: empty restores the folder name, the length is capped and
            // a folder another project uses is refused.
            _catalog.Edit(project.Id, p =>
            {
                p.Directory = directory.Text!;
                p.Name = name.Text ?? "";
                p.IsFavorite = favorite.IsChecked == true;
                p.WorktreeSetupCommand = (worktreeSetup.Text ?? "").Trim();
                p.Environment = FormDialog.ParseEnvironment(env.Text);
            });
            return Task.CompletedTask;
        });
        if(await d.ShowDialog<bool>(this)) { RenderNavigation(); await RenderWorkspaceAsync(); await RefreshGitStatusAsync(force: true); }
    });
    private async void ToolsClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        var d = new FormDialog(Localization.Strings.T("Tools.Title"),620);
        var picker = d.Select(Localization.Strings.T("Tools.Select"),new[]{Localization.Strings.T("Tools.New")}.Concat(_tools.Select(t => t.Name)));
        var name = d.Text(Localization.Strings.T("Tools.Name")); var exe = d.Path(Localization.Strings.T("Tools.Exe"), "", Localization.Strings.T("Tools.ExeHint"), d, folder: false);
        var args = d.Text(Localization.Strings.T("Tools.Args"),"[]","[\"--flag\"]");
        var resume = d.Text(Localization.Strings.T("Tools.ResumeArgs"), "[]", Localization.Strings.T("Tools.ResumeHint"));
        var color = d.Text(Localization.Strings.T("Tools.ColorLabel"), "#7C8CFF", "#7C8CFF");
        var sshHost = d.Text(Localization.Strings.T("Tools.SshHost"), "");
        var sshPort = d.Number(Localization.Strings.T("Tools.SshPort"), 22, 1, 65535, 1);
        var sshUser = d.Text(Localization.Strings.T("Tools.SshUser"), "");
        var sshIdentity = d.Text(Localization.Strings.T("Tools.SshIdentity"), "");
        var sshProxy = d.Text(Localization.Strings.T("Tools.SshProxyJump"), "");
        var sshAlive = d.Number(Localization.Strings.T("Tools.SshAlive"), 30, 0, 3600, 5);
        var sshForwards = d.Text(Localization.Strings.T("Tools.SshForwards"), "", Localization.Strings.T("Tools.SshForwardsHint"), true);
        var env = d.Text(Localization.Strings.T("Tools.Env"),"",Localization.Strings.T("Settings.EnvHint"),true);
        picker.SelectionChanged += (_,_) =>
        {
            var t = picker.SelectedIndex > 0 ? _tools[picker.SelectedIndex-1] : null;
            name.Text = t?.Name ?? ""; exe.Text = t?.Executable ?? "";
            color.Text = t?.Color ?? "#7C8CFF";
            resume.Text = JsonSerializer.Serialize(t?.ResumeArguments ?? [], DesktopJsonContext.Instance.ListString);
            args.Text = JsonSerializer.Serialize(t?.Arguments ?? [], DesktopJsonContext.Instance.ListString); env.Text = t is null ? "" : FormDialog.FormatEnvironment(t.Environment);
            sshHost.Text = t?.Host ?? "";
            sshPort.Value = (decimal)Math.Clamp(t?.Port ?? 22, 1, 65535);
            sshUser.Text = t?.User ?? "";
            sshIdentity.Text = t?.IdentityFile ?? "";
            sshProxy.Text = t?.ProxyJump ?? "";
            sshAlive.Value = (decimal)Math.Clamp(t?.ServerAliveInterval ?? 30, 0, 3600);
            sshForwards.Text = t is null ? "" : string.Join("\n", t.ForwardingRules);
        };
        var importDiscovered = new Button { Content = Localization.Strings.T("Tools.ImportDiscovered"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        importDiscovered.Click += async (_, _) => await Guard(async () =>
        {
            var profiles = ShellDiscovery.Discover();
            if (profiles.Count == 0) return;
            var pickDlg = new FormDialog(Localization.Strings.T("Profile.PickTitle"), 520);
            var pickSelect = pickDlg.Select(Localization.Strings.T("Profile.SelectLabel"), profiles.Select(p => $"{p.Name}  ({p.Executable})"), 0);
            pickDlg.Actions(() =>
            {
                var chosen = profiles[Math.Clamp(pickSelect.SelectedIndex, 0, profiles.Count - 1)];
                picker.SelectedIndex = 0;
                name.Text = chosen.Name;
                exe.Text = chosen.Executable;
                args.Text = JsonSerializer.Serialize(chosen.Arguments, DesktopJsonContext.Instance.ListString);
                color.Text = "#56B6C2";
                return Task.CompletedTask;
            }, Localization.Strings.T("Dialog.Save"));
            await pickDlg.ShowDialog<bool>(d);
        });
        var delete = new Button { Content = Localization.Strings.T("Tools.Delete"), IsDanger = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        delete.Click += async (_,_) => await Guard(async () =>
        {
            if(picker.SelectedIndex > 0)
            {
                var tool = _tools[picker.SelectedIndex-1];
                if (!await ConfirmAsync(Localization.Strings.T("Tools.Delete"), Localization.Strings.F("Tools.DeleteConfirm", tool.Name), d)) return;
                _store.DeleteTool(tool.Id); _tools.Remove(tool); RenderNavigation(); d.Close(true);
            }
        });
        var btnRow = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        btnRow.Children.Add(importDiscovered);
        btnRow.Children.Add(delete);
        d.Add(btnRow);
        d.Note(Localization.Strings.T("Tools.Note"));
        d.Actions(() =>
        {
            if(string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(exe.Text)) { throw new ArgumentException(Localization.Strings.T("Tools.ValidationErr")); }
            var existing = picker.SelectedIndex > 0 ? _tools[picker.SelectedIndex-1] : null;
            var parsedColor = (color.Text ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(parsedColor, @"^#[0-9A-Fa-f]{6}$"))
                parsedColor = existing?.Color ?? "#7C8CFF";
            var forwardRules = (sshForwards.Text ?? "").Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var updated = new ToolProfile
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"), Name = name.Text.Trim(), Executable = exe.Text.Trim(),
                Arguments = FormDialog.ParseArguments(args.Text), ResumeArguments = FormDialog.ParseArguments(resume.Text), Environment = FormDialog.ParseEnvironment(env.Text),
                Color = parsedColor,
                RegionCheckEnabled = existing?.RegionCheckEnabled,
                AllowedRegions = existing?.AllowedRegions?.ToList(),
                Host = (sshHost.Text ?? "").Trim(),
                Port = sshPort.Value is { } rawPort ? (int)Math.Clamp((double)rawPort, 1, 65535) : 22,
                User = (sshUser.Text ?? "").Trim(),
                IdentityFile = (sshIdentity.Text ?? "").Trim(),
                ProxyJump = (sshProxy.Text ?? "").Trim(),
                ServerAliveInterval = sshAlive.Value is { } rawAlive ? (int)Math.Clamp((double)rawAlive, 0, 3600) : 30,
                ForwardingRules = forwardRules
            };
            if (updated.Host.Length > 0 && (updated.Executable.Length == 0 || string.Equals(Path.GetFileNameWithoutExtension(updated.Executable), "ssh", StringComparison.OrdinalIgnoreCase)))
            {
                updated.Executable = "ssh";
                var config = new SshHostConfig(updated.Host, updated.Host, updated.User, updated.Port, updated.IdentityFile,
                    updated.ProxyJump, updated.ServerAliveInterval,
                    forwardRules.Where(r => r.StartsWith("L:", StringComparison.OrdinalIgnoreCase)).Select(r => r[2..].Trim()).ToArray(),
                    forwardRules.Where(r => r.StartsWith("R:", StringComparison.OrdinalIgnoreCase)).Select(r => r[2..].Trim()).ToArray(),
                    forwardRules.Where(r => r.StartsWith("D:", StringComparison.OrdinalIgnoreCase)).Select(r => r[2..].Trim()).ToArray());
                updated.Arguments = SshConfigParser.BuildArguments(config).ToList();
            }
            _store.SaveTool(updated);
            if(existing is null) { _tools.Add(updated); }
            else { _tools[_tools.FindIndex(t => t.Id == existing.Id)] = updated; }
            RenderNavigation();
            return Task.CompletedTask;
        });
        await d.ShowDialog<bool>(this);
    });
    internal async Task ExportSettingsBundleAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Strings.T("Settings.Action.ExportBundle"),
            SuggestedFileName = "termfold-config.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType(Localization.Strings.T("Transfer.FilterJson")) { Patterns = ["*.json"] }]
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            if (!await ConfirmExportAsync(TransferFiles.Review(SettingsSyncService.BuildBundle(_store.LoadSettings())), this))
            {
                return;
            }
            await new SettingsSyncService(_store).ExportToFileAsync(path, _windowClosedCts.Token);
            Notice(Localization.Strings.F("Settings.BundleExported", Path.GetFileName(path)));
        }
        catch (Exception ex)
        {
            Notice(() => Localization.Strings.F("Settings.BundleFailed", ex.Message), true);
        }
    }

    /// <summary>Lists the commands, arguments, addresses and variables the file will hold; the user knows which are secret.</summary>
    private async Task<bool> ConfirmExportAsync(IReadOnlyList<string> lines, Window owner)
    {
        if (lines.Count == 0)
        {
            return true;
        }
        var dialog = new FormDialog(Localization.Strings.T("Transfer.ReviewTitle"), 620);
        dialog.Note(Localization.Strings.T("Transfer.ReviewNote"));
        dialog.Text(Localization.Strings.T("Transfer.ReviewList"), string.Join("\n", lines), multiline: true).IsReadOnly = true;
        dialog.Actions(() => Task.CompletedTask, Localization.Strings.T("Settings.Btn.Export"));
        return await dialog.ShowDialog<bool>(owner);
    }

    private static string DescribeImport(ImportPreview preview) =>
        Localization.Strings.F("Transfer.PreviewFmt", preview.Added, preview.Updated, preview.Removed)
        + (preview.Changes.Count == 0 ? "" : "\n" + Localization.Strings.F("Transfer.PreviewSettings", preview.Changes.Count, string.Join(", ", preview.Changes)));

    private static string ImportError(Exception ex) => ex is TransferKindException kind
        ? Localization.Strings.T(kind.Actual == TransferKind.Full ? "Transfer.IsFullExport" : "Transfer.IsSettingsBundle") : ex.Message;

    /// <summary>Puts everything the last import wrote back the way it was.</summary>
    private async Task UndoImportAsync()
    {
        if (_store.RestoreImportBackup())
        {
            await ReloadAfterImportAsync();
            Notice(Localization.Strings.T("Transfer.Restored"));
        }
    }

    private async Task ReloadAfterImportAsync()
    {
        _catalog.Reload(); _tools = _store.LoadTools().ToList();
        var stored = _store.LoadSettings();
        var previous = _settings;
        _settings = stored;
        _savedSettings = SettingsMerge.Clone(stored);
        ApplySettingsChange(previous, stored, editedHere: false);
        TellOtherWindows(stored);
        foreach (var window in ((App)Application.Current!).Windows.Where(w => w != this))
        {
            window._tools = _store.LoadTools().ToList();
        }
        NormalizePanes();
        _workspaceKey = "";
        RenderNavigation();
        await RenderWorkspaceAsync();
    }

    internal async Task ImportSettingsBundleAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localization.Strings.T("Settings.Action.ImportBundle"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Localization.Strings.T("Transfer.FilterJson")) { Patterns = ["*.json"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        try
        {
            var hadKey = !string.IsNullOrWhiteSpace(_settings.AiApiKey);
            FlushPendingSettings();
            var service = new SettingsSyncService(_store);
            var preview = await service.PreviewAsync(path, overwriteKeybindings: true, _windowClosedCts.Token);
            if (!await ConfirmAsync(Localization.Strings.T("Settings.Action.ImportBundle"), DescribeImport(preview)))
            {
                return;
            }
            await service.ImportFromFileAsync(path, overwriteKeybindings: true, _windowClosedCts.Token);
            await ReloadAfterImportAsync();
            var messageKey = hadKey && string.IsNullOrWhiteSpace(_settings.AiApiKey)
                ? "Settings.BundleImportedKeyCleared" : "Settings.BundleImported";
            Notice(() => Localization.Strings.F(messageKey, Path.GetFileName(path)), () => Localization.Strings.T("Common.Undo"), UndoImportAsync, persist: true);
        }
        catch (Exception ex)
        {
            Notice(() => Localization.Strings.F("Settings.BundleFailed", ImportError(ex)), true);
        }
    }

    private async void TransferClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        var d = new FormDialog(Localization.Strings.T("Transfer.Title"),450);
        d.Note(Localization.Strings.T("Transfer.Note"));
        var export = new Button { Content = Localization.Strings.T("Transfer.Export"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        export.Click += async (_,_) => await Guard(async () =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = Localization.Strings.T("Transfer.ExportTitle"), SuggestedFileName = "termfold.json", DefaultExtension = "json" });
            if(file?.TryGetLocalPath() is {} path && await ConfirmExportAsync(TransferFiles.Review(_store.LoadSnapshot()), d)) { await _store.ExportAsync(path); Notice(Localization.Strings.T("Transfer.Exported")); d.Close(true); }
        });
        var import = new Button { Content = Localization.Strings.T("Transfer.Import"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        import.Click += async (_,_) => await Guard(async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Localization.Strings.T("Transfer.ImportTitle"), AllowMultiple = false, FileTypeFilter = new[]{ new FilePickerFileType(Localization.Strings.T("Transfer.FilterJson")) { Patterns = new[]{"*.json"} } } });
            if(files.FirstOrDefault()?.TryGetLocalPath() is {} path)
            {
                try
                {
                    var preview = await _store.PreviewImportAsync(path);
                    if (!await ConfirmAsync(Localization.Strings.T("Transfer.ImportTitle"), DescribeImport(preview), d))
                    {
                        return;
                    }
                    await _store.ImportAsync(path);
                }
                catch (TransferKindException ex)
                {
                    Notice(() => ImportError(ex), true);
                    return;
                }
                _sessions = await ListWindowSessionsAsync();
                await ReloadAfterImportAsync();
                await RefreshGitStatusAsync(force: true);
                Notice(() => Localization.Strings.T("Transfer.Imported"), () => Localization.Strings.T("Common.Undo"), UndoImportAsync, persist: true); d.Close(true);
            }
        });
        d.Add(export); d.Add(import);
        var exportDiag = new Button { Content = Localization.Strings.T("Diagnostics.ExportBtn"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        exportDiag.Click += async (_, _) => await Guard(async () => { await ExportDiagnosticsAsync(); d.Close(true); });
        d.Add(exportDiag);
        await d.ShowDialog<bool>(this);
    });

    private async void ExportDiagnosticsClick(object? s, RoutedEventArgs e) => await Guard(ExportDiagnosticsAsync);

    internal async Task ExportDiagnosticsAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Strings.T("Diagnostics.ExportTitle"),
            SuggestedFileName = $"termfold-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType(Localization.Strings.T("Diagnostics.FilterZip")) { Patterns = ["*.zip"] }]
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        var logCount = await DiagnosticsExporter.ExportAsync(
            path,
            Program.DataDirectory,
            AppVersion.Current,
            C<TextBlock>("HostStatus").Text ?? "",
            _sessions.Count,
            _updates.State);
        RevealExportedFile(path);
        Notice(Localization.Strings.F("Diagnostics.Exported", logCount));
    }

    private static void RevealExportedFile(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, Arguments = $"/select,\"{fullPath}\"" });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open") { ArgumentList = { "-R", fullPath } });
            else if (Path.GetDirectoryName(fullPath) is { } dir)
                Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { dir } });
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Opening file manager for exported file failed");
        }
    }
    private PaletteUsage? _paletteUsage;

    private async void CommandClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        var d = new FormDialog(Localization.Strings.T("Palette.Title"),620);
        // The search box leads the dialog, with no form label in front of it: typing is the whole interaction.
        var search = d.Add(new AtomUI.Desktop.Controls.LineEdit { PlaceholderText = Localization.Strings.T("Palette.SearchHint"), IsClearButtonEnabled = true, Classes = { "palette-search" } });
        var list = new StackPanel { Spacing = 4 };
        d.Add(new ScrollViewer { Content = list, MaxHeight = 440, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        var usage = _paletteUsage ??= new PaletteUsage(Path.Combine(Program.DataDirectory, "palette-usage.tsv"));
        // Static commands are keyed by their localization key, so their history survives a language switch.
        static (string Key, string Title, string? HintId, Func<Task> Run) P(string key, Func<Task> run) =>
            (key, Localization.Strings.T(key), ShortcutIdForPaletteKey(key), run);
        static string? ShortcutIdForPaletteKey(string key) => key switch
        {
            "Palette.NewSession" => "terminal.new",
            "Palette.NewWorkspace" => "workspace.new",
            "Palette.SplitVertical" => "pane.split-vertical",
            "Palette.SplitHorizontal" => "pane.split-horizontal",
            "Palette.ToggleZoom" => "pane.zoom",
            "Palette.SearchTerminal" => "terminal.search",
            "Palette.RenameSession" => "session.rename",
            "Palette.CloseSession" => "session.close",
            "Palette.OpenFolder" => "folder.open",
            "Palette.ToggleInspector" => "inspector.toggle",
            "Palette.NewTool" => "terminal.pick-tool",
            "Palette.AddProject" => "project.add",
            "Palette.Settings" => "window.settings",
            "Palette.ToggleSidebar" => "sidebar.toggle",
            "Palette.FilterProjects" => "project.filter",
            "Palette.Broadcast" => "pane.broadcast",
            "Palette.NextAttention" => "attention.next",
            "Palette.NewWindow" => "Window.NewWindow",
            _ => null
        };
        var commandHistory = _store.LoadCommandHistory(200);
        var actions = new List<(string Key,string Title,string? HintId,Func<Task> Run)>
        {
            P("Palette.NewSession",NewSessionAsync),
            P("Palette.NewWorkspace",NewWorkspaceAsync),
            P("Palette.SplitVertical",() => ExecuteShortcutAsync("pane.split-vertical")),
            P("Palette.SplitHorizontal",() => ExecuteShortcutAsync("pane.split-horizontal")),
            P("Palette.SinglePane",SinglePaneAsync),
            P("Palette.ToggleZoom",() => { TogglePaneZoom(); return Task.CompletedTask; }),
            P("Palette.NewProfile",LaunchDiscoveredProfileAsync),
            P("Palette.ExportOutput",() => ExportTerminalOutputAsync()),
            P("Palette.NewWindow",OpenNewWindowAsync),
            P("Palette.RestartSession",() => Session is {} restartTarget ? RestartSessionAsync(restartTarget.Id) : Task.CompletedTask),
            P("Palette.ResumeSession",() => Session is {} resumeTarget ? RestartSessionAsync(resumeTarget.Id, resume: true) : Task.CompletedTask),
            P("Palette.RestartWorkspace",() => WorkspaceLayout.Current(_layout) is {} restartWorkspace ? RestartWorkspaceAsync(restartWorkspace) : Task.CompletedTask),
            P("Palette.SearchTerminal",() => { OpenTerminalFind(); return Task.CompletedTask; }),
            P("Palette.RenameSession",RenameSelectedSessionAsync),
            P("Palette.CloseSession",Session is {} closing ? () => CloseSessionAsync(closing.Id) : () => Task.CompletedTask),
            P("Palette.OpenFolder",OpenWorkspaceFolderAsync),
            P("Palette.ToggleInspector",() => { InspectorClick(this,new RoutedEventArgs()); return Task.CompletedTask; }),
            P("Palette.NewTool",() => ExecuteShortcutAsync("terminal.pick-tool")),
            P("Palette.AddProject",() => { AddProjectClick(this,new RoutedEventArgs()); return Task.CompletedTask; }),
            P("Palette.About",ShowAboutAsync),
            P("Palette.Settings",() => { SettingsClick(this,new RoutedEventArgs()); return Task.CompletedTask; }),
            P("Palette.Tools",() => { ToolsClick(this,new RoutedEventArgs()); return Task.CompletedTask; }),
            P("Palette.ProjectSettings",() => { ProjectSettingsClick(this,new RoutedEventArgs()); return Task.CompletedTask; }),
            P("Palette.ToggleTheme",() => { ThemeClick(this,new RoutedEventArgs()); return Task.CompletedTask; }),
            P("Palette.ToggleSidebar",() => { ToggleSidebar(); return Task.CompletedTask; }),
            P("Palette.FilterProjects",() => { ShowProjectFilter(true); return Task.CompletedTask; }),
            P("Palette.Shortcuts",ShowShortcutsDialogAsync),
            P("Palette.RestartHost",RestartIdleHostAsync),
            P("Palette.ReopenClosed",ReopenLastClosedAsync),
            P("Palette.NextAttention",JumpToNextAttentionAsync),
            P("Palette.NewWorktree",NewWorktreeSessionAsync),
            P("Palette.ManageWorktrees",ShowWorktreeManagerAsync),
            P("Palette.OpenSftp",OpenSftpPanelAsync),
            P("Palette.RunTemplate",ShowRunTemplateDialogAsync),
            P("Palette.ManageTemplates",ShowCommandTemplatesDialogAsync),
            P("Palette.Broadcast", ChooseBroadcastAsync),
            P("Palette.TileGrid",() => ApplyTilingPresetAsync("grid")),
            P("Palette.TileTall",() => ApplyTilingPresetAsync("tall")),
            P("Palette.TileFat",() => ApplyTilingPresetAsync("fat")),
            P("Palette.SaveLayout",SaveLayoutTemplateDialogAsync),
            P("Palette.ApplyLayout",ApplyLayoutTemplateDialogAsync),
            P("Palette.ExplorerMenu",ToggleExplorerContextMenuAsync),
            P("Palette.ExportDiagnostics",ExportDiagnosticsAsync),
            P("Palette.Quit",() => { Quit(); return Task.CompletedTask; }),
            P("Palette.QuitAll",QuitAllAsync)
        };
        if (Session is { } currentPane)
        {
            actions.Add(("pane-move-new", Localization.Strings.T("Palette.MovePaneToNewWorkspace"), null,
                () => MovePaneToWorkspaceAsync(currentPane.Id, null)));
            foreach (var targetWorkspace in _layout.WorkspaceTabs.Where(w =>
                w.Id != _layout.SelectedWorkspaceId && w.ProjectId == currentPane.ProjectId))
            {
                var workspaceId = targetWorkspace.Id;
                actions.Add(("pane-move:" + workspaceId,
                    Localization.Strings.F("Palette.MovePaneToWorkspace", targetWorkspace.Name), null,
                    () => MovePaneToWorkspaceAsync(currentPane.Id, workspaceId)));
            }
        }
        foreach (var command in ShortcutMap.ExtraPaletteCommands)
            actions.Add(("shortcut:" + command.Id, command.Label, command.Id, () => ExecuteShortcutAsync(command.Id)));
        foreach (var (_, label, preset) in BuildDefaultShellChoices())
        {
            var capturedTool = preset;
            actions.Add(("preset:" + label, Localization.Strings.F("Palette.NewWithPreset", label), null, () => CreateShellAsync(explicitTool: capturedTool)));
        }
        foreach (var tpl in _settings.CommandTemplates
            .Where(t => t.Scope == "global"
                || (t.Scope == "project" && t.ScopeId == Project?.Id)
                || (t.Scope == "session" && t.ScopeId == Session?.Id)))
        {
            var captured = tpl;
            var expanded = ExpandCommandTemplate(captured.Command, Session, Project).Replace("\r", " ").Replace("\n", " ").Trim();
            var preview = expanded.Length > 42 ? expanded[..42] + "…" : expanded;
            actions.Add(("template:" + captured.Name, Localization.Strings.F("Palette.RunTemplateItem", captured.Name, preview),
                string.IsNullOrWhiteSpace(captured.ShortcutId) ? null : captured.ShortcutId, async () =>
            {
                var expandedRun = await ExpandCommandTemplateInteractiveAsync(captured.Command, Session, Project);
                if (expandedRun is null) return;
                var payload = expandedRun.TrimEnd('\r', '\n') + (captured.AutoExecute ? "\r" : "");
                await SendTextToActivePaneAsync(payload, broadcastTemplate: true);
            }));
        }
        foreach (var schemeId in TerminalPalettes.Ids)
        {
            var capturedScheme = schemeId;
            var label = TerminalPalettes.DisplayLabel(capturedScheme);
            var activeMark = string.Equals(_settings.TerminalColorScheme, capturedScheme, StringComparison.OrdinalIgnoreCase) ? " ✓" : "";
            actions.Add(("scheme:" + capturedScheme, Localization.Strings.F("Palette.SwitchColorScheme", label + activeMark), null, () =>
            {
                _settings.TerminalColorScheme = capturedScheme;
                SaveSettings();
                ApplySurfaceAppearance();
                Notice(Localization.Strings.F("Palette.ColorSchemeApplied", label));
                return Task.CompletedTask;
            }));
        }
        // Only static commands are aliases. Two identically named terminals are distinct destinations.
        var unique = actions.GroupBy(action => action.Title, StringComparer.Ordinal).Select(group => group.First()).ToList();
        var projectNames = _projects.ToDictionary(p => p.Id, p => p.Name);
        var owners = new Dictionary<string, string>();
        foreach (var workspace in _layout.WorkspaceTabs)
        {
            foreach (var id in PaneLayout.SessionIds(workspace.Panes)) owners.TryAdd(id, workspace.Name);
            var title = string.Join(" / ", projectNames.GetValueOrDefault(workspace.ProjectId), workspace.Name);
            unique.Add(("workspace:" + workspace.Id, Localization.Strings.F("Palette.SwitchWorkspace", title), null, () => SelectWorkspaceAsync(workspace)));
        }
        var destinations = _sessions.Where(session => session.ProjectId is not null && projectNames.ContainsKey(session.ProjectId))
            .Select(session => new PaletteDestination(session.Id, projectNames[session.ProjectId!], owners.GetValueOrDefault(session.Id),
                DisplayPaneTitle(session), session.State, session.AgentState, session.LastCommandExitCode, session.AttentionAt)).ToArray();
        async Task Jump(string id, bool attentionOnly)
        {
            var target = _sessions.FirstOrDefault(candidate => candidate.Id == id);
            if (target?.ProjectId is not { } project || !_projects.Any(p => p.Id == project)
                || (attentionOnly && !PaletteDestination.NeedsAttention(target.State, target.AgentState, target.LastCommandExitCode)))
            {
                Notice(() => Localization.Strings.T("Palette.TargetChanged"), true);
                return;
            }
            await SelectSessionAsync(target);
        }
        foreach (var item in destinations)
            unique.Add(("session:" + item.Id, Localization.Strings.F("Palette.SwitchSession", item.Label), null, () => Jump(item.Id, false)));
        var buttons = new List<Button>();
        var current = 0;
        List<(string Key, string Title, string? HintId, Func<Task> Run)> visible = [];

        void Highlight()
        {
            for (var i = 0; i < buttons.Count; i++)
            {
                if (i == current) buttons[i].Classes.Add("active");
                else buttons[i].Classes.Remove("active");
            }
            if (buttons.Count > 0) buttons[current].BringIntoView();
        }
        void Move(int delta)
        {
            if (buttons.Count == 0) return;
            current = (current + delta + buttons.Count) % buttons.Count;
            Highlight();
        }
        void Execute(int index)
        {
            if (index < 0 || index >= buttons.Count) return;
            var action = visible[index].Run;
            usage.Record(visible[index].Key);
            d.Close(true);
            _ = Guard(action);
        }

        void Filter()
        {
            var text = (search.Text ?? "").Trim();
            if (text.StartsWith('#'))
            {
                var query = text[1..].Trim();
                var nowHash = DateTimeOffset.UtcNow;
                var templatesByName = _settings.CommandTemplates.GroupBy(t => t.Name, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                visible = unique
                    .Where(action => action.Key.StartsWith("template:", StringComparison.Ordinal))
                    .Select((action, order) =>
                    {
                        var name = action.Key["template:".Length..];
                        templatesByName.TryGetValue(name, out var template);
                        var match = query.Length == 0 ? 1 : PaletteUsage.Match(action.Title, query);
                        return (action, order, match, pinned: template?.Pinned == true,
                            categoryMatch: query.Length > 0 && template is not null
                                && template.Category.Contains(query, StringComparison.OrdinalIgnoreCase),
                            used: usage.Score(action.Key, nowHash));
                    })
                    .Where(item => item.match > 0 || item.categoryMatch)
                    .OrderByDescending(item => item.pinned)
                    .ThenByDescending(item => item.match)
                    .ThenByDescending(item => item.used)
                    .ThenBy(item => item.order)
                    .Select(item => item.action).ToList();
            }
            else if (text.StartsWith('>'))
            {
                var query = text[1..].Trim();
                visible = commandHistory
                    .Where(e => query.Length == 0 || PaletteUsage.Match(e.Command, query) > 0
                        || e.Command.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .Select(e =>
                    {
                        var entry = e;
                        return ("history:" + entry.Id, entry.Command, (string?)null,
                            (Func<Task>)(() => SendTextToActivePaneAsync(entry.Command + "\r")));
                    }).ToList();
            }
            else if (text.StartsWith('!') || text.StartsWith('！'))
            {
                visible = [];
                foreach (var item in PaletteDestination.Pending(destinations, text[1..]))
                {
                    var reason = item.Agent == AgentStates.Blocked ? Localization.Strings.T("Palette.Blocked")
                        : Localization.Strings.F("Palette.Failed", item.ExitCode);
                    visible.Add(("session:" + item.Id, $"{reason}  ·  {item.Label}", null, () => Jump(item.Id, true)));
                }
            }
            else
            {
                // Match quality first, then how often and how recently the command was used, then
                // the list's own order -- so an empty query shows the user's habits on top.
                var now = DateTimeOffset.UtcNow;
                visible = unique
                    .Select((action, order) => (action, order, match: PaletteUsage.Match(action.Title, text), used: usage.Score(action.Key, now)))
                    .Where(item => item.match > 0)
                    .OrderByDescending(item => item.match)
                    .ThenByDescending(item => item.used)
                    .ThenBy(item => item.order)
                    .Select(item => item.action).ToList();
            }
            current = 0; buttons.Clear(); list.Children.Clear();
            if (visible.Count == 0)
            {
                list.Children.Add(new AtomUI.Desktop.Controls.Empty { Description = Localization.Strings.T("Palette.NoMatch"), PresetImage = AtomUI.Controls.PresetEmptyImage.Simple, SizeType = AtomUI.SizeType.Small });
                return;
            }
            foreach (var action in visible)
            {
                var hint = action.HintId is null ? "" : ShortcutMap.Hint(_shortcuts, action.HintId);
                object content = action.Title;
                if (hint.Length > 0)
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
                    row.Children.Add(new TextBlock
                    {
                        Text = action.Title, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                        TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
                    });
                    var hintLabel = new TextBlock
                    {
                        Text = hint,
                        Classes = { "secondary", "status" },
                        FontFamily = new Avalonia.Media.FontFamily("Cascadia Mono, Consolas, monospace"),
                        Opacity = 0.65,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                    };
                    Grid.SetColumn(hintLabel, 1);
                    row.Children.Add(hintLabel);
                    content = row;
                }
                var button = new Button
                {
                    ButtonType = AtomUI.Desktop.Controls.ButtonType.Text,
                    Content = content,
                    HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                    Classes = { "nav" }
                };
                var index = buttons.Count;
                button.Click += (_, _) => Execute(index);
                button.PointerEntered += (_, _) => { current = index; Highlight(); };
                buttons.Add(button); list.Children.Add(button);
            }
            Highlight();
        }

        d.AddHandler(KeyDownEvent, (_, keyEvent) =>
        {
            if (keyEvent.Key == Key.Down) { keyEvent.Handled = true; Move(1); }
            else if (keyEvent.Key == Key.Up) { keyEvent.Handled = true; Move(-1); }
            else if (keyEvent.Key == Key.Enter) { keyEvent.Handled = true; Execute(current); }
        }, RoutingStrategies.Tunnel);
        search.TextChanged += (_, _) => Filter();
        Filter();
        search.Focus();
        await d.ShowDialog<bool>(this);
    });
    private async void DiagnoseClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        var target = C<TextBlock>("DiagnosticText"); target.Text = Localization.Strings.T("Inspector.Diagnosing");
        Motion.Pulse(target, true);
        try
        {
            var exe = Session?.Executable ?? _tools.FirstOrDefault()?.Executable ?? "pwsh.exe";
            var cwd = Session?.WorkingDirectory ?? Project?.Directory ?? Environment.CurrentDirectory;
            var preset = _tools.FirstOrDefault(t => t.Executable == exe) ?? new ToolProfile { Executable = exe };
            var environment = Session?.Launch.Environment ?? EnvironmentResolver.Resolve(_settings,preset,Project);
            var result = await new DiagnosticsService().CheckAsync(preset,cwd,environment);
            target.Text = Localization.Strings.F("Diagnose.ResultFmt", Localization.Strings.T(result.WorkingDirectoryExists ? "Diagnose.Exists" : "Diagnose.Missing"), result.Executable.FullPath ?? result.Executable.Error ?? "", result.Version.Version ?? result.Version.Error ?? "", Localization.Strings.T(string.IsNullOrWhiteSpace(_settings.GlobalProxy) ? "Diagnose.NotConfigured" : "Diagnose.Configured"), _settings.GlobalEnvironment.Count, Project?.Environment.Count ?? 0);
        }
        finally { Motion.Pulse(target, false); }
    });
    internal async Task ShowCommandTemplatesDialogAsync()
    {
        var d = new FormDialog(Localization.Strings.T("Templates.Title"), 620);
        var templates = _settings.CommandTemplates;
        var picker = d.Select(Localization.Strings.T("Templates.Select"), new[] { Localization.Strings.T("Templates.New") }.Concat(templates.Select(t => $"[{t.Scope}] {t.Name}")));
        var name = d.Text(Localization.Strings.T("Templates.Name"));
        var scope = d.Select(Localization.Strings.T("Templates.Scope"), new[] { "global", "project", "session" }, 0);
        var cmd = d.Text(Localization.Strings.T("Templates.Command"), "", Localization.Strings.T("Templates.CommandHint"), true);
        var autoExec = d.Check(Localization.Strings.T("Templates.AutoExec"), true);
        var category = d.Text(Localization.Strings.T("Templates.Category"), "", Localization.Strings.T("Templates.CategoryHint"));
        var pinned = d.Check(Localization.Strings.T("Templates.Pinned"), false);
        var shortcutId = d.Text(Localization.Strings.T("Templates.ShortcutId"), "", Localization.Strings.T("Templates.ShortcutIdHint"));
        picker.SelectionChanged += (_, _) =>
        {
            var t = picker.SelectedIndex > 0 ? templates[picker.SelectedIndex - 1] : null;
            name.Text = t?.Name ?? "";
            scope.SelectedIndex = t?.Scope switch { "project" => 1, "session" => 2, _ => 0 };
            cmd.Text = t?.Command ?? "";
            autoExec.IsChecked = t?.AutoExecute ?? true;
            category.Text = t?.Category ?? "";
            pinned.IsChecked = t?.Pinned ?? false;
            shortcutId.Text = t?.ShortcutId ?? "";
        };
        var del = new Button { Content = Localization.Strings.T("Templates.Delete"), IsDanger = true, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        del.Click += (_, _) =>
        {
            if (picker.SelectedIndex <= 0) return;
            var removedId = templates[picker.SelectedIndex - 1].Id;
            _settings.CommandTemplates.RemoveAll(t => t.Id == removedId);
            SaveSettings();
            d.Close(true);
        };
        d.Add(del);
        d.Actions(() =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(cmd.Text))
                throw new ArgumentException(Localization.Strings.T("Templates.ValidationErr"));
            var existing = picker.SelectedIndex > 0 ? templates[picker.SelectedIndex - 1] : null;
            var sc = scope.SelectedIndex switch { 1 => "project", 2 => "session", _ => "global" };
            var scopeId = sc == "global" ? null
                : existing is not null && existing.Scope == sc && !string.IsNullOrWhiteSpace(existing.ScopeId) ? existing.ScopeId
                : sc == "project" ? Project?.Id : Session?.Id;
            if (sc != "global" && string.IsNullOrWhiteSpace(scopeId))
                throw new ArgumentException(Localization.Strings.T(sc == "project" ? "Notice.SelectProjectFirst" : "Notice.NoActiveSession"));
            var item = new CommandTemplate
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Name = name.Text.Trim(),
                Command = cmd.Text,
                Scope = sc,
                ScopeId = scopeId,
                AutoExecute = autoExec.IsChecked == true,
                Category = (category.Text ?? "").Trim(),
                Pinned = pinned.IsChecked == true,
                ShortcutId = (shortcutId.Text ?? "").Trim()
            };
            // Found by id: another window may have changed the list while this dialog was open.
            var at = _settings.CommandTemplates.FindIndex(t => t.Id == item.Id);
            if (at < 0)
            {
                _settings.CommandTemplates.Add(item);
            }
            else
            {
                _settings.CommandTemplates[at] = item;
            }
            SaveSettings();
            return Task.CompletedTask;
        });
        await d.ShowDialog<bool>(this);
    }

    internal async Task ShowRunTemplateDialogAsync()
    {
        var applicable = _settings.CommandTemplates
            .Where(t => t.Scope == "global"
                || (t.Scope == "project" && t.ScopeId == Project?.Id)
                || (t.Scope == "session" && t.ScopeId == Session?.Id))
            .ToList();
        if (applicable.Count == 0)
        {
            Notice(Localization.Strings.T("Templates.NoneNotice"));
            return;
        }
        var d = new FormDialog(Localization.Strings.T("Templates.RunTitle"), 560);
        var picker = d.Select(Localization.Strings.T("Templates.Select"), applicable.Select(t => $"[{t.Scope}] {t.Name}"), 0);
        var preview = d.Text(Localization.Strings.T("Templates.Preview"), ExpandCommandTemplate(applicable[0].Command, Session, Project), multiline: true);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedIndex >= 0)
                preview.Text = ExpandCommandTemplate(applicable[picker.SelectedIndex].Command, Session, Project);
        };
        d.Actions(async () =>
        {
            var chosen = applicable[Math.Clamp(picker.SelectedIndex, 0, applicable.Count - 1)];
            var expandedRun = await ExpandCommandTemplateInteractiveAsync(chosen.Command, Session, Project);
            if (expandedRun is null) return;
            var textToSend = expandedRun.TrimEnd('\r', '\n') + (chosen.AutoExecute ? "\r" : "");
            await SendTextToActivePaneAsync(textToSend, broadcastTemplate: true);
        }, Localization.Strings.T("Templates.SendBtn"));
        await d.ShowDialog<bool>(this);
    }

    private Task ToggleExplorerContextMenuAsync()
    {
        if (!Interop.WindowsExplorerContextMenu.IsSupported()) { Notice(Localization.Strings.T("Explorer.WindowsOnly")); return Task.CompletedTask; }
        if (Interop.WindowsExplorerContextMenu.IsInstalled())
        {
            Interop.WindowsExplorerContextMenu.Uninstall();
            Notice(Localization.Strings.T("Explorer.Removed"));
            return Task.CompletedTask;
        }
        var exe = Environment.ProcessPath ?? "TermFold.exe";
        Interop.WindowsExplorerContextMenu.Install(exe, Localization.Strings.T("Explorer.MenuLabel"));
        Notice(Localization.Strings.T("Explorer.Registered"));
        return Task.CompletedTask;
    }

    private async void GitClick(object? s, RoutedEventArgs e) => await RefreshGitStatusAsync(force: true);
    private static async Task<string> RunCommandAsync(string executable,IEnumerable<string> arguments,string cwd,int timeout)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Directory.Exists(cwd) ? cwd : Environment.CurrentDirectory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach(var arg in arguments) { start.ArgumentList.Add(arg); }
        using var process = Process.Start(start) ?? throw new InvalidOperationException(Localization.Strings.T("Diagnostics.StartFailed"));
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        try { await process.WaitForExitAsync(cancellation.Token); }
        catch(OperationCanceledException) { process.Kill(true); return Localization.Strings.T("Diagnostics.TimedOut"); }
        var output = (await stdout + "\n" + await stderr).Trim(); return output.Length > 12000 ? output[..12000] + "\n…" : output;
    }
}
