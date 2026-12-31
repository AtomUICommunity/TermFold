namespace TermFold.Data;

public sealed class ProjectProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Directory { get; set; } = "";
    public bool IsFavorite { get; set; }
    public Dictionary<string, string> Environment { get; set; } = new();
    /// <summary>Optional command run in a newly created worktree after its first terminal opens.</summary>
    public string WorktreeSetupCommand { get; set; } = "";
    /// <summary>Hash of the .termfold.json content the user trusted for this project.</summary>
    public string TrustedManifestHash { get; set; } = "";

    public ProjectProfile() { }
    public ProjectProfile(string id, string name, string directory, bool isFavorite = false)
        => (Id, Name, Directory, IsFavorite) = (id, name, directory, isFavorite);

    /// <summary>
    /// A separate copy to edit and save in place of this one. Every field is copied, including any added
    /// later, so an edit of one field never drops the others.
    /// </summary>
    public ProjectProfile Clone()
    {
        var copy = (ProjectProfile)MemberwiseClone();
        copy.Environment = new Dictionary<string, string>(Environment);
        return copy;
    }
}

public sealed class ToolProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Executable { get; set; } = "";
    public List<string> Arguments { get; set; } = new();
    // Used only for an explicitly requested resume; ordinary launches keep Arguments.
    public List<string> ResumeArguments { get; set; } = new();
    public Dictionary<string, string> Environment { get; set; } = new();
    public string Color { get; set; } = "#7C8CFF";
    /// <summary>Null uses the built-in preset default for this tool; true/false overrides pre-launch region detection.</summary>
    public bool? RegionCheckEnabled { get; set; }
    /// <summary>Null uses the built-in preset default; non-null specifies allowed ISO 3166-1 alpha-2 country/region codes.</summary>
    public List<string>? AllowedRegions { get; set; }
    /// <summary>Visual SSH target fields (optional; legacy presets leave them empty).</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string User { get; set; } = "";
    public string IdentityFile { get; set; } = "";
    public string ProxyJump { get; set; } = "";
    public int ServerAliveInterval { get; set; } = 30;
    public List<string> ForwardingRules { get; set; } = new();

    public ToolProfile Clone()
    {
        var copy = (ToolProfile)MemberwiseClone();
        copy.Arguments = [.. Arguments];
        copy.ResumeArguments = [.. ResumeArguments];
        copy.Environment = new Dictionary<string, string>(Environment, Environment.Comparer);
        copy.AllowedRegions = AllowedRegions?.ToList();
        copy.ForwardingRules = [.. ForwardingRules];
        return copy;
    }
}

public sealed class AppSettings
{
    public string Language { get; set; } = "zh-CN";
    public string Theme { get; set; } = "dark";
    public string ColorTheme { get; set; } = "termfold";
    public string DefaultShell { get; set; } = OperatingSystem.IsWindows() ? "powershell" : "bash";
    public double FontSize { get; set; } = 14;
    /// <summary>Terminal line-height multiplier applied to the measured font height (1.0 = default).</summary>
    public double TerminalLineHeight { get; set; } = 1.0;
    /// <summary>Scrollback buffer size in lines; clamped to 1000..50000 when applied.</summary>
    public int ScrollbackLines { get; set; } = 10000;
    public bool TerminalLigatures { get; set; }
    /// <summary>bar, block or underline.</summary>
    public string CursorStyle { get; set; } = "bar";
    /// <summary>Empty follows the active terminal palette; otherwise #RRGGBB.</summary>
    public string CursorColor { get; set; } = "";
    public bool ConfirmMultiLinePaste { get; set; } = true;
    public bool ShowPromptGutter { get; set; } = true;
    /// <summary>Optional local command that explains the last failed command; empty disables it.</summary>
    public string ErrorExplainCommand { get; set; } = "";
    /// <summary>OpenAI-compatible chat completions endpoint; empty falls back to <see cref="ErrorExplainCommand"/>.</summary>
    public string AiApiEndpoint { get; set; } = "";
    /// <summary>Optional API key for the endpoint. Never exported in a settings sync bundle.</summary>
    public string AiApiKey { get; set; } = "";
    /// <summary>Model name sent to the AI endpoint, for example deepseek-chat or qwen2.5-coder:7b.</summary>
    public string AiModel { get; set; } = "";
    /// <summary>Space around the terminal text in pixels, all four sides; 0 keeps the default inset (12, 6, 8, 8).</summary>
    public double TerminalPadding { get; set; }
    public string FontFamily { get; set; } = "Cascadia Mono";
    /// <summary>Optional CJK fallback font family appended to the terminal font fallback chain.</summary>
    public string CjkFontFamily { get; set; } = "";
    /// <summary>Optional Nerd/Symbol fallback font family appended after CJK; empty auto-detects installed Nerd Fonts.</summary>
    public string SymbolFontFamily { get; set; } = "";
    /// <summary>
    /// Terminal cursor blink. Off drops the terminal to a single repaint per output, which measured about
    /// 1% of one core lower idle CPU on a 1440x900 window.
    /// </summary>
    public bool CursorBlink { get; set; } = true;
    /// <summary>Interface motion (notices, panes, dialogs). Off applies every end state at once.</summary>
    public bool EnableAnimations { get; set; } = true;
    public string TerminalBackground { get; set; } = "theme";
    /// <summary>ANSI 16-color terminal palette id ("auto" follows Light/Dark theme).</summary>
    public string TerminalColorScheme { get; set; } = "auto";
    /// <summary>Optional local image path rendered behind the terminal canvas.</summary>
    public string TerminalBackgroundImage { get; set; } = "";
    /// <summary>Opacity (0-100) of the terminal background image so text stays readable.</summary>
    public double TerminalBackgroundImageOpacity { get; set; } = 20;
    /// <summary>When false, hides the pane header quick-action icon buttons (geek/keyboard-only mode).</summary>
    public bool ShowPaneHeaderActions { get; set; } = true;
    /// <summary>When true, hides the pane header strip when only one pane is visible (maximal terminal rows).</summary>
    public bool HideSinglePaneHeader { get; set; }
    /// <summary>When true, dragging a text selection in the terminal automatically copies it to the clipboard.</summary>
    public bool CopyOnSelect { get; set; }
    /// <summary>
    /// Background opacity (0-100) shared by every surface: title bar, sidebar, status bar, splitters and the
    /// terminals. The property name predates the whole-window effect and is kept for existing settings files.
    /// </summary>
    public double TerminalBackgroundOpacity { get; set; } = 100;
    public bool CloseToTray { get; set; } = true;
    /// <summary>The first close said that terminals keep running; it is not said again.</summary>
    public bool CloseExplained { get; set; }
    public string CloseOnExit { get; set; } = "graceful";
    public string RestoreOnHostRestart { get; set; } = "auto";
    public string GlobalHotkey { get; set; } = "";
    public bool ConfirmCloseRunningSessions { get; set; } = true;
    /// <summary>Sidebar shows terminal nodes under each workspace. Off by default to keep the tree short.</summary>
    public bool ShowSidebarTerminals { get; set; }
    /// <summary>Left dock collapsed to give the terminal the full width.</summary>
    public bool SidebarCollapsed { get; set; }
    /// <summary>Width of the left dock in device-independent pixels.</summary>
    public double SidebarWidth { get; set; } = 248;
    /// <summary>
    /// Window material used when the background opacity is below 100%: acrylic, mica, blur, transparent or
    /// off. "transparent" is the default because it matches Windows Terminal's default (useAcrylic = false):
    /// the desktop and the windows behind stay sharp instead of turning into a blurred haze.
    /// </summary>
    public string BackdropMaterial { get; set; } = "transparent";
    /// <summary>
    /// Windows: draw the window in software instead of through the GPU (ANGLE/D3D11). Saves about 60-75 MB
    /// of memory, costs CPU on large windows and fast output, and turns window materials off. Read at start-up.
    /// </summary>
    public bool LowMemoryRendering { get; set; }
    /// <summary>Command id → key gesture overrides. Empty keeps the built-in defaults.</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = new(StringComparer.Ordinal);
    /// <summary>How many recently used workspaces keep their terminals alive while hidden, so going back shows them at once.</summary>
    public int KeptWorkspaces { get; set; } = 2;
    public bool ReplayEnabled { get; set; } = true;
    public bool LogEnabled { get; set; }
    public Dictionary<string, string> GlobalEnvironment { get; set; } = new();
    public string GlobalProxy { get; set; } = "";
    public List<CommandTemplate> CommandTemplates { get; set; } = new();
    public List<LayoutTemplate> LayoutTemplates { get; set; } = new();
    /// <summary>Set once the built-in agent presets were given their resume command (see TermFoldStore).</summary>
    public bool ResumeTemplatesSeeded { get; set; }
    /// <summary>
    /// Keep each terminal's newest output (up to 256 KB) on disk, so it is shown again after the computer restarts.
    /// Stored next to the host state, removed when the terminal is closed. Takes effect when the host restarts.
    /// </summary>
    public bool PersistScrollback { get; set; } = true;
    /// <summary>Flash the taskbar button when a terminal in the background needs an answer (Windows).</summary>
    public bool FlashTaskbarOnAttention { get; set; } = true;
    /// <summary>Show system notifications when a background terminal needs attention or finishes.</summary>
    public bool SystemNotifications { get; set; } = true;
    /// <summary>Play a system sound when a background terminal needs attention.</summary>
    public bool PlaySoundOnAttention { get; set; }
    /// <summary>How next/previous workspace switch: a held preview panel in recent order or sidebar order, or at once.</summary>
    public string WorkspaceSwitcher { get; set; } = WorkspaceSwitcherModes.Mru;
    /// <summary>Next/previous workspace also step into the workspaces of other projects.</summary>
    public bool WorkspaceSwitcherAcrossProjects { get; set; }
    /// <summary>Workspace chips with their status in the status bar: "auto" while the sidebar is hidden, "always", "never".</summary>
    public string WorkspaceStrip { get; set; } = WorkspaceStripModes.Auto;
    /// <summary>A notice in the window when a terminal of another workspace finishes or needs an answer.</summary>
    public bool InAppWorkspaceNotices { get; set; } = true;
    /// <summary>Worktrees TermFold created, so closing their last terminal can offer to remove them.</summary>
    public List<ManagedWorktree> Worktrees { get; set; } = new();
    /// <summary>User groups, favorites and notes for SSH hosts discovered from ~/.ssh/config.</summary>
    public List<SshHostMetadata> SshHosts { get; set; } = new();
    /// <summary>Render Sixel / Kitty images in terminals. Off saves GPU memory on low-end machines.</summary>
    public bool EnableTerminalImages { get; set; } = true;
}

/// <summary>User metadata attached to an SSH host alias.</summary>
public sealed class SshHostMetadata
{
    public string HostAlias { get; set; } = "";
    public string Group { get; set; } = "";
    public bool IsFavorite { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>Values of <see cref="AppSettings.WorkspaceSwitcher"/>.</summary>
public static class WorkspaceSwitcherModes
{
    /// <summary>Preview panel, most recently used workspace first (Windows Terminal's tabSwitcherMode "mru").</summary>
    public const string Mru = "mru";
    /// <summary>Preview panel in the order the sidebar lists the workspaces.</summary>
    public const string Order = "order";
    /// <summary>No panel: every press switches at once.</summary>
    public const string Off = "off";

    public static readonly string[] All = [Mru, Order, Off];
}

/// <summary>Values of <see cref="AppSettings.WorkspaceStrip"/>.</summary>
public static class WorkspaceStripModes
{
    public const string Auto = "auto";
    public const string Always = "always";
    public const string Never = "never";

    public static readonly string[] All = [Auto, Always, Never];
}

public sealed class ManagedWorktree
{
    public string Path { get; set; } = "";
    public string Repository { get; set; } = "";
    public string Branch { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class LayoutTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Tiling preset of templates saved before <see cref="Tree"/> existed.</summary>
    public string Preset { get; set; } = "grid";
    public int PaneCount { get; set; } = 2;
    /// <summary>
    /// The whole pane tree: split directions, sizes and what each pane runs, where. Null in older templates,
    /// which are applied as <see cref="PaneCount"/> shells tiled by <see cref="Preset"/>.
    /// </summary>
    public LayoutTemplateNode? Tree { get; set; }
}

/// <summary>A pane of a layout template, or a split of two.</summary>
public sealed class LayoutTemplateNode
{
    /// <summary>Split direction: vertical (side by side) or horizontal (one above the other). Splits only.</summary>
    public string? Orientation { get; set; }
    public double Ratio { get; set; } = 0.5;
    public LayoutTemplateNode? First { get; set; }
    public LayoutTemplateNode? Second { get; set; }

    /// <summary>Tool preset id the pane starts; when it is missing on this computer, <see cref="Executable"/> runs.</summary>
    public string? ToolId { get; set; }
    public string? Executable { get; set; }
    public List<string> Arguments { get; set; } = new();
    /// <summary>Folder relative to the project ("" is the project folder), so a template works in any project.</summary>
    public string RelativeDirectory { get; set; } = "";
    public string? Name { get; set; }
    public bool IsSplit => First is not null && Second is not null;
}

/// <summary>The file a layout template export writes: share it, or keep it in a repository.</summary>
public sealed class LayoutTemplateFile
{
    public int SchemaVersion { get; set; } = 1;
    public List<LayoutTemplate> Templates { get; set; } = new();
}

public sealed class CommandTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>global, project, or session.</summary>
    public string Scope { get; set; } = "global";
    public string? ScopeId { get; set; }
    public bool AutoExecute { get; set; } = true;
    public string Category { get; set; } = "";
    public bool Pinned { get; set; }
    public string ShortcutId { get; set; } = "";
}

/// <summary>One cross-project command executed in a terminal, captured from OSC 133 shell marks.</summary>
public sealed class CommandHistoryEntry
{
    public string Id { get; set; } = "";
    public string Command { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Directory { get; set; } = "";
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Count { get; set; } = 1;
}

public sealed class PaneNode
{
    /// <summary>Optional identifier for a split node; older layouts leave it null.</summary>
    public string? Id { get; set; }
    public string? SessionId { get; set; }
    public PaneNode? First { get; set; }
    public PaneNode? Second { get; set; }
    public string Orientation { get; set; } = "vertical";
    public double Ratio { get; set; } = 0.5;
}

public sealed class WorkspacePaneState
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "工作区";
    public string? SelectedSessionId { get; set; }
    public string? SecondarySessionId { get; set; }
    public string SplitOrientation { get; set; } = "vertical";
    public PaneNode? Panes { get; set; }
}

public sealed class SavedLayout
{
    public List<WorkspacePaneState> WorkspaceTabs { get; set; } = new();
    public string? SelectedWorkspaceId { get; set; }
    public Dictionary<string, string> ActiveWorkspaceIds { get; set; } = new(StringComparer.Ordinal);
    public string? SelectedProjectId { get; set; }
    public string? SelectedSessionId { get; set; }
    public string SplitOrientation { get; set; } = "vertical";
    public string? SecondarySessionId { get; set; }
    public PaneNode? Panes { get; set; }
    public Dictionary<string, WorkspacePaneState> Workspaces { get; set; } = new(StringComparer.Ordinal);
    /// <summary>
    /// Terminal marker colours keyed by session id. Empty (or missing) means "follow the tool preset", so a
    /// terminal keeps its tool colour until the user picks one explicitly.
    /// </summary>
    public Dictionary<string, string> SessionColors { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ProjectLaunchPlan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "Default";
    public string ToolId { get; set; } = "powershell";
    public string? WorkingDirectory { get; set; }
    // null inherits ToolProfile.Arguments; an empty list intentionally clears them.
    public List<string>? Arguments { get; set; }
    public Dictionary<string, string> Environment { get; set; } = new();
}

public sealed class SessionMetadata
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string ToolId { get; set; } = "";
    public string? LaunchPlanId { get; set; }
    public string Title { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUsedAt { get; set; } = DateTimeOffset.UtcNow;
    public int? ExitCode { get; set; }
    public bool IsPinned { get; set; }
}

public sealed class TermFoldSnapshot
{
    /// <summary>Tells this file from a settings bundle, which the other import reads.</summary>
    public string Kind { get; set; } = TransferFiles.FullMarker;
    public int SchemaVersion { get; set; } = 1;
    public List<ProjectProfile> Projects { get; set; } = new();
    public List<ToolProfile> Tools { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
    public SavedLayout Layout { get; set; } = new();
    public List<ProjectLaunchPlan> LaunchPlans { get; set; } = new();
    public List<SessionMetadata> Sessions { get; set; } = new();
}

public sealed record ImportResult(int Projects, int Tools, int LaunchPlans, int Sessions, bool Replaced);
