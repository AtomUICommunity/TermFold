using System.Runtime.CompilerServices;
using System.Diagnostics;
using Avalonia;
using AtomUI;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using AtomUI.Theme;
using AtomUI.Theme.Resources;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Iciclecreek.Terminal;
using Serilog;
using TermFold.Data;
using TermFold.Protocol;
using TermFold.Sessions;

namespace TermFold.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly TermFoldStore _store;
    private readonly SessionClient _client;
    private readonly AiCommandService _aiCommandService = new();
    private readonly string? _initialProjectId;
    private readonly string? _initialWorkspaceId;
    private readonly WorkspacePaneState? _initialWorkspace;
    public bool IsPrimaryWindow { get; }
    internal MainWindow? PrimaryOwner { get; private set; }
    private ProjectCatalog? _catalogInstance;
    /// <summary>The projects and the rules for changing them; see <see cref="ProjectCatalog"/>.</summary>
    private ProjectCatalog _catalog => _catalogInstance ??= new ProjectCatalog(_store);
    private IReadOnlyList<ProjectProfile> _projects => _catalog.Items;
    private List<ToolProfile> _tools = [];
    private List<SessionInfo> _sessions = [];
    private AppSettings _settings = new();
    private SavedLayout _layout = new();
    private readonly Dictionary<string, TerminalControl> _terminals = [];
    private readonly Dictionary<string, Porta.Pty.IPtyConnection> _connections = [];
    private readonly HashSet<string> _attachedTerminals = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedConnectionErrors = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly CancellationTokenSource _windowClosedCts = new();
    private readonly DispatcherTimer _gitTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly HashSet<string> _collapsedProjectIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedWorkspaceIds = new(StringComparer.Ordinal);
    private CancellationTokenSource? _noticeDismissal;
    private string _backdropSignature = "";
    private readonly DispatcherTimer _settingsSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private bool _settingsSavePending;
    /// <summary>Most recently used panes, newest first, for Windows Terminal's ctrl+alt+left.</summary>
    private readonly List<string> _paneMru = [];
    private bool _opacityApplyScheduled;
    private string _surfaceHintMaterial = "";
    private Dictionary<string, IReadOnlyList<KeyChord>> _shortcuts = ShortcutMap.Resolve(null);
    private bool _quitting, _hostConnected, _broadcastInput, _initialized;
    private DateTimeOffset _lastHostRetry;
    private readonly HashSet<string> _restorationHandled = [];
    private readonly List<SessionInfo> _recentlyClosed = [];
    private TrayIcon? _tray;
    /// <summary>Windows uses a native Shell_NotifyIcon tray; see <see cref="WindowsTrayIcon"/>.</summary>
    private WindowsTrayIcon? _windowsTray;
    private Interop.WindowsGlobalHotkey? _globalHotkey;
    private Avalonia.Media.Imaging.Bitmap? _bgImageBitmap;
    private string _loadedBgImagePath = "";
    private readonly Dictionary<string, string> _unreadSessions = new(StringComparer.Ordinal);
    private bool HasTray => _windowsTray is not null || _tray?.Icon is not null;
    private ProjectProfile? Project => _projects.FirstOrDefault(p => p.Id == _layout.SelectedProjectId);
    private SessionInfo? Session => _sessions.FirstOrDefault(s => s.Id == _layout.SelectedSessionId);
    private T? TryFind<T>(string name) where T : Control =>
        this.FindControl<T>(name)
        ?? this.FindControl<Controls.SidebarPanel>("SidebarPanelControl")?.FindChild<T>(name);
    private T C<T>(string name) where T : Control => TryFind<T>(name)!;

    public MainWindow() : this(null, null, null, null, null, true) { }

    internal MainWindow(MainWindow primary, string? initialProjectId, string? initialWorkspaceId, WorkspacePaneState? initialWorkspace)
        : this(primary._store, primary._client, initialProjectId, initialWorkspaceId, initialWorkspace, false)
    {
        PrimaryOwner = primary;
    }

    private MainWindow(TermFoldStore? sharedStore, SessionClient? sharedClient, string? initialProjectId,
        string? initialWorkspaceId, WorkspacePaneState? initialWorkspace, bool isPrimary)
    {
        _store = sharedStore ?? new TermFoldStore(Program.DataDirectory);
        _client = sharedClient ?? new SessionClient(Program.CreateSessionClientOptions());
        IsPrimaryWindow = isPrimary;
        _initialProjectId = initialProjectId;
        _initialWorkspaceId = initialWorkspaceId;
        _initialWorkspace = initialWorkspace;
        if (Application.Current is App app) app.RegisterWindow(this);

        // Request transparency before the native window exists, led by the material the user picked.
        // Program starts the WinUI compositor on Windows, so AcrylicBlur/Mica are available.
        TransparencyLevelHint = TransparencyHintFor(Program.StartupBackdropMaterial);
        TransparencyBackgroundFallback = Brushes.Black;
        Background = Brushes.Transparent;
        AvaloniaXamlLoader.Load(this);
        Title = AppVersion.BrandName;
        if (this.FindControl<Button>("PreviewBadge") is { } previewBadge)
        {
            previewBadge.IsVisible = AppVersion.IsPreview;
            if (AppVersion.IsPreview)
                ToolTip.SetTip(previewBadge, Localization.Strings.F("Title.PreviewBadgeTip", AppVersion.Current));
        }
        var sidebar = C<Controls.SidebarPanel>("SidebarPanelControl");
        sidebar.FilterToggleRequested += FilterToggleClick;
        sidebar.AddProjectRequested += AddProjectClick;
        sidebar.ClearFilterRequested += ClearProjectFilterClick;
        sidebar.FilterTextChanged += FilterChanged;
        InitializeNoticeMotion();
        InitializeGitDrawer();
        sidebar.FilterKeyDownRequested += FilterKeyDown;

        Opened += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            Log.Information("Boot: window shown at {Ms}ms", Program.BootWatch.ElapsedMilliseconds);
            if (Application.Current is App appWindow) appWindow.RegisterWindow(this);
            await InitializeAsync();
        };
        Closing += OnClosing;
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        InitializeSwitcher();
        // Windows Terminal parity: Ctrl+Shift+wheel steps the background opacity, Ctrl+wheel zooms.
        AddHandler(PointerWheelChangedEvent, OnPointerWheel, RoutingStrategies.Tunnel);
        // DWM can drop the accent policy after a state change, and Avalonia publishes the material it
        // actually managed to create asynchronously. Both paths re-evaluate the backdrop, so the Win32
        // accent never stays layered on top of a material the compositor already drew itself.
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty || args.Property == ActualTransparencyLevelProperty)
                Avalonia.Threading.Dispatcher.UIThread.Post(ApplyWindowsBackdrop, Avalonia.Threading.DispatcherPriority.Background);
            if (args.Property == WindowStateProperty) PauseGitPollingWhileMinimized();
            if (args.Property == WindowStateProperty && WindowState != WindowState.Minimized)
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
                        FocusActiveTerminal();
                }, Avalonia.Threading.DispatcherPriority.Input);
        };
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 1050;
            C<TextBlock>("ProjectTitle").MaxWidth = compact ? 82 : 240;
            C<LineEdit>("WorkspaceTitleEdit").MaxWidth = compact ? 116 : 320;
            C<Button>("GitStatusButton").MaxWidth = compact ? 100 : 270;
            C<StackPanel>("WorkspaceStrip").MaxWidth = Math.Max(0, e.NewSize.Width - 720);
            C<Button>("CommandPalettePill").MinWidth = compact ? 36 : 260;
            C<Grid>("PaletteHintPanel").IsVisible = !compact;
        };
        _settingsSaveTimer.Tick += (_, _) => FlushPendingSettings();
        _timer.Tick += async (_, _) => { try { await RefreshAsync(); } catch (Exception ex) { Log.Error(ex, "refresh tick failed"); } };
        _gitTimer.Tick += async (_, _) => { try { await RefreshGitStatusAsync(); } catch (Exception ex) { Log.Error(ex, "git tick failed"); } };
        InitializeUpdates();
        WindowsImeCompositionGuard.Attach(this);
        // The host dot fades while TermFold is still connecting to its session host.
        var hostStatus = C<TextBlock>("HostStatus");
        Motion.Pulse(hostStatus, true);
        hostStatus.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
                Motion.Pulse(hostStatus, hostStatus.Text == Localization.Strings.T("Status.HostConnecting"));
        };
    }
    private async Task InitializeAsync()
    {
        try
        {
            // The host handshake is I/O bound: start it before the theme work so the ~300 ms spawn overlaps
            // with settings, palette and the first frame instead of sitting behind them.
            var hostHandshake = _client.EnsureHostAsync();
            _catalog.Reload(); _tools = _store.LoadTools().ToList();
            _settings = _store.LoadSettings();
            if (MultiWindowPolicy.ShouldPersistLayout(IsPrimaryWindow))
                _layout = _store.LoadLayout();
            else
            {
                _layout = new SavedLayout();
                if (_initialWorkspace is not null)
                {
                    _layout.WorkspaceTabs.Add(_initialWorkspace);
                    _layout.SelectedProjectId = _initialWorkspace.ProjectId;
                    _layout.SelectedWorkspaceId = _initialWorkspace.Id;
                    _layout.ActiveWorkspaceIds[_initialWorkspace.ProjectId] = _initialWorkspace.Id;
                }
                else if (_initialProjectId is not null)
                {
                    _layout.SelectedProjectId = _initialProjectId;
                }
            }
            RefreshShortcuts(); ApplySidebarState();
            if (IsPrimaryWindow && OperatingSystem.IsWindows())
            {
                _globalHotkey ??= new Interop.WindowsGlobalHotkey(this, ToggleSummonFromHotkey);
                _globalHotkey.Apply(_settings.GlobalHotkey);
            }
            // The AtomUI theme was already chosen from these settings in Program, so the first frame only needs the
            // window surfaces derived from it.
            ApplySurfaceAppearance();
            MountCenteredCommandPill();

            if (_projects.Count == 0)
            {
                _layout.SelectedProjectId = _catalog.OpenOrAdd(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).Id;
            }
            if (Project is null) { _layout.SelectedProjectId = _projects[0].Id; }
            if (Project is { } manifestProject) await LoadProjectManifestAsync(manifestProject);
            Closed += (_, _) => _windowClosedCts.Cancel();
            Activated += (_, _) =>
            {
                UpdateCursorBlink();
                if (_layout.SelectedSessionId is { } activeId && _unreadSessions.Remove(activeId))
                    RenderNavigation();
            };
            Deactivated += (_, _) => UpdateCursorBlink();
            if (MultiWindowPolicy.ShouldOwnTray(IsPrimaryWindow)) SetupTray();
            _timer.Start();
            _gitTimer.Start();
            _ = RefreshGitStatusAsync(force: true);
            await hostHandshake;
            _hostConnected = true;

            if (!Program.VerifyMode || !IsPrimaryWindow || Program.VerifyReattach)
            {
                _sessions = await ListWindowSessionsAsync();
                RestoreRunningWorkspaces();
                RestoreWorkspaceSnapshot(_layout.SelectedProjectId ?? _projects.FirstOrDefault()?.Id ?? "");
                if (IsPrimaryWindow && Program.InitialDirectory is { } initialDir && Directory.Exists(initialDir))
                    await OpenOrAddProjectDirectoryAsync(initialDir);
                else if (WorkspaceLayout.Current(_layout) is null)
                    await CreateShellAsync();
            }
            await RefreshAsync(skipGit: true);
            if ((!Program.VerifyMode || Program.VerifyReattach) && MultiWindowPolicy.ShouldRunHostEventSubscription(IsPrimaryWindow))
                _ = RunEventSubscriptionAsync(_windowClosedCts.Token);
            Log.Information("Boot: ready (host + first refresh) at {Ms}ms", Program.BootWatch.ElapsedMilliseconds);
            // Git status spawns processes; it decorates the status bar and must not delay the first frame.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = RefreshGitStatusAsync(force: true), Avalonia.Threading.DispatcherPriority.Background);
#if TERMFOLD_VERIFY
            if (Program.VerifyMode && Environment.GetEnvironmentVariable("TERMFOLD_MEASURE") is "1" or "switch") { await RunMeasurementAsync(); }
            else if (Program.VerifyReattach && IsPrimaryWindow) { await VerifyReattachAsync(); return; }
            else if (Program.VerifyMode && IsPrimaryWindow) { await RunVerificationAsync(); }
            else { await CheckHostVersionAsync(); }
#else
            await CheckHostVersionAsync();
#endif
            if (MultiWindowPolicy.ShouldRunUpdateChecks(IsPrimaryWindow))
            {
                if (!Program.VerifyMode) AnnounceUpdateIfNew();
                await CheckForUpdatesAsync();
            }
        }
        catch(Exception ex)
        {
            C<TextBlock>("HostStatus").Text = Localization.Strings.T("Status.HostLost");
            if (ex is SessionException { Code: TermFold.Protocol.ErrorCodes.ProtocolMismatch }
                || ex.Message.Contains("Unsupported host protocol", StringComparison.OrdinalIgnoreCase))
            {
                Notice(Localization.Strings.F("Host.ProtocolMismatch", Localization.Strings.FormatError(ex)),
                    Localization.Strings.T("Host.RestartBtn"),
                    async () =>
                    {
                        await _client.ShutdownIncompatibleHostAsync();
                        await _client.EnsureHostAsync();
                        _hostConnected = true;
                        await RefreshAsync();
                    }, error: true);
            }
            else
            {
                ShowError(ex);
            }
            RenderNavigation();
        }
    }
    private async Task RefreshAsync(bool skipGit = false)
    {
        if (_quitting) { return; }
        var updateHostWhenIdle = false;
        await _refreshGate.WaitAsync();
        try
        {
            if (_quitting) { return; }
            if (!_hostConnected)
            {
                if (DateTimeOffset.UtcNow - _lastHostRetry < TimeSpan.FromSeconds(10)) return;
                _lastHostRetry = DateTimeOffset.UtcNow;
                await _client.EnsureHostAsync();
            }
            var previous = _sessions.ToDictionary(s => s.Id);
            _sessions = await ListWindowSessionsAsync();
            _hostConnected = true;
            updateHostWhenIdle = await ReconcileSessionsAsync(previous, skipGit);
        }
        catch(Exception ex)
        {
            _hostConnected = false;
            C<TextBlock>("HostStatus").Text = Localization.Strings.T("Status.HostDisconnected");
            Log.Warning(ex, "Refresh failed");
        }
        finally { _refreshGate.Release(); }
        if (updateHostWhenIdle)
        {
            try { await RestartIdleHostAsync(); }
            catch (Exception ex) { Log.Warning(ex, "deferred host update failed"); Notice(Localization.Strings.F("Notice.HostUpdateFailed", ex.Message), true); }
        }
    }
    private async Task<bool> ReconcileSessionsAsync(Dictionary<string, SessionInfo> previous, bool skipGit)
    {
        await HandleRestoredSessionsAsync();
        var updateHostWhenIdle = _pendingHostUpdate && _sessions.All(session => session.State != SessionStates.Running);
        var current = _sessions.ToDictionary(s => s.Id);
        foreach (var id in _sshRetries.Keys.Where(id => !current.ContainsKey(id)).ToArray()) _sshRetries.Remove(id);
        // Polling can observe an exit before the event stream, and secondary windows only poll.
        foreach (var session in current.Values)
            if (previous.TryGetValue(session.Id, out var prior) && prior != session)
                OnSessionTransition(prior, session);
        var exitedIds = current.Values.Where(ShouldCloseExited).Select(s => s.Id).ToArray();
        foreach (var id in exitedIds)
        {
            CloseExitedPane(id);
            // One failed delete (for example a session that restarted concurrently) must not
            // abort the whole refresh and be reported as a host disconnection.
            try
            {
                await _client.DeleteAsync(id);
                _sessions.RemoveAll(session => session.Id == id);
            }
            catch (Exception ex)
            {
                // The session stays exited in the host list, so the next refresh retries the delete.
                Log.Warning(ex, "delete exited session {SessionId} failed", id);
            }
        }
        var changed = previous.Count != _sessions.Count || _sessions.Any(s => !previous.TryGetValue(s.Id, out var old)
            || old.Name != s.Name || old.State != s.State || old.Pid != s.Pid || old.ExitCode != s.ExitCode
            || old.WorkingDirectory != s.WorkingDirectory || old.RestoredFromState != s.RestoredFromState || old.OscTitle != s.OscTitle
            || old.AgentState != s.AgentState || old.TitleSource != s.TitleSource || old.LastCommandExitCode != s.LastCommandExitCode || old.AttentionAt != s.AttentionAt
            || old.NoticeAt != s.NoticeAt || old.UsageLimit != s.UsageLimit || old.AgentSessionId != s.AgentSessionId
            || old.DetectedUrl != s.DetectedUrl || old.ProgressState != s.ProgressState || old.ProgressValue != s.ProgressValue);
        if (!IsActive && _sessions.FirstOrDefault(s => s.AttentionAt is not null && (!previous.TryGetValue(s.Id, out var old) || old.AttentionAt < s.AttentionAt)) is { } attentionSession)
        {
            Notice(Localization.Strings.F("Notice.Attention", DisplayPaneTitle(attentionSession)), true);
        }
        ReleaseStaleHiddenTerminals(previous);
        if (changed || _workspaceKey.Length == 0)
        {
            RestoreRunningWorkspaces();
            RenderNavigation();
            await RenderWorkspaceAsync();
        }
        foreach (var waiting in _sessions.Where(s => s.AgentState == AgentStates.Blocked))
            if (_paneBorders.TryGetValue(waiting.Id, out var frame) && frame is Controls.TerminalPaneView view)
                view.UpdateActivity(waiting);
        foreach (var (id, connection) in _connections)
        {
            if (connection is TermFold.Sessions.PipePtyConnection { ConnectionError: { } error }
                && _reportedConnectionErrors.Add(id))
                Notice(Localization.Strings.F("Notice.ConnectionLost", error.Message), true);
        }
        if (!skipGit) await RefreshGitStatusAsync();
        C<TextBlock>("HostStatus").Text = (_broadcastInput ? Localization.Strings.T("Status.HostBroadcastPrefix") : "") + Localization.Strings.F("Status.HostRunning", _sessions.Count(s => s.State == SessionStates.Running));
        return updateHostWhenIdle;
    }

    private async Task<List<SessionInfo>> ListWindowSessionsAsync() =>
        SessionPolicies.WindowSessions(await _client.ListAsync(), this);

    private async Task RunEventSubscriptionAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_quitting)
        {
            try
            {
                // Keep one event in flight rather than moving an unbounded backlog to the UI.
                await _client.SubscribeEventsAsync(ev =>
                    Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ApplySessionEventAsync(ev)), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Debug(ex, "Host event subscription disconnected; retrying");
            }
            try { await Task.Delay(750, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    private async Task ApplySessionEventAsync(SessionEvent ev)
    {
        if (_quitting) return;
        await _refreshGate.WaitAsync();
        var updateHostWhenIdle = false;
        var activeCwdChanged = false;
        try
        {
            var previous = _sessions.ToDictionary(s => s.Id);
            switch (ev.Kind)
            {
                case "snapshot" when ev.Sessions is not null:
                    // A snapshot is taken when the subscription (re)connects or its backlog overflows, and can be
                    // older than a terminal created while it waited for this lock: applied as is, it drops that
                    // terminal's pane for good. The host's current list, read under the lock, cannot be older.
                    try { _sessions = await ListWindowSessionsAsync(); }
                    catch { _sessions = SessionPolicies.WindowSessions(ev.Sessions, this); }
                    break;
                case "upsert" when ev.Session is { } session:
                    if (SessionWindowClaimTable.IsClaimedByOther(session.Id, this))
                        break;
                    if (previous.TryGetValue(session.Id, out var prev))
                    {
                        if (session.Id == _layout.SelectedSessionId && !PathEquals(prev.WorkingDirectory, session.WorkingDirectory))
                            activeCwdChanged = true;
                    }
                    var index = _sessions.FindIndex(s => s.Id == session.Id);
                    if (index >= 0) { _sessions[index] = session; }
                    else { _sessions.Add(session); }
                    break;
                case "removed" when ev.SessionId is { } id:
                    _sessions.RemoveAll(s => s.Id == id);
                    _unreadSessions.Remove(id);
                    break;
                default:
                    return;
            }
            _hostConnected = true;
            updateHostWhenIdle = await ReconcileSessionsAsync(previous, skipGit: true);
            // Agent states and unread marks change the chips even when nothing else on screen does.
            RenderWorkspaceStrip();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Applying host session event failed");
        }
        finally { _refreshGate.Release(); }
        if (activeCwdChanged)
        {
            _ = RefreshGitStatusAsync(force: true);
        }
        if (updateHostWhenIdle)
        {
            await RestartIdleHostAsync();
        }
    }
    private readonly AttentionTracker _attention = new();
    private readonly Dictionary<string, (bool Exists, DateTimeOffset CheckedAt)> _directoryExists = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a project folder exists, without touching the disk on the UI thread. A folder on a network
    /// share, an unmounted drive or a stopped WSL distro can take seconds to answer, and the sidebar asked
    /// for every project on every redraw. The answer is cached and checked again in the background at most
    /// every 30 seconds; a changed answer redraws the sidebar. Unknown folders count as present meanwhile.
    /// </summary>
    private bool DirectoryExistsCached(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var known = _directoryExists.TryGetValue(path, out var entry);
        if (!known || DateTimeOffset.UtcNow - entry.CheckedAt > TimeSpan.FromSeconds(30))
        {
            _directoryExists[path] = (known ? entry.Exists : true, DateTimeOffset.UtcNow);
            _ = Task.Run(() => Directory.Exists(path)).ContinueWith(task =>
            {
                if (!task.IsCompletedSuccessfully) return;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    var changed = !_directoryExists.TryGetValue(path, out var previous) || previous.Exists != task.Result;
                    _directoryExists[path] = (task.Result, DateTimeOffset.UtcNow);
                    if (changed) RenderNavigation();
                });
            }, TaskScheduler.Default);
        }
        return _directoryExists[path].Exists;
    }

    private void RenderNavigation()
    {
        UpdateTitleDisplay();
        var filter = (C<TextBox>("ProjectFilter").Text ?? "").Trim();
        UpdateSidebar(filter);
        var visibleProjectCount = Sidebar.VisibleProjectCount;
        C<StackPanel>("ProjectEmptyState").IsVisible = visibleProjectCount == 0;
        C<Empty>("ProjectEmpty").Description = Localization.Strings.T(filter.Length == 0 ? "Sidebar.EmptyNoProjects" : "Sidebar.EmptyNoMatch");
        C<Button>("ClearProjectFilterButton").IsVisible = filter.Length > 0;
        C<Button>("AddFirstProjectButton").IsVisible = filter.Length == 0;


        var statusText = C<TextBlock>("StatusText");
        var oscSuffix = Session is { OscTitle: { Length: > 0 } reported } && reported != Session?.Name ? $"  ·  {reported}" : "";
        var currentDir = Session?.WorkingDirectory ?? Project?.Directory;
        var statusDetail = Session is {} active ? $"{active.WorkingDirectory}  ·  {active.Name}{oscSuffix}  ·  {(active.State == SessionStates.Running ? $"PID {active.Pid}" : Localization.Strings.F("Status.ExitCode", active.ExitCode ?? -1))}" : Project?.Directory ?? Localization.Strings.T("Status.AddProjectStart");
        var directoryName = string.IsNullOrEmpty(currentDir) ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(currentDir));
        statusText.Text = Session is { } visibleSession && !string.IsNullOrEmpty(directoryName)
            ? $"{directoryName}  ·  {DisplayPaneTitle(visibleSession)}" : statusDetail;
        statusText.Cursor = !string.IsNullOrWhiteSpace(currentDir) ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) : Avalonia.Input.Cursor.Default;
        ToolTip.SetTip(statusText, !string.IsNullOrWhiteSpace(currentDir) ? $"{statusDetail}\n{Localization.Strings.T("Status.ClickOpenDirTip")}" : statusDetail);
        RenderWorkspaceStrip();
        UpdateZoomBroadcastBadges();
        UpdateSftpPanel();
        C<TextBlock>("SessionDetails").Text = Session is {} info ? Localization.Strings.F("Inspector.DetailsFmt", info.Name, info.Executable, System.Text.Json.JsonSerializer.Serialize(info.Arguments, DesktopJsonContext.Instance.IReadOnlyListString), info.WorkingDirectory, info.Pid, info.State, info.Columns, info.Rows, info.CreatedAt.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture)) : Localization.Strings.T("Inspector.NoSessionHint");
    }
    private void ToggleProjectCollapsed(string projectId)
    {
        if (!_collapsedProjectIds.Add(projectId)) _collapsedProjectIds.Remove(projectId);
        RenderNavigation();
    }
    private async Task<TerminalControl> GetTerminalAsync(SessionInfo session)
    {
        if (_terminals.TryGetValue(session.Id, out var existing)) { return existing; }
        if (!SessionWindowClaimTable.TryClaim(session.Id, this))
        {
            TryActivateOtherOwner([session.Id]);
            throw new InvalidOperationException("The terminal is attached in another window.");
        }
        var term = new TerminalControl { FontFamily = new FontFamily(EffectiveTerminalFontFamily()), FontSize = _settings.FontSize,
            LineHeight = NormalizeLineHeight(_settings.TerminalLineHeight),
            Background = (Translucent || _bgImageBitmap is not null) ? Brushes.Transparent : TerminalBackgroundBrush(), Foreground = TextBrush,
            Options = BuildTerminalOptions(session.Columns, session.Rows),
            ShortcutMode = OperatingSystem.IsWindows() ? Iciclecreek.Terminal.ShortcutMode.Desktop : Iciclecreek.Terminal.ShortcutMode.Terminal,
            Gestures = _terminalGestures,
            CursorBlink = _settings.CursorBlink && IsActive && session.Id == _layout.SelectedSessionId,
            EnableImages = _settings.EnableTerminalImages,
            BufferSize = TerminalAppearanceSettings.ClampScrollbackLines(_settings.ScrollbackLines),
            Ligatures = _settings.TerminalLigatures,
            CursorStyle = TerminalAppearanceSettings.ParseCursorStyle(_settings.CursorStyle),
            CursorColor = TerminalAppearanceSettings.ResolveCursorColor(_settings.CursorColor, BuildTerminalTheme().Cursor),
            GutterWidth = _settings.ShowPromptGutter ? 4 : 0,
            Padding = TerminalPaddingThickness(_settings.TerminalPadding), Margin = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };

        var highlightRules = HighlightRulesFor(session.ProjectId);
        if (highlightRules.Count > 0) term.HighlightRules = highlightRules;
        term.ProcessExited += (_, _) =>
        {
#if TERMFOLD_VERIFY
            if (_pollOnlySession == session.Id) return;
#endif
            Dispatcher.UIThread.Post(async () => await RefreshAsync());
        };
        term.UrlClicked += (_, e) => OpenExternalUrl(e.Url);
        term.PathLinkResolver = text => ResolveTerminalPath(session.Id, text);
        AttachPasteGuard(term, session.Id);
        term.ClipboardTimed += (_, e) => LogClipboardTime(e.Operation.ToString(), e.Elapsed, e.Failed);
        term.ClipboardFailed += (_, e) => Dispatcher.UIThread.Post(() => ReportClipboardFailure(e.Operation, e.Exception));
        AttachHoverPreview(term, session.Id);
        // Notification sequences (OSC 9, 99, 777) are read by the host, which reports them as the session's
        // Notice: that also covers terminals no pane shows, and a pane cannot announce one twice.
        AttachFileDrop(term, session.Id);
        AttachCopyOnSelect(term);
        AttachImeShiftSymbolWorkaround(term, session.Id);
        term.InputProduced += (_, e) =>
        {
            if (_broadcastInput && TerminalBroadcastPolicy.IsBroadcast(e.Kind))
                _ = BroadcastToSiblingPanesAsync(session.Id, System.Text.Encoding.UTF8.GetBytes(e.Data));
        };
        term.ShellStateChanged += (_, e) =>
        {
            if (e.NewState != XTerm.Common.ShellState.Prompt || e.OldState != XTerm.Common.ShellState.Running) return;
            try
            {
                var command = TerminalCommandBlocks.LastCommandText(term.Terminal);
                if (command is { Length: > 0 and <= 4000 } && !CommandTemplateEngine.IsSensitiveCommand(command))
                {
                    var projectId = session.ProjectId;
                    var directory = session.WorkingDirectory;
                    _ = Task.Run(() =>
                    {
                        try { _store.AddCommandHistory(command, projectId, directory); }
                        catch (Exception ex) { Log.Debug(ex, "Recording command history failed"); }
                    });
                }
            }
            catch (Exception ex) { Log.Debug(ex, "Capturing command history failed"); }
        };
        _terminals[session.Id] = term;
        try
        {
            var connection = await _client.AttachAsync(session.Id);
            if (_quitting || !_terminals.TryGetValue(session.Id, out var currentTerm) || !ReferenceEquals(currentTerm, term))
            {
                connection.Dispose();
                return term;
            }
            _connections[session.Id] = connection;
            // Terminal controls are detached on area.Children.Clear() during layout redraws, so
            // AttachedToVisualTree must re-attach the connection each time the control re-enters the tree;
            // _attachedTerminals ensures we only register one handler per session.
            if (_attachedTerminals.Add(session.Id))
            {
                // Once per connection. The control keeps reading while it is out of the tree (a hidden workspace, a
                // layout redraw); attaching again would reset the keyboard modes and command blocks of the
                // program that is still running. ReleaseTerminal is what ends it.
                var attached = false;
                term.AttachedToVisualTree += (_, _) =>
                {
                    if (attached) return;
                    attached = true;
                    term.AttachConnection(connection);
                    term.BeginReparent();
                };
                if (session.RestoredFromState && session.State == SessionStates.Running && OperatingSystem.IsWindows())
                {
                    var exeName = Path.GetFileNameWithoutExtension(session.Executable);
                    if (exeName.Equals("pwsh", StringComparison.OrdinalIgnoreCase) || exeName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                await Task.Delay(350, _windowClosedCts.Token);
                                var cols = Math.Max(20, term.Terminal.Cols);
                                var rows = Math.Max(5, term.Terminal.Rows);
                                connection.Resize(cols - 1, rows);
                                await Task.Delay(30, _windowClosedCts.Token);
                                connection.Resize(cols, rows);
                            }
                            catch { }
                        });
                    }
                }
            }
        }
        catch { _terminals.Remove(session.Id); throw; }
        return term;
    }

    /// <summary>
    /// Workaround for Iciclecreek.Avalonia.Terminal 4.2.1 in Win32 input mode: a standalone modifier
    /// keydown (such as Shift before an IME-committed symbol) sets _win32RecordSentForThisStroke,
    /// causing the subsequent TextInput event (which fires before Key.ImeProcessed) to be marked
    /// Handled without writing anything to the PTY. Forward that swallowed text once when no
    /// non-modifier keydown preceded it and InputSent did not fire.
    /// </summary>
    private void AttachCopyOnSelect(TerminalControl term)
    {
        term.AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            if (!_settings.CopyOnSelect || e.InitialPressMouseButton != MouseButton.Left) return;
            try
            {
                // A selection of only blanks (a click that slipped a cell) would overwrite the clipboard with nothing useful.
                if (term.Terminal?.Selection is { HasSelection: true } selection && !string.IsNullOrWhiteSpace(selection.GetSelectionText()))
                    await term.CopyAsync();
            }
            catch (Exception ex)
            {
                ReportClipboardFailure(ClipboardOperation.Copy, ex, automatic: true);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void AttachImeShiftSymbolWorkaround(TerminalControl term, string sessionId)
    {
        var lastKeyDownWasModifierOnly = false;
        var inputSentDuringTextInput = false;

        term.AddHandler(KeyDownEvent, (_, e) =>
        {
            lastKeyDownWasModifierOnly = e.Key is Key.LeftShift or Key.RightShift
                or Key.LeftCtrl or Key.RightCtrl
                or Key.LeftAlt or Key.RightAlt
                or Key.LWin or Key.RWin;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        term.InputSent += (_, _) => inputSentDuringTextInput = true;

        term.AddHandler(TextInputEvent, (_, _) =>
        {
            inputSentDuringTextInput = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        term.AddHandler(TextInputEvent, async (_, e) =>
        {
            if (!e.Handled || inputSentDuringTextInput || !lastKeyDownWasModifierOnly || string.IsNullOrEmpty(e.Text))
                return;

            lastKeyDownWasModifierOnly = false;
            if (!_connections.TryGetValue(sessionId, out var conn))
                return;

            try
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(e.Text);
                await conn.WriterStream.WriteAsync(bytes);
                await conn.WriterStream.FlushAsync();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "failed to forward swallowed IME text for session {SessionId}", sessionId);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }
    private Color Token(SharedTokenKey kind, Color fallback) => ThemeTokens.Color(this, kind, fallback);
    private IBrush TextBrush => new SolidColorBrush(Token(SharedTokenKey.ColorText, Colors.White));
    /// <summary>
    /// The single opacity that drives every surface: title bar, sidebar, status bar, splitters, panes and
    /// the terminals. It used to reach the terminal only, which left one translucent rectangle in the
    /// middle of an opaque window.
    /// </summary>
    private double SurfaceOpacity => double.IsFinite(_settings.TerminalBackgroundOpacity)
        ? Math.Clamp(_settings.TerminalBackgroundOpacity, 0, 100) / 100d : 1d;
    /// <summary>"off" keeps the opaque look, so a stale opacity value cannot leave half-transparent panels.</summary>
    private bool MaterialActive => _settings.BackdropMaterial != "off";
    private double SurfaceAlpha => MaterialActive ? SurfaceOpacity : 1d;
    /// <summary>True when the desktop has to be visible through the window.</summary>
    private bool Translucent => MaterialActive && SurfaceAlpha < 0.995;
    private static SolidColorBrush Tinted(Color color, double alpha) =>
        new(Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), color.R, color.G, color.B));

    internal static bool IsSafeExternalUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed))
            return false;
        if (parsed.Scheme is not ("http" or "https"))
            return false;
        uri = parsed;
        return true;
    }

    /// <summary>Relative paths are tried against the session's live directory, then its project folder.</summary>
    private string? ResolveTerminalPath(string sessionId, string text)
    {
        if (_sessions.FirstOrDefault(s => s.Id == sessionId) is not { } session) return null;
        // Paths printed by a remote shell are not on this machine, even when one of the same name is.
        if (SshReconnectPolicy.IsSshExecutable(session.Executable) || _detectedChildSshSpecs.ContainsKey(sessionId)) return null;
        return TerminalLinks.ResolveText(text, [session.WorkingDirectory, _catalog.Find(session.ProjectId)?.Directory]);
    }

    private void OpenExternalUrl(string? url)
    {
        var action = TerminalLinks.Classify(url, out var target);
        try
        {
            switch (action)
            {
                case LinkAction.Browse:
                    Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                    break;
                case LinkAction.OpenFolder:
                    StartFileManager(target);
                    break;
                case LinkAction.OpenFile when OperatingSystem.IsWindows():
                    // No app registered for the type: showing the file still gets the user to it.
                    try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                    catch (System.ComponentModel.Win32Exception) { RevealExportedFile(target); }
                    break;
                case LinkAction.OpenFile:
                    StartFileManager(target);
                    break;
                case LinkAction.Reveal:
                    RevealExportedFile(target);
                    break;
                default:
                    Notice(Localization.Strings.F(action == LinkAction.Missing ? "Link.Missing" : "Link.Blocked", target), true);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to open terminal link {Target}", target);
            Notice(Localization.Strings.F("Link.Failed", target), true);
        }
    }

    private static void StartFileManager(string path)
    {
        var launcher = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        Process.Start(new ProcessStartInfo(launcher) { UseShellExecute = false, ArgumentList = { path } });
    }

    internal static string FormatDroppedPaths(IEnumerable<string> paths) =>
        string.Join(' ', paths.Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Any(char.IsWhiteSpace) ? $"\"{p}\"" : p));

    private void AttachFileDrop(TerminalControl term, string sessionId)
    {
        DragDrop.SetAllowDrop(term, true);
        term.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.TryGetFiles() is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        term.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var files = e.DataTransfer.TryGetFiles();
            if (files is null || files.Length == 0) return;
            var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
            if (paths.Count == 0 || !_connections.TryGetValue(sessionId, out var conn)) return;
            var text = FormatDroppedPaths(paths);
            if (string.IsNullOrEmpty(text)) return;
            e.Handled = true;
            try
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                await conn.WriterStream.WriteAsync(bytes);
                await conn.WriterStream.FlushAsync();
            }
            catch (Exception ex) { Log.Debug(ex, "Failed to write dropped paths to session {SessionId}", sessionId); }
        });
    }

    /// <summary>
    /// Smart terminal paste: pastes plain text via the terminal control when available;
    /// otherwise falls back to pasting copied file paths or saving a clipboard screenshot to a temp PNG
    /// and pasting its path (so Claude Code, agy, and other CLIs can read images/files on Ctrl+V / Ctrl+Shift+V).
    /// </summary>
    private async Task PasteIntoSessionAsync(string sessionId)
    {
        if (!_terminals.TryGetValue(sessionId, out var target)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            await PasteFromClipboardAsync(target);
            return;
        }

        // Each read opens the clipboard, which waits while another program (a clipboard manager) has it open:
        // the text is read once here and handed over.
        string? text = null;
        var readFailed = false;
        try { text = await TimeClipboardAsync("Paste text", () => Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard)); }
        catch { readFailed = true; /* fall through to files/image probes */ }

        if (!string.IsNullOrEmpty(text))
        {
            var sending = System.Diagnostics.Stopwatch.StartNew();
            var asks = NeedsPasteConfirmation(sessionId, text);
            await PasteFromClipboardAsync(target, text);
            // Not the time the confirmation waited for an answer.
            if (!asks) LogClipboardTime("Paste send", sending.Elapsed);
            return;
        }

        // 1. Copied files -> paste formatted local paths (same format as drag-and-drop).
        List<string>? paths = null;
        try
        {
            var files = await TimeClipboardAsync("Paste files", () => Avalonia.Input.Platform.ClipboardExtensions.TryGetFilesAsync(clipboard));
            if (files is { Length: > 0 })
                paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        }
        catch (Exception ex) { Log.Debug("Clipboard file paste probe failed: {Error}", ex.GetType().Name); }
        if (paths is { Count: > 0 })
        {
            await WriteTextToSessionAsync(sessionId, FormatDroppedPaths(paths));
            return;
        }

        // 2. Copied image/screenshot -> save as temporary PNG and paste its path.
        var savedImagePath = await TimeClipboardAsync("Paste image", () => TrySaveClipboardImageAsync(clipboard));
        if (!string.IsNullOrWhiteSpace(savedImagePath))
        {
            await WriteTextToSessionAsync(sessionId, FormatDroppedPaths([savedImagePath]));
            return;
        }

        // 3. Default terminal paste, where it can still find something: other formats for a program that asked
        // for paste announcements, or the text the clipboard refused above.
        if (readFailed || (target.IsLive && target.Terminal.PasteNotificationMode)) await PasteFromClipboardAsync(target);
    }

    private readonly ClipboardFailureNotices _clipboardFailureNotices = new(TimeProvider.System);

    private void ReportClipboardFailure(ClipboardOperation operation, Exception ex, bool automatic = false)
    {
        // Clipboard exceptions can quote the original text.
        Log.Warning("Clipboard {Operation} failed: {Error}", operation, ex.GetType().Name);
        if (_clipboardFailureNotices.ShouldShow(operation, automatic))
            Notice(Localization.Strings.T(operation == ClipboardOperation.Paste ? "Clipboard.PasteFailed" : "Clipboard.CopyFailed"));
    }

    private async Task CopyFromTerminalAsync(TerminalControl terminal)
    {
        try { await terminal.CopyAsync(); }
        catch (Exception ex) { ReportClipboardFailure(ClipboardOperation.Copy, ex); }
    }

    private async Task PasteFromClipboardAsync(TerminalControl terminal, string? text = null)
    {
        // Even with known text, paste notification mode still reads the clipboard for other formats.
        try
        {
            if (text is null) await terminal.PasteAsync();
            else await terminal.PasteTextAsync(text);
        }
        catch (Exception ex) { ReportClipboardFailure(ClipboardOperation.Paste, ex); }
    }

    /// <summary>Clipboard steps at least this slow are logged: from here a copy or paste feels late.</summary>
    private static readonly TimeSpan SlowClipboard = TimeSpan.FromMilliseconds(100);

    private static async Task<T> TimeClipboardAsync<T>(string step, Func<Task<T>> access)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var failed = true;
        try
        {
            var result = await access();
            failed = false;
            return result;
        }
        finally { LogClipboardTime(step, watch.Elapsed, failed); }
    }

    /// <summary>Logs a slow or failed clipboard step: its name and time, never what was copied or pasted.</summary>
    private static void LogClipboardTime(string step, TimeSpan elapsed, bool failed = false)
    {
        if (failed || elapsed >= SlowClipboard)
            Log.Information("Clipboard: {Step} took {Ms:F0}ms{Outcome:l}", step, elapsed.TotalMilliseconds, failed ? " and failed" : "");
    }

    private async Task WriteTextToSessionAsync(string sessionId, string text)
    {
        if (string.IsNullOrEmpty(text) || !_connections.TryGetValue(sessionId, out var conn)) return;
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        await conn.WriterStream.WriteAsync(bytes);
        await conn.WriterStream.FlushAsync();
    }

    private static async Task<string?> TrySaveClipboardImageAsync(Avalonia.Input.Platform.IClipboard clipboard)
    {
        byte[]? pngBytes = null;
        try
        {
            using var bitmap = await Avalonia.Input.Platform.ClipboardExtensions.TryGetBitmapAsync(clipboard);
            if (bitmap is not null)
            {
                using var ms = new MemoryStream();
                bitmap.Save(ms, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                pngBytes = ms.ToArray();
            }
        }
        catch { /* try raw PNG format or Linux CLI fallback */ }

        if (pngBytes is null or { Length: 0 })
        {
            try
            {
                foreach (var format in await Avalonia.Input.Platform.ClipboardExtensions.GetDataFormatsAsync(clipboard))
                {
                    if (string.Equals(format.Identifier, "image/png", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(format.Identifier, "PNG", StringComparison.OrdinalIgnoreCase))
                    {
                        var bytesFormat = DataFormat.CreateBytesPlatformFormat(format.Identifier);
                        var raw = await Avalonia.Input.Platform.ClipboardExtensions.TryGetValueAsync(clipboard, bytesFormat);
                        if (raw is { Length: > 8 }) { pngBytes = raw; break; }
                    }
                }
            }
            catch { /* ignore */ }
        }

        if ((pngBytes is null or { Length: 0 }) && OperatingSystem.IsLinux())
        {
            pngBytes = await TryReadLinuxClipboardPngAsync();
        }

        if (pngBytes is null or { Length: 0 }) return null;

        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "termfold-clipboard");
            Directory.CreateDirectory(dir);
            // Best-effort cleanup of temp screenshots older than 24 hours.
            try
            {
                var cutoff = DateTime.UtcNow.AddHours(-24);
                foreach (var old in Directory.EnumerateFiles(dir, "paste-*.png"))
                {
                    if (File.GetLastWriteTimeUtc(old) < cutoff) File.Delete(old);
                }
            }
            catch { /* non-fatal */ }

            var path = Path.Combine(dir, $"paste-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.png");
            await File.WriteAllBytesAsync(path, pngBytes);
            return path;
        }
        catch (Exception ex)
        {
            Log.Debug("Failed to save clipboard image to temp file: {Error}", ex.GetType().Name);
            return null;
        }
    }

    private static async Task<byte[]?> TryReadLinuxClipboardPngAsync()
    {
        var candidates = new List<(string Tool, string[] Args)>();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            candidates.Add(("wl-paste", ["--no-newline", "--type", "image/png"]));
        candidates.Add(("xclip", ["-selection", "clipboard", "-t", "image/png", "-o"]));

        foreach (var (tool, args) in candidates)
        {
            try
            {
                var start = new ProcessStartInfo(tool)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                foreach (var a in args) start.ArgumentList.Add(a);
                using var proc = Process.Start(start);
                if (proc is null) continue;
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                using var ms = new MemoryStream();
                await proc.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
                await proc.WaitForExitAsync(cts.Token);
                if (proc.ExitCode == 0 && ms.Length > 8)
                {
                    var bytes = ms.ToArray();
                    // Verify PNG signature (89 50 4E 47)
                    if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                        return bytes;
                }
            }
            catch { /* tool unavailable or no PNG in clipboard */ }
        }
        return null;
    }

    internal string ReadTerminalBufferText(string sessionId)
    {
        if (!_terminals.TryGetValue(sessionId, out var term) || term.Terminal is not { } xt) return "";
        var lines = xt.Buffer.Lines;
        var result = new List<string>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line is not null) result.Add(line.TranslateToString(trimRight: true));
        }
        while (result.Count > 0 && string.IsNullOrWhiteSpace(result[^1])) result.RemoveAt(result.Count - 1);
        return string.Join(Environment.NewLine, result);
    }

    private async Task ExportTerminalOutputAsync(string? sessionId = null)
    {
        var id = sessionId ?? Session?.Id;
        if (id is null) { Notice(Localization.Strings.T("Notice.NoActiveSession")); return; }
        var text = ReadTerminalBufferText(id);
        if (string.IsNullOrWhiteSpace(text)) { Notice(Localization.Strings.T("Export.EmptyNotice")); return; }
        var sessionName = _sessions.FirstOrDefault(s => s.Id == id)?.Name ?? "terminal";
        var safeName = string.Concat(sessionName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Strings.T("Export.Title"),
            SuggestedFileName = $"{safeName}-{DateTime.Now:yyyyMMdd-HHmmss}.log",
            DefaultExtension = "log",
            FileTypeChoices = [new FilePickerFileType(Localization.Strings.T("Export.FilterText")) { Patterns = ["*.log", "*.txt"] }]
        });
        if (file is null) return;
        var path = file.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path)) return;
        await File.WriteAllTextAsync(path, text, System.Text.Encoding.UTF8);
        Notice(Localization.Strings.F("Export.SavedNotice", Path.GetFileName(path)));
    }

    private async Task LaunchDiscoveredProfileAsync()
    {
        if (Project is not { } project) { Notice(Localization.Strings.T("Notice.SelectProjectFirst")); return; }
        var profiles = ShellDiscovery.Discover();
        if (profiles.Count == 0) return;
        var d = new FormDialog(Localization.Strings.T("Profile.PickTitle"), 520);
        var labels = profiles.Select(p => $"{p.Name}  ({p.Executable})").ToArray();
        var picker = d.Select(Localization.Strings.T("Profile.SelectLabel"), labels, 0);
        d.Actions(async () =>
        {
            var chosen = profiles[Math.Clamp(picker.SelectedIndex, 0, profiles.Count - 1)];
            await CreateShellAsync(explicitTool: new ToolProfile
            {
                Id = $"discovered:{chosen.Name}",
                Name = chosen.Name,
                Executable = chosen.Executable,
                Arguments = chosen.Arguments.ToList(),
                Color = "#56B6C2"
            });
        }, Localization.Strings.T("Profile.LaunchBtn"));
        await d.ShowDialog<bool>(this);
    }

    private Color ResolveTerminalBackgroundColor()
    {
        var value = _settings.TerminalBackground;
        // "theme" used to return the opaque Canvas brush, so the opacity slider did nothing in the default mode.
        if (!string.IsNullOrWhiteSpace(value)
            && !value.Equals("theme", StringComparison.OrdinalIgnoreCase)
            && System.Text.RegularExpressions.Regex.IsMatch(value, @"^#[0-9A-Fa-f]{6}$"))
        {
            return Color.Parse(value);
        }
        if (!string.IsNullOrWhiteSpace(_settings.TerminalColorScheme)
            && !string.Equals(_settings.TerminalColorScheme, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var palette = TerminalPalettes.Resolve(_settings.TerminalColorScheme, string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase), _settings.ColorTheme);
            if (Color.TryParse(palette.Background, out var schemeBg))
                return schemeBg;
        }
        return Token(SharedTokenKey.ColorBgLayout, Colors.Black);
    }

    private XTerm.Options.ThemeOptions BuildTerminalTheme()
    {
        var theme = TerminalPalettes.Resolve(_settings.TerminalColorScheme, string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase), _settings.ColorTheme);
        // Keep XTerm's own background colour identical to the outer Padding border so Light <-> Dark
        // switches never produce a two-tone seam around the terminal canvas.
        var bg = ResolveTerminalBackgroundColor();
        theme.Background = $"#{bg.R:X2}{bg.G:X2}{bg.B:X2}";
        return theme;
    }

    private double EffectiveMinimumContrastRatio()
        => string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase) ? 4.5 : 1.0;

    private XTerm.Options.TerminalOptions BuildTerminalOptions(int? cols = null, int? rows = null)
    {
        var options = new XTerm.Options.TerminalOptions
        {
            Theme = BuildTerminalTheme(),
            MinimumContrastRatio = EffectiveMinimumContrastRatio()
        };
        if (cols is > 1) options.Cols = cols.Value;
        if (rows is > 0) options.Rows = rows.Value;
        return options;
    }

    private IBrush TerminalBackgroundBrush()
    {
        var color = ResolveTerminalBackgroundColor();
        return new SolidColorBrush(Color.FromArgb((byte)Math.Round(SurfaceAlpha * 255), color.R, color.G, color.B));
    }
    private void SaveWorkspaceSnapshot() => WorkspaceLayout.Capture(_layout);
    private void RestoreWorkspaceSnapshot(string projectId)
    {
        var active = _layout.ActiveWorkspaceIds.GetValueOrDefault(projectId);
        var workspace = _layout.WorkspaceTabs.FirstOrDefault(w => w.ProjectId == projectId && w.Id == active)
            ?? _layout.WorkspaceTabs.FirstOrDefault(w => w.ProjectId == projectId);
        WorkspaceLayout.Select(_layout, workspace, projectId);
    }
    private void SaveLayout()
    {
        SaveWorkspaceSnapshot();
        if (MultiWindowPolicy.ShouldPersistLayout(IsPrimaryWindow)) _store.SaveLayout(_layout);
    }
    /// <summary>
    /// The notice bar enters from above and leaves upwards, as Ant Design's message does, through AtomUI's
    /// motion owner: it plays the theme's Mid duration and honours the system's reduce-motion setting. From
    /// here on only <see cref="SetNoticeVisible"/> shows or hides the bar -- the owner holds its IsVisible.
    /// </summary>
    private void InitializeNoticeMotion()
    {
        var notice = C<Alert>("NoticeAlert");
        AtomUI.Animations.Motion.SetEnter(notice, new AtomUI.Animations.MoveUpInMotion());
        AtomUI.Animations.Motion.SetLeave(notice, new AtomUI.Animations.MoveUpOutMotion());
        AtomUI.Animations.Motion.SetIsVisible(notice, false);
    }

    private void SetNoticeVisible(bool visible) => AtomUI.Animations.Motion.SetIsVisible(C<Alert>("NoticeAlert"), visible);

    private void Notice(string message, bool error = false)
    {
        var notice = C<Alert>("NoticeAlert");
        notice.Message = message;
        notice.Type = error ? AlertType.Error : AlertType.Info;
        C<Button>("NoticeActionButton").IsVisible = false;
        SetNoticeVisible(true);
        // Success messages clear themselves; errors stay until dismissed.
        _noticeDismissal?.Cancel();
        if (error) return;
        var cancellation = new CancellationTokenSource();
        _noticeDismissal = cancellation;
        _ = Task.Delay(TimeSpan.FromSeconds(6), cancellation.Token).ContinueWith(task =>
        {
            if (task.IsCanceled) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!cancellation.IsCancellationRequested) SetNoticeVisible(false);
            });
        }, TaskScheduler.Default);
    }
    /// <summary>Notice with one optional action button, e.g. restarting a stale idle host.</summary>
    /// <param name="persist">Keeps an informational notice until it is dismissed or acted on.</param>
    private void Notice(string message, string actionLabel, Func<Task> action, bool error = false, bool persist = false)
    {
        Notice(message, error);
        if (persist) _noticeDismissal?.Cancel();
        var button = C<Button>("NoticeActionButton");
        button.Content = actionLabel; button.IsVisible = true;
        button.Tag = action;
    }
    private async void StatusTextPointerPressed(object? sender, PointerPressedEventArgs e) => await Guard(async () =>
    {
        var dir = Session?.WorkingDirectory ?? Project?.Directory;
        if (string.IsNullOrWhiteSpace(dir)) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed)
        {
            if (Directory.Exists(dir)) OpenProjectDirectory(dir);
        }
        else if (props.IsRightButtonPressed)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, dir);
                Notice(Localization.Strings.F("Status.PathCopied", dir));
            }
        }
    });

    private async void NoticeActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Func<Task> action }) return;
        await Guard(async () => { SetNoticeVisible(false); await action(); });
    }
    internal void HideNotice()
    {
        _noticeDismissal?.Cancel();
        SetNoticeVisible(false);
    }
    private void BeginWorkspaceTitleEdit()
    {
        if (WorkspaceLayout.Current(_layout) is not { } workspace) return;
        var editor = C<TextBox>("WorkspaceTitleEdit");
        editor.Text = workspace.Name;
        editor.Focus(); editor.SelectAll();
    }
    private async void WorkspaceTitleEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await CommitWorkspaceTitleEditAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; CancelWorkspaceTitleEdit(); }
    }
    private async void WorkspaceTitleEditLostFocus(object? sender, RoutedEventArgs e) => await CommitWorkspaceTitleEditAsync();
    private void CancelWorkspaceTitleEdit()
    {
        if (WorkspaceLayout.Current(_layout) is { } workspace) C<TextBox>("WorkspaceTitleEdit").Text = workspace.Name;
        FocusActiveTerminal();
    }
    private async Task CommitWorkspaceTitleEditAsync()
    {
        var editor = C<TextBox>("WorkspaceTitleEdit");
        var name = editor.Text?.Trim();
        if (WorkspaceLayout.Current(_layout) is not { } workspace) return;
        if (string.IsNullOrWhiteSpace(name) || name == workspace.Name)
        {
            editor.Text = workspace.Name;
            return;
        }
        await Guard(() => ApplyWorkspaceRenameAsync(workspace, name));
    }

    private void UpdateTitleDisplay()
    {
        var workspaceName = WorkspaceLayout.Current(_layout)?.Name;
        // The title shows the project's name as the sidebar does, alias included. The folder it stands for
        // is one hover away, so an alias never hides which directory the terminals run in.
        var projectName = Project?.Name;
        if (this.FindControl<TextBlock>("ProjectTitle") is { } projectTitle)
        {
            projectTitle.Text = projectName ?? Localization.Strings.T("App.Subtitle");
            ToolTip.SetTip(projectTitle, Project?.Directory);
        }
        if (this.FindControl<TextBox>("WorkspaceTitleEdit") is { } workspaceEditor && !workspaceEditor.IsFocused)
            workspaceEditor.Text = workspaceName ?? Localization.Strings.T("Workspace.RenameLabel");
        var brand = AppVersion.BrandName;
        Title = projectName is not null && workspaceName is not null ? $"{projectName} / {workspaceName} — {brand}"
            : projectName is not null ? $"{projectName} — {brand}" : brand;
    }
    private void ShowError(Exception ex) { Log.Error(ex, "Operation failed"); Notice(Localization.Strings.FormatError(ex), true); }
    private async Task Guard(Func<Task> action) { try { await action(); } catch(Exception ex) { ShowError(ex); } }
    private void FilterChanged(object? sender, TextChangedEventArgs e) => RenderNavigation();
    private void ClearProjectFilterClick(object? sender, RoutedEventArgs e)
    {
        C<TextBox>("ProjectFilter").Text = "";
        C<TextBox>("ProjectFilter").Focus();
    }
    private async void AddProjectClick(object? sender, RoutedEventArgs e) => await Guard(async () =>
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Localization.Strings.T("Project.PickFolderTitle"), AllowMultiple = false });
        if (folders.Count == 0) { return; }
        var path = folders[0].TryGetLocalPath() ?? throw new InvalidOperationException(Localization.Strings.T("Project.PickLocalErr"));
        await OpenOrAddProjectDirectoryAsync(path);
    });

    private async Task OpenOrAddProjectDirectoryAsync(string path)
    {
        var project = _catalog.OpenOrAdd(path);
        SaveWorkspaceSnapshot(); RestoreWorkspaceSnapshot(project.Id); SaveLayout();
        if (WorkspaceLayout.Current(_layout) is null) await CreateShellAsync();
        RenderNavigation(); await RenderWorkspaceAsync();
        await RefreshGitStatusAsync();
    }

    private async Task NewSessionAsync() => await CreateShellAsync();
    private async Task NewWorkspaceAsync() => await CreateShellAsync(newWorkspace: true);
    private async void NewWorkspaceClick(object? sender, RoutedEventArgs e) => await Guard(() => CreateShellAsync(newWorkspace: true));
    /// <summary>
    /// Creates a terminal. Inside an existing workspace the terminal becomes another pane of that
    /// workspace unless <paramref name="newWorkspace"/> is set, so a new terminal never silently
    /// adds a second workspace node for the same directory.
    /// </summary>
    internal List<(string Id, string Label, ToolProfile Preset)> BuildDefaultShellChoices()
    {
        var list = new List<(string Id, string Label, ToolProfile Preset)>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in _tools)
        {
            if (string.IsNullOrWhiteSpace(tool.Executable)) continue;
            if (seenIds.Add(tool.Id))
                list.Add((tool.Id, tool.Name, tool));
        }
        foreach (var profile in ShellDiscovery.Discover())
        {
            var alreadyInTools = _tools.Any(t =>
                !string.IsNullOrWhiteSpace(t.Executable) &&
                string.Equals(Path.GetFileNameWithoutExtension(t.Executable), Path.GetFileNameWithoutExtension(profile.Executable), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
            if (alreadyInTools) continue;
            var id = $"discovered:{profile.Name}";
            if (!seenIds.Add(id)) continue;
            list.Add((id, profile.Name, new ToolProfile
            {
                Id = id,
                Name = profile.Name,
                Executable = profile.Executable,
                Arguments = profile.Arguments.ToList(),
                Color = "#56B6C2"
            }));
        }
        return list;
    }

    private ToolProfile ResolveDefaultToolProfile()
    {
        var choices = BuildDefaultShellChoices();
        if (choices.FirstOrDefault(c => string.Equals(c.Id, _settings.DefaultShell, StringComparison.OrdinalIgnoreCase)) is { Preset: { } matched })
            return matched;
        if (OperatingSystem.IsWindows())
        {
            if (string.Equals(_settings.DefaultShell, "cmd", StringComparison.OrdinalIgnoreCase))
                return _tools.FirstOrDefault(t => t.Id == "cmd") ?? new ToolProfile { Id = "cmd", Name = "CMD", Executable = "cmd" };
            return _tools.FirstOrDefault(t => t.Id == "powershell") ?? new ToolProfile { Id = "powershell", Name = "PowerShell", Executable = "pwsh.exe", Arguments = ["-NoLogo"] };
        }
        if (string.Equals(_settings.DefaultShell, "sh", StringComparison.OrdinalIgnoreCase))
            return _tools.FirstOrDefault(t => t.Id == "sh") ?? new ToolProfile { Id = "sh", Name = "Shell", Executable = "sh" };
        return _tools.FirstOrDefault(t => t.Id == "bash") ?? new ToolProfile { Id = "bash", Name = "Bash", Executable = "bash" };
    }

    private async Task CreateShellAsync(string? splitOrientation = null, bool newWorkspace = false, ToolProfile? explicitTool = null)
    {
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            if(Project is not {} project) { Notice(Localization.Strings.T("Notice.SelectProjectFirst")); return; }
            NormalizePanes();
            var activeId = _layout.SelectedSessionId;
            var panes = _layout.Panes;
            SaveWorkspaceSnapshot();
            var owningWorkspace = WorkspaceLayout.Current(_layout);
            var orientation = splitOrientation ?? (newWorkspace || owningWorkspace?.Panes is null ? null : "vertical");
            // Validate before starting a process so a rejected split leaves no orphan session.
            if(orientation is not null && activeId is not null)
                PaneLayout.Split(System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(panes, DesktopJsonContext.Instance.PaneNode), DesktopJsonContext.Instance.PaneNode), activeId, "new-pane", orientation);
            var preset = explicitTool ?? ResolveDefaultToolProfile();
            var displayName = preset.Name;
            var session = await _client.CreateAsync(await BuildLaunchSpecAsync(preset, project));
            if(orientation is not null && activeId is not null)
            {
                SaveWorkspaceSnapshot();
                WorkspaceLayout.Select(_layout, owningWorkspace, project.Id);
                _layout.Panes = PaneLayout.Split(panes, activeId, session.Id, orientation);
                _layout.SplitOrientation = orientation;
            }
            else BeginWorkspace(project.Id, session.Id, displayName);
            _layout.SelectedProjectId = project.Id; _layout.SelectedSessionId = session.Id;
            _sessions = await ListWindowSessionsAsync(); NormalizePanes();
            // Normalization may repair a stale imported selection; for a newly created pane,
            // explicitly leave focus on the session just launched.
            if (_sessions.Any(s => s.Id == session.Id) && PaneLayout.SessionIds(_layout.Panes).Contains(session.Id))
                _layout.SelectedSessionId = session.Id;
            SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
            await RefreshGitStatusAsync(force: true);
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }
    /// <summary>
    /// What starting <paramref name="preset"/> in <paramref name="project"/> runs. A different folder (a worktree,
    /// a template's subfolder) or arguments (a template's command) may replace the preset's.
    /// </summary>
    private async Task<LaunchSpec> BuildLaunchSpecAsync(ToolProfile preset, ProjectProfile project,
        string? workingDirectory = null, IReadOnlyList<string>? arguments = null, string? name = null)
    {
        var launch = EnvironmentResolver.ResolveLaunch(_settings, preset, project);
        var directory = workingDirectory ?? launch.WorkingDirectory;
        var executable = new DiagnosticsService().ResolveExecutable(launch.Executable, directory, launch.Environment).FullPath ?? launch.Executable;
        if (string.Equals(preset.Id, "powershell", StringComparison.OrdinalIgnoreCase) && !File.Exists(executable))
            executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var args = (arguments ?? launch.Arguments).ToList();
        if (Program.VerifyMode && string.Equals(preset.Id, "powershell", StringComparison.OrdinalIgnoreCase) && !args.Contains("-NoProfile")) args.Add("-NoProfile");
        // Persist and stream only explicit overrides: the inherited process environment can contain
        // tokens and proxies and must not land in the host state file or every list response.
        var overrides = EnvironmentResolver.Resolve(_settings, preset, project, includeProcessEnvironment: false);
        var manifest = ManifestFor(project);
        if (manifest is not null)
            foreach (var (key, value) in manifest.SafeEnvironment) overrides[key] = value;
        await RegionGuard.VerifyLaunchAsync(preset, overrides);
        return new LaunchSpec { Name = name ?? preset.Name, ProjectId = project.Id, Executable = executable, Arguments = args,
            ResumeArguments = preset.ResumeArguments.ToList(), WorkingDirectory = directory, Environment = overrides,
            Triggers = manifest?.Triggers?.ToArray() ?? [] };
    }

    /// <summary>
    /// Windows Terminal's duplicateTab, adapted to panes: a new pane of the current workspace that repeats
    /// the focused pane's executable, arguments, directory and explicit environment overrides.
    /// </summary>
    private async Task DuplicateSessionAsync()
    {
        if (Session is not { } source || Project is not { } project) return;
        var dupTool = _tools.FirstOrDefault(t => string.Equals(t.Executable, source.Executable, StringComparison.OrdinalIgnoreCase));
        var dupEnv = EnvironmentResolver.Resolve(_settings, dupTool, project, includeProcessEnvironment: false);
        await RegionGuard.VerifyLaunchAsync(dupTool, dupEnv);
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            NormalizePanes();
            var activeId = source.Id;
            var panes = _layout.Panes;
            SaveWorkspaceSnapshot();
            var owningWorkspace = WorkspaceLayout.Current(_layout);
            var clone = await _client.CreateAsync(new LaunchSpec
            {
                Name = source.Name, ProjectId = source.ProjectId, Executable = source.Executable,
                Arguments = source.Launch.Arguments.ToList(), ResumeArguments = source.Launch.ResumeArguments.ToList(), WorkingDirectory = source.WorkingDirectory,
                Environment = new Dictionary<string, string>(source.Launch.Environment)
            });
            // Always attach the clone: a split inside the current workspace, or a new workspace when the
            // layout had none, so the shortcut can never leave an orphan session behind.
            if (owningWorkspace is null || panes is null || !PaneLayout.SessionIds(panes).Contains(activeId))
                BeginWorkspace(project.Id, clone.Id, clone.Name);
            else
            {
                WorkspaceLayout.Select(_layout, owningWorkspace, project.Id);
                _layout.Panes = PaneLayout.Split(panes, activeId, clone.Id, "vertical");
                _layout.SplitOrientation = "vertical";
            }
            _layout.SelectedProjectId = project.Id; _layout.SelectedSessionId = clone.Id;
            _sessions = await ListWindowSessionsAsync(); NormalizePanes();
            Log.Information("Duplicated pane {Source} as {Clone} in {Directory}", source.Id, clone.Id, clone.WorkingDirectory);
            SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();
            // A focus event from the pane that was focused before the re-render can write the selection back;
            // re-assert the clone once the new layout exists, then move focus into it.
            _layout.SelectedSessionId = clone.Id; SaveLayout(); UpdatePaneHighlights(); FocusActiveTerminal();
            await RefreshGitStatusAsync(force: true);
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }
    private async void NewToolClick(object? sender, RoutedEventArgs e) => await Guard(NewToolSessionAsync);
    private async Task NewToolSessionAsync()
    {
        if(Project is not {} project) { Notice(Localization.Strings.T("Notice.AddProjectFirst")); return; }
        var dialog = new FormDialog(Localization.Strings.T("ToolSession.Title"));
        var tool = dialog.Select(Localization.Strings.T("ToolSession.Tool"), _tools.Select(t => t.Name));
        var name = dialog.Text(Localization.Strings.T("ToolSession.Name"), Localization.Strings.T("ToolSession.DefaultName"));
        var executable = dialog.Path(Localization.Strings.T("ToolSession.Exe"), _tools.FirstOrDefault()?.Executable, null, dialog, folder: false);
        var arguments = dialog.Text(Localization.Strings.T("ToolSession.Args"), "[]", Localization.Strings.T("ToolSession.ArgsHint"));
        var cwd = dialog.Path(Localization.Strings.T("ToolSession.Cwd"), project.Directory, null, dialog, folder: true);
        var env = dialog.Text(Localization.Strings.T("ToolSession.Env"), "", Localization.Strings.T("Settings.EnvHint"), true);
        var inWorktree = dialog.Check(Localization.Strings.T("ToolSession.Worktree"), false);

        void SetTool() { if(tool.SelectedIndex < 0) { return; } var preset = _tools[tool.SelectedIndex]; name.Text = preset.Name; executable.Text = preset.Executable; arguments.Text = System.Text.Json.JsonSerializer.Serialize(preset.Arguments, DesktopJsonContext.Instance.ListString); }
        tool.SelectionChanged += (_, _) => SetTool(); SetTool();
        dialog.Note(Localization.Strings.T("ToolSession.Note"));
        dialog.Actions(async () =>
        {
            if(string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(executable.Text)) { throw new ArgumentException(Localization.Strings.T("ToolSession.ValidationErr")); }
            if (!Directory.Exists(cwd.Text)) { throw new DirectoryNotFoundException(Localization.Strings.T("ToolSession.CwdMissing")); }
            var preset = tool.SelectedIndex >= 0 ? _tools[tool.SelectedIndex] : null;
            if (inWorktree.IsChecked == true)
            {
                // The new branch starts from the repository's current commit; the terminal opens in the matching folder.
                var worktree = await CreateWorktreeAsync(project, name.Text);
                cwd.Text = GitWorktrees.MapDirectory(worktree, cwd.Text!);
            }
            var environment = EnvironmentResolver.Resolve(_settings,preset,project,new ProjectLaunchPlan { Environment = FormDialog.ParseEnvironment(env.Text) }, includeProcessEnvironment: false);
            await RegionGuard.VerifyLaunchAsync(preset, environment);
            await _refreshGate.WaitAsync();
            try
            {
                var session = await _client.CreateAsync(new LaunchSpec { Name = name.Text!.Trim(), ProjectId = project.Id,
                    Executable = executable.Text!.Trim(), Arguments = FormDialog.ParseArguments(arguments.Text), ResumeArguments = preset?.ResumeArguments.ToList() ?? [], WorkingDirectory = cwd.Text!, Environment = environment });
                AttachSessionToWorkspace(project.Id, session.Id, name.Text!.Trim()); SaveLayout();
            }
            finally { _refreshGate.Release(); }
        }, Localization.Strings.T("ToolSession.LaunchBtn"));
        if(await dialog.ShowDialog<bool>(this)) { _workspaceKey = ""; await RefreshAsync(); }
    }
    private async void VerticalSplitClick(object? s, RoutedEventArgs e) => await Guard(() => CreateShellAsync("vertical"));
    private async void HorizontalSplitClick(object? s, RoutedEventArgs e) => await Guard(() => CreateShellAsync("horizontal"));
    private async void SingleClick(object? sender,RoutedEventArgs e) => await Guard(SinglePaneAsync);
    private Task RenameSelectedSessionAsync()
    {
        if (Session is not { } selected) return Task.CompletedTask;
        // Prefer the inline pane editor when visible; fall back to the dialog when single-pane headers are hidden.
        if (_paneTitles.TryGetValue(selected.Id, out var editor) && editor.IsEffectivelyVisible)
        {
            ActivatePane(selected.Id);
            BeginPaneTitleEdit(selected.Id);
            return Task.CompletedTask;
        }
        return RenameSessionAsync(selected.Id);
    }
    private async Task RenameSessionAsync(string sessionId)
    {
        var session = _sessions.FirstOrDefault(s => s.Id == sessionId);
        if(session is null) return;
        var d = new FormDialog(Localization.Strings.T("Session.RenameTitle"), 420);
        var name = d.Text(Localization.Strings.T("Session.RenameLabel"), session.Name, Localization.Strings.T("Session.RenameHint"));
        d.Actions(async () =>
        {
            var value = DisplayNames.Check(name.Text);
            if(value.Length == 0) throw new ArgumentException(Localization.Strings.T("Session.RenameEmptyErr"));
            await _client.RenameAsync(session.Id, value);
        }, Localization.Strings.T("Session.RenameSaveBtn"));
        if(await d.ShowDialog<bool>(this)) { _workspaceKey = ""; await RefreshAsync(); }
    }
    private async Task JumpToSessionAsync(SessionInfo target)
    {
        SaveWorkspaceSnapshot();
        var projectId = target.ProjectId ?? _projects.FirstOrDefault()?.Id;
        if (projectId is not null)
        {
            _layout.SelectedProjectId = projectId;
            _collapsedProjectIds.Remove(projectId);
            RestoreWorkspaceSnapshot(projectId);
        }
        var owner = _layout.WorkspaceTabs.FirstOrDefault(w => PaneLayout.SessionIds(w.Panes).Contains(target.Id));
        if (owner is not null)
        {
            WorkspaceLayout.Select(_layout, owner, projectId ?? owner.ProjectId);
        }
        _layout.SelectedSessionId = target.Id;
        SaveLayout();
        RenderNavigation();
        await RenderWorkspaceAsync();
        FocusActiveTerminal();
        await RefreshGitStatusAsync();
    }

    private async Task ReopenLastClosedAsync()
    {
        if (_recentlyClosed.Count == 0) { Notice(Localization.Strings.T("Notice.NoRecentlyClosed")); return; }
        var closed = _recentlyClosed[0];
        var spec = closed.Launch with { Id = null };
        var resume = AgentResume.Arguments(spec.ResumeArguments, closed.AgentSessionId);
        var args = resume ?? spec.Arguments;
        var reopenTool = _tools.FirstOrDefault(t => string.Equals(t.Executable, spec.Executable, StringComparison.OrdinalIgnoreCase));
        await RegionGuard.VerifyLaunchAsync(reopenTool, spec.Environment);
        await _createLock.WaitAsync();
        await _refreshGate.WaitAsync();
        try
        {
            if (!_recentlyClosed.Any(item => ReferenceEquals(item, closed))) return;
            var created = await _client.CreateAsync(spec with { Arguments = args });
            _recentlyClosed.RemoveAll(item => ReferenceEquals(item, closed));
            Notice(Localization.Strings.T(resume is null ? "Notice.ReopenFresh" : "Notice.ReopenResume"));
            var projectId = spec.ProjectId ?? Project?.Id ?? _projects.First().Id;
            AttachSessionToWorkspace(projectId, created.Id, created.Name);
            _layout.SelectedSessionId = created.Id;
            _sessions = await ListWindowSessionsAsync();
            SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync(); FocusActiveTerminal();
        }
        finally { _refreshGate.Release(); _createLock.Release(); }
    }

    internal async Task SendTextToActivePaneAsync(string text, bool broadcastTemplate = false)
    {
        if (Session is not { } active) { Notice(Localization.Strings.T("Notice.NoActiveSession")); return; }
        // Only explicitly run templates follow the selected broadcast group. Git and history stay local.
        var group = broadcastTemplate && _broadcastInput && _broadcastTargets.Contains(active.Id) ? _broadcastTargets : null;
        if (!_connections.TryGetValue(active.Id, out var conn))
        {
            if (active.Pid == 0) { Notice(Localization.Strings.T("Notice.NoActiveSession")); return; }
            await GetTerminalAsync(active);
            if (!_connections.TryGetValue(active.Id, out conn)) return;
        }
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        const int chunkSize = 4096;
        for (var offset = 0; offset < bytes.Length; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, bytes.Length - offset);
            await conn.WriterStream.WriteAsync(bytes.AsMemory(offset, count));
            await conn.WriterStream.FlushAsync();
            if (group != null && group == _broadcastTargets)
                await BroadcastToSiblingPanesAsync(active.Id, bytes.AsMemory(offset, count));
        }
    }

    internal string ExpandCommandTemplate(string raw, SessionInfo? session, ProjectProfile? project,
        string clipboard = "", string selection = "")
    {
        var branch = _gitStatus?.Branch ?? string.Empty;
        return CommandTemplateEngine.Expand(raw, project?.Directory ?? "", session?.WorkingDirectory ?? project?.Directory ?? "",
            session?.Id ?? "", session is null ? "" : DisplayPaneTitle(session), branch, clipboard, selection);
    }

    internal async Task<string?> ExpandCommandTemplateInteractiveAsync(string raw, SessionInfo? session, ProjectProfile? project)
    {
        string clipboard = "", selection = "";
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                clipboard = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(cb) ?? "";
        }
        catch { }
        try
        {
            if (session is not null && _terminals.TryGetValue(session.Id, out var terminal)
                && terminal.Terminal?.Selection is { HasSelection: true } sel)
                selection = sel.GetSelectionText();
        }
        catch { }
        var expanded = ExpandCommandTemplate(raw, session, project, clipboard, selection);
        var inputs = CommandTemplateEngine.FindInputs(expanded);
        if (inputs.Count == 0) return expanded;
        var dialog = new FormDialog(Localization.Strings.T("Templates.InputTitle"), 480);
        var fields = new List<TextBox>();
        foreach (var input in inputs)
        {
            var label = string.IsNullOrWhiteSpace(input.Prompt)
                ? Localization.Strings.T("Templates.InputDefaultLabel") : input.Prompt;
            fields.Add(dialog.Text(label, input.DefaultValue));
        }
        if (await dialog.ShowDialog<bool>(this) != true) return null;
        return CommandTemplateEngine.SubstituteInputs(expanded, fields.Select(f => f.Text ?? "").ToList());
    }

    private async Task CloseSessionAsync(string sessionId)
    {
        var session = _sessions.FirstOrDefault(item => item.Id == sessionId);
        if (!await ConfirmCloseSessionsAsync([sessionId]) || !await CanCloseConfirmedAsync()) return;
        SessionInfo? closedSession = null;
        await _refreshGate.WaitAsync();
        try
        {
            if (SessionWindowClaimTable.IsClaimedByOther(sessionId, this)) return;
            _closingSessions.Add(sessionId);
            // Remove host history and local navigation state as one serialized close operation;
            // a timer refresh or PTY exit callback must not repaint the node between those steps.
            await _client.CloseConfirmedAsync(sessionId, session);
            if (session is not null) RememberClosedSession(session);
            CloseExitedPane(sessionId);
            _sessions.RemoveAll(item => item.Id == sessionId);
            RenderNavigation();
            await RenderWorkspaceAsync();
            C<TextBlock>("HostStatus").Text = (_broadcastInput ? Localization.Strings.T("Status.HostBroadcastPrefix") : "") + Localization.Strings.F("Status.HostRunning", _sessions.Count(item => item.State == SessionStates.Running));
            closedSession = session;
        }
        catch (SessionException ex) when (ex.Code == ErrorCodes.SessionChanged)
        {
            Notice(Localization.Strings.T("Recovery.TasksChanged"), true);
        }
        finally { _closingSessions.Remove(sessionId); _refreshGate.Release(); }
        if (closedSession is not null) await OfferWorktreeCleanupAsync(closedSession);
    }
    private void ReleaseTerminal(string id)
    {
        if(_terminalHosts.Remove(id, out var host) && _terminals.TryGetValue(id, out var attached)) host.Children.Remove(attached);
        _attachedTerminals.Remove(id);
        _shownPanes.Remove(id); _shownExits.Remove(id);
        if(_terminals.Remove(id,out var terminal))
        {
            CloseBarsOf(terminal);
            terminal.DetachConnection();
        }
        _reportedConnectionErrors.Remove(id);
        if(_connections.Remove(id,out var connection)) connection.Dispose();
    }
    private async Task<bool> ConfirmAsync(string title, string text, TopLevel? owner = null)
    {
        var result = await MessageBox.ShowMessageBoxModalAsync(
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            options: new MessageBoxOptions
            {
                Title = title, Type = MessageBoxKind.Confirm, OkButtonText = Localization.Strings.T("Dialog.Confirm"), CancelButtonText = Localization.Strings.T("Dialog.Cancel"), Width = 430
            },
            topLevel: owner ?? this);
        return result is DialogCode.Accepted;
    }
    private void InspectorClick(object? s, RoutedEventArgs e)
    {
        var inspector = C<Border>("Inspector");
        var opening = !inspector.IsVisible;
        if (opening && this.FindControl<Controls.SftpSidebarPanel>("SftpPanelControl") is { IsVisible: true } sftp)
        {
            _sftpDismissedSessionId = Session?.Id;
            sftp.HidePanel();
        }
        inspector.IsVisible = opening;
        if (!opening) FocusActiveTerminal();
    }
    private void NoticeCloseRequest(object? sender, EventArgs e) => HideNotice();
    private async void RevealClick(object? s, RoutedEventArgs e) => await Guard(OpenWorkspaceFolderAsync);
    private string? ResolveWorkspaceDirectory()
    {
        var sessionDirectory = Session?.WorkingDirectory;
        if (!string.IsNullOrWhiteSpace(sessionDirectory) && Directory.Exists(sessionDirectory)) return sessionDirectory;
        var projectDirectory = Project?.Directory;
        return !string.IsNullOrWhiteSpace(projectDirectory) && Directory.Exists(projectDirectory) ? projectDirectory : null;
    }
    private Task OpenWorkspaceFolderAsync()
    {
        var path = ResolveWorkspaceDirectory();
        if (path is null) { Notice(Localization.Strings.T("Notice.MissingWorkDir"), true); return Task.CompletedTask; }
        var (launcher, useShell) = OperatingSystem.IsWindows() ? ("explorer.exe", true) : OperatingSystem.IsMacOS() ? ("open", false) : ("xdg-open", false);
        var start = new ProcessStartInfo(launcher) { UseShellExecute = useShell };
        if (!useShell) start.ArgumentList.Add(path); else start.Arguments = $"\"{path}\"";
        Process.Start(start);
        return Task.CompletedTask;
    }
    private async void SearchClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        if(Session is not {} session || !_terminals.TryGetValue(session.Id,out var terminal)) { return; }
        var d = new FormDialog(Localization.Strings.T("Search.Title"),440); var input = d.Text(Localization.Strings.T("Search.Query"));
        d.Actions(async () => { var count = await terminal.FindInBufferAsync(input.Text ?? ""); Notice(Localization.Strings.F("Search.FoundNotice", count)); }, Localization.Strings.T("Search.FindBtn"));
        await d.ShowDialog<bool>(this);
    });
    private async void ThemeClick(object? s,RoutedEventArgs e) => await Guard(async () =>
    {
        var updated = System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(_settings, DesktopJsonContext.Instance.AppSettings), DesktopJsonContext.Instance.AppSettings)!;
        updated.Theme = updated.Theme == "dark" ? "light" : "dark";
        _store.SaveSettings(updated); _settings = updated; RefreshShortcuts(); await ApplyThemeAsync();
    });
    /// <summary>
    /// Derives the window surfaces from the current theme tokens at the shared opacity, so the title bar, sidebar,
    /// splitters, status bar and panes turn translucent together with the terminal instead of leaving one
    /// see-through rectangle in an opaque window. Text, accent and every control keep their token colours; only
    /// these backgrounds carry the alpha. The live opacity shortcuts call this directly and never rebuild the theme.
    /// </summary>
    protected override void OnApplyTemplate(Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        Dispatcher.UIThread.Post(MountCenteredCommandPill, DispatcherPriority.Loaded);
    }

    private void MountCenteredCommandPill()
    {
        var pill = this.FindControl<AtomUI.Desktop.Controls.Button>("CommandPalettePill");
        if (pill is null) return;
        var titleBar = pill.GetVisualAncestors().OfType<AtomUI.Desktop.Controls.WindowTitleBar>().FirstOrDefault()
            ?? this.GetVisualDescendants().OfType<AtomUI.Desktop.Controls.WindowTitleBar>().FirstOrDefault();
        if (titleBar is null || ReferenceEquals(titleBar.Title, pill)) return;
        if (pill.Parent is Panel parent) parent.Children.Remove(pill);
        TitleAlignment = AtomUI.Desktop.Controls.WindowTitleBarTitleAlignment.Center;
        IsTitleVisible = true;
        titleBar.TitleAlignment = AtomUI.Desktop.Controls.WindowTitleBarTitleAlignment.Center;
        titleBar.IsTitleVisible = true;
        void EnsurePillHitTestable()
        {
            for (Visual? cur = pill; cur is not null && !ReferenceEquals(cur, titleBar); cur = cur.GetVisualParent())
            {
                if (cur is InputElement ie && !ie.IsHitTestVisible) ie.IsHitTestVisible = true;
            }
        }
        pill.AttachedToVisualTree += (_, _) => EnsurePillHitTestable();
        titleBar.TitleTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => pill);
        titleBar.Title = pill;
        Dispatcher.UIThread.Post(EnsurePillHitTestable, DispatcherPriority.Render);
    }

    private void ApplyBackgroundImage()
    {
        var path = (_settings.TerminalBackgroundImage ?? "").Trim();
        if (!string.Equals(_loadedBgImagePath, path, StringComparison.OrdinalIgnoreCase))
        {
            _bgImageBitmap?.Dispose();
            _bgImageBitmap = null;
            _loadedBgImagePath = path;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try { _bgImageBitmap = new Avalonia.Media.Imaging.Bitmap(path); }
                catch (Exception ex) { Log.Warning(ex, "Failed to load terminal background image {Path}", path); }
            }
        }
        if (this.FindControl<Image>("TerminalBgImage") is { } img)
        {
            img.Source = _bgImageBitmap;
            img.Opacity = Math.Clamp(double.IsFinite(_settings.TerminalBackgroundImageOpacity) ? _settings.TerminalBackgroundImageOpacity : 20, 0, 100) / 100.0;
            img.IsVisible = _bgImageBitmap is not null;
        }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, string> _appliedPalettes = new();
    private readonly HashSet<SolidColorBrush> _surfaceBrushes = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Sets a surface resource by changing the colour of the brush already published under it. Assigning
    /// a NEW brush to an application resource makes every control holding a DynamicResource look it up
    /// again -- a walk of the whole visual tree, six times per appearance change -- while a brush's colour
    /// change only repaints the controls that draw with it.
    /// </summary>
    private void SetSurfaceBrush(string key, IBrush value)
    {
        var resources = Application.Current!.Resources;
        var color = value is ISolidColorBrush solid ? solid.Color : Colors.Transparent;
        if (resources.TryGetValue(key, out var existing) && existing is SolidColorBrush owned && _surfaceBrushes.Contains(owned))
        {
            if (owned.Color != color) owned.Color = color;
            return;
        }
        var brush = new SolidColorBrush(color);
        _surfaceBrushes.Add(brush);
        resources[key] = brush;
    }

    private void ApplySurfaceAppearance()
    {
        var alpha = SurfaceAlpha;
        var translucent = Translucent;
        // The chrome keeps a little more body than the terminal: without it a fully translucent window reads
        // as one flat haze with no hierarchy between title bar, sidebar and the terminal it surrounds. The
        // curve is zero at 0% and 100%, so the ends stay uniform.
        var chrome = alpha >= 0.995 ? 1d : Math.Clamp(alpha + (1 - alpha) * alpha * 0.35, 0, 1);
        var layout = Token(SharedTokenKey.ColorBgLayout, Colors.Black);
        var container = Token(SharedTokenKey.ColorBgContainer, Colors.Black);
        var terminalBase = ResolveTerminalBackgroundColor();
        static Color BlendColor(Color a, Color b, double t) => Color.FromRgb(
            (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));
        var paneHeader = BlendColor(terminalBase, container, 0.42);
        SetSurfaceBrush("SurfaceLayout", Tinted(layout, chrome));
        SetSurfaceBrush("SurfaceContainer", Tinted(container, chrome));
        SetSurfaceBrush("SurfacePaneHeader", Tinted(paneHeader, chrome));
        SetSurfaceBrush("SurfaceElevated", Tinted(Token(SharedTokenKey.ColorBgElevated, Colors.Black), chrome));
        // Hairlines carry pane borders and splitters, so they keep most of their weight on any wallpaper.
        SetSurfaceBrush("SurfaceLine", Tinted(Token(SharedTokenKey.ColorBorderSecondary, Colors.Gray), Math.Max(chrome, 0.55)));
        // The pane frame carries the terminal tint, so the header strip and the gap around the terminal share it;
        // the terminal control itself then paints a clear background and the pane keeps exactly one tint layer.
        SetSurfaceBrush("SurfaceTerminal", translucent ? TerminalBackgroundBrush() : Tinted(container, 1));

        TransparencyBackgroundFallback = Tinted(layout, 1);
        Background = translucent ? Brushes.Transparent : Tinted(layout, 1);
        // The hint is process-lifetime independent under the WinUI compositor, but re-setting it on every
        // opacity tick would rebuild the material; only a material change needs it.
        if (_surfaceHintMaterial != _settings.BackdropMaterial)
        {
            _surfaceHintMaterial = _settings.BackdropMaterial;
            TransparencyLevelHint = TransparencyHintFor(_settings.BackdropMaterial);
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(ApplyWindowsBackdrop, Avalonia.Threading.DispatcherPriority.Background);

        var text = TextBrush;
        var terminalTheme = BuildTerminalTheme();
        // Re-colouring a terminal repaints its whole buffer; an opacity or material change leaves the
        // palette as it was, so only a real palette change pays for it.
        var paletteSignature = string.Join("|", terminalTheme.Foreground, terminalTheme.Background, terminalTheme.Cursor,
            terminalTheme.Black, terminalTheme.Red, terminalTheme.Green, terminalTheme.Yellow, terminalTheme.Blue, terminalTheme.Magenta,
            terminalTheme.Cyan, terminalTheme.White, terminalTheme.BrightBlack, terminalTheme.BrightRed, terminalTheme.BrightGreen,
            terminalTheme.BrightYellow, terminalTheme.BrightBlue, terminalTheme.BrightMagenta, terminalTheme.BrightCyan, terminalTheme.BrightWhite);
        ApplyBackgroundImage();
        var clearTerminalBg = translucent || _bgImageBitmap is not null;
        foreach (var terminal in _terminals.Values)
        {
            // Only what depends on the opacity: re-assigning the font made every wheel notch relayout the
            // whole terminal buffer. While translucent or showing a background image, the layer under the
            // terminal carries the tint/wallpaper so the terminal itself stays transparent.
            terminal.Background = clearTerminalBg ? Brushes.Transparent : TerminalBackgroundBrush();
            terminal.Foreground = text;
            terminal.CursorColor = TerminalAppearanceSettings.ResolveCursorColor(_settings.CursorColor, terminalTheme.Cursor);
            try
            {
                if (terminal.Terminal is { } xt
                    && !(_appliedPalettes.TryGetValue(xt, out var applied) && applied == paletteSignature))
                {
                    xt.Options.MinimumContrastRatio = EffectiveMinimumContrastRatio();
                    xt.Colors.ApplyTheme(terminalTheme);
                    _appliedPalettes.AddOrUpdate(xt, paletteSignature);
                    terminal.InvalidateVisual();
                }
            }
            catch (NullReferenceException) { /* Control template not yet applied; Options handles initial theme. */ }
        }
        UpdateCursorBlink();
        UpdatePaneHighlights();
    }

    /// <summary>
    /// Applies the colour preset and appearance through the AtomUI theme manager, then re-derives the window
    /// surfaces from the new tokens. A selection equal to the current one is a no-op for the manager.
    /// </summary>
    private async Task ApplyThemeAsync()
    {
        var manager = Application.Current!.GetThemeManager();
        if (manager is not null)
        {
            try
            {
                var themeWatch = System.Diagnostics.Stopwatch.StartNew();
                var result = await manager.ApplyAsync(ColorThemes.Selection(_settings.ColorTheme, _settings.Theme != "light", _settings.EnableAnimations));
                Classes.Set("no-motion", !_settings.EnableAnimations);
                Motion.Enabled = _settings.EnableAnimations;
                Log.Debug("perf theme.apply {Ms}ms preset={Preset} theme={Theme}", themeWatch.ElapsedMilliseconds, _settings.ColorTheme, _settings.Theme);
                if (result.Status == ThemeTransitionStatus.Failed)
                {
                    Log.Warning(result.Exception, "Theme update failed: {Diagnostics}", string.Join("; ", result.Diagnostics));
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Theme update failed");
            }
        }
        _backdropSignature = "";
        var surfaceWatch = System.Diagnostics.Stopwatch.StartNew();
        ApplySurfaceAppearance();
        Log.Debug("perf theme.surface {Ms}ms", surfaceWatch.ElapsedMilliseconds);
    }

    private void RebuildTray()
    {
        if (OperatingSystem.IsWindows()) _windowsTray?.Dispose();
        _windowsTray = null;
        _tray?.Dispose();
        _tray = null;
        SetupTray();
    }

    private void SetupTray()
    {
        if (HasTray) return;
        void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            SetPolling(true);
        }
        // A second launch asks the owner to surface through SingleInstance instead of opening a rival window.
        SingleInstance.ShowRequested = ShowFromTray;
        SingleInstance.ToggleRequested = ToggleSummonFromHotkey;
        SingleInstance.OpenDirectoryRequested = dir =>
        {
            ShowFromTray();
            _ = Guard(() => OpenOrAddProjectDirectoryAsync(dir));
        };
        SingleInstance.NewWindowRequested = () => _ = Guard(OpenNewWindowAsync);
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", OperatingSystem.IsWindows() ? "app.ico" : "app.png");
        var hasIcon = File.Exists(iconPath);
        if (hasIcon) Icon = new WindowIcon(iconPath);
        if (OperatingSystem.IsWindows())
        {
            // Avalonia draws TrayIcon.Menu with its own presenters (TrayIconImpl.TrayPopupRoot), which this
            // FluentTheme-free app does not theme: the popup had no size, right-clicking looked dead and the
            // only quit entry was unreachable. A native Win32 menu needs no app theme.
            WindowsTrayIcon.TrayEntry Entry(string key, Action action, bool separatorBefore = false) =>
                new(Localization.Strings.T(key), action, separatorBefore);
            try
            {
                _windowsTray = new WindowsTrayIcon(TrayTooltipText(), hasIcon ? iconPath : null, ShowFromTray,
                [
                    Entry("Tray.Open", ShowFromTray),
                    Entry("Tray.NewWorkspace", () => { ShowFromTray(); _ = Guard(NewWorkspaceAsync); }),
                    Entry("Tray.RestartHost", () => { ShowFromTray(); _ = Guard(RestartIdleHostAsync); }),
                    Entry("Tray.Settings", () => { ShowFromTray(); SettingsClick(this, new RoutedEventArgs()); }),
                    Entry("Tray.CheckUpdates", () => { ShowFromTray(); _ = CheckForUpdatesAsync(false); }, separatorBefore: true),
                    Entry("Tray.InstallUpdate", () => { ShowFromTray(); _ = Guard(OfferInstallAsync); }),
                    Entry("Tray.Quit", Quit, separatorBefore: true),
                    Entry("Tray.QuitAll", () => _ = QuitAllAsync())
                ]);
                // A click on a notification opens the terminal it was about, not just the window.
                _windowsTray.BalloonClicked += () => { ShowFromTray(); OpenLastNotified(); };
            }
            catch (Exception ex)
            {
                // A tray is a convenience; never let its absence abort start-up.
                Log.Warning(ex, "Native tray icon unavailable");
            }
            return;
        }
        var menu = new NativeMenu();
        var open = new NativeMenuItem(Localization.Strings.T("Tray.Open"));
        open.Click += (_,_) => ShowFromTray();
        var newWorkspace = new NativeMenuItem(Localization.Strings.T("Tray.NewWorkspace"));
        newWorkspace.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => { ShowFromTray(); await Guard(NewWorkspaceAsync); });
        var restartHost = new NativeMenuItem(Localization.Strings.T("Tray.RestartHost"));
        restartHost.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => { ShowFromTray(); await Guard(RestartIdleHostAsync); });
        var settingsItem = new NativeMenuItem(Localization.Strings.T("Tray.Settings"));
        settingsItem.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { ShowFromTray(); SettingsClick(this, new RoutedEventArgs()); });
        var checkUpdates = new NativeMenuItem(Localization.Strings.T("Tray.CheckUpdates"));
        checkUpdates.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => { ShowFromTray(); await CheckForUpdatesAsync(false); });
        var about = new NativeMenuItem(Localization.Strings.T("Tray.About"));
        about.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => { ShowFromTray(); await Guard(ShowAboutAsync); });
        var installUpdate = new NativeMenuItem(Localization.Strings.T("Tray.InstallUpdate"));
        installUpdate.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => { ShowFromTray(); await Guard(OfferInstallAsync); });
        var quit = new NativeMenuItem(Localization.Strings.T("Tray.Quit"));
        quit.Click += (_,_) => Quit();
        var quitAll = new NativeMenuItem(Localization.Strings.T("Tray.QuitAll"));
        quitAll.Click += (_,_) => Avalonia.Threading.Dispatcher.UIThread.Post(async () => await QuitAllAsync());
        menu.Items.Add(open); menu.Items.Add(newWorkspace); menu.Items.Add(restartHost); menu.Items.Add(settingsItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(checkUpdates); menu.Items.Add(installUpdate); menu.Items.Add(about);
        menu.Items.Add(new NativeMenuItemSeparator()); menu.Items.Add(quit); menu.Items.Add(quitAll);
        _tray = new TrayIcon { ToolTipText = TrayTooltipText(), Menu = menu };
        if (hasIcon) { _tray.Icon = new WindowIcon(iconPath); }
        _tray.Clicked += (_,_) => ShowFromTray(); TrayIcon.SetIcons(Application.Current!,new TrayIcons{_tray});
    }
    private static string TrayTooltipText() => AppVersion.IsPreview
        ? $"{Localization.Strings.T("Tray.Tooltip")} (Preview {AppVersion.Current})"
        : Localization.Strings.T("Tray.Tooltip");
    private void OnClosing(object? s,WindowClosingEventArgs e)
    {
        if (IsPrimaryWindow && !_quitting && _settings.CloseToTray && HasTray)
        {
            e.Cancel = true; Hide();
            // The download window is owned, so it has to be hidden explicitly; the transfer continues.
            _downloadWindow?.Hide();
            SetPolling(false); return;
        }
        if (IsPrimaryWindow && Application.Current is App appWindowsBeforeClose)
        {
            _quitting = true;
            foreach (var other in appWindowsBeforeClose.Windows.Where(w => !w.IsPrimaryWindow && !ReferenceEquals(w, this)).ToList())
                other.Close();
        }
        _quitting = true; _timer.Stop(); _gitTimer.Stop(); _sshChildTimer?.Stop(); FlushPendingSettings();
        if (IsPrimaryWindow) SaveLayout();
        // An owned window keeps the application alive; it must not outlive the main window.
        _downloadWindow?.CloseForReal(); _downloadWindow = null;
        if (IsPrimaryWindow && Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktopLifetime)
        {
            foreach (var w in desktopLifetime.Windows.ToList())
            {
                if (w is UpdateDownloadWindow dl) dl.CloseForReal();
            }
        }
        foreach(var id in _terminals.Keys.ToList()) { ReleaseTerminal(id); }
        SessionWindowClaimTable.ReleaseAll(this);
        _windowClosedCts.Cancel();
        if (!IsPrimaryWindow)
        {
            _globalHotkey?.Dispose();
            _bgImageBitmap?.Dispose();
            _bgImageBitmap = null;
            if (Application.Current is App app) app.UnregisterWindow(this);
            return;
        }
        if (MultiWindowPolicy.ShouldStopHostOnClose(IsPrimaryWindow))
            _client.Dispose();
        SingleInstance.ShowRequested = null;
        SingleInstance.ToggleRequested = null;
        SingleInstance.OpenDirectoryRequested = null;
        SingleInstance.NewWindowRequested = null;
        _globalHotkey?.Dispose();
        _bgImageBitmap?.Dispose();
        _bgImageBitmap = null;
        if (OperatingSystem.IsWindows()) _windowsTray?.Dispose();
        _tray?.Dispose();
    }
    /// <summary>
    /// Nobody reads the Git status of a minimized window, and every tick starts a git process (hundreds of
    /// milliseconds of CPU in a large repository): stop it while minimized and refresh once on restore.
    /// Only a pause this made is undone here; the tray's SetPolling owns the timers otherwise.
    /// </summary>
    private void PauseGitPollingWhileMinimized()
    {
        if (_quitting) return;
        if (WindowState == WindowState.Minimized)
        {
            if (!_gitTimer.IsEnabled) return;
            _gitTimer.Stop();
            _gitPausedWhileMinimized = true;
            return;
        }
        if (!_gitPausedWhileMinimized) return;
        _gitPausedWhileMinimized = false;
        if (!IsVisible || _gitTimer.IsEnabled) return;
        _gitTimer.Start();
        _ = RefreshGitStatusSafeAsync();
        async Task RefreshGitStatusSafeAsync()
        {
            try { await RefreshGitStatusAsync(); } catch (Exception ex) { Log.Error(ex, "git refresh on restore failed"); }
        }
    }
    private bool _gitPausedWhileMinimized;

    /// <summary>Stops the 3s/15s polling while the window lives in the tray, and resumes on show.</summary>
    internal void SetPolling(bool enabled)
    {
        if (_quitting) return;
        if (enabled)
        {
            if (!_timer.IsEnabled) _timer.Start();
            _sshChildTimer?.Start();
            if (!_gitTimer.IsEnabled) _gitTimer.Start();
            _ = RefreshAsync();
            return;
        }
        _timer.Stop();
        _gitTimer.Stop();
        _sshChildTimer?.Stop();
        // Free terminal control buffers while hidden in the tray; Host replay restores them on show.
        foreach (var id in _terminals.Keys.ToList()) ReleaseTerminal(id);
        _workspaceKey = "";
    }

    private void UpdateCursorBlink()
    {
        foreach (var (id, terminal) in _terminals)
        {
            var shouldBlink = _settings.CursorBlink && IsActive && id == _layout.SelectedSessionId;
            if (terminal.CursorBlink != shouldBlink) terminal.CursorBlink = shouldBlink;
        }
    }
    private void Quit() { _quitting = true; Close(); }

    /// <summary>
    /// Leaves nothing behind: stops the session host (which ends the PTY processes) before the UI quits.
    /// "Quit UI" keeps background sessions alive; this is the entry for a real exit.
    /// </summary>
    internal async Task QuitAllAsync()
    {
        HashSet<RunningProcess> running;
        try { running = RunningProcess.Capture(await _client.ListAsync()); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Unable to list sessions before exit");
            Notice(Localization.Strings.T("Recovery.ExitFailed"), true);
            return;
        }
        if (!await ConfirmRunningCountAsync(running.Count))
        {
            Log.Information("Quit all cancelled by the running-session prompt");
            return;
        }
        Log.Information("Quitting everything: stopping the session host and closing the window");
        if (await TryShutdownHostAsync(running) is { } error) Notice(Localization.Strings.T(error), true);
        else Quit();
    }
    /// <summary>
    /// Avalonia only has to hand us an alpha-capable surface. The blur itself is requested from DWM (see
    /// <see cref="WindowsBackdrop"/>), because the compositor's own material is built from the desktop
    /// wallpaper and therefore blurs the desktop instead of the windows behind the window. "off" releases
    /// the surface so no material can stay translucent.
    /// </summary>
    private static WindowTransparencyLevel[] TransparencyHintFor(string material) =>
        material == "off" ? [WindowTransparencyLevel.None] : [WindowTransparencyLevel.Transparent];

    /// <summary>
    /// Avalonia 12 draws WindowDrawnDecorations underneath the window content, and AtomUI's theme paints
    /// its PART_WindowFrame with the opaque Ant Design background (#141414). That layer sat under every
    /// transparent surface, so no backdrop material could ever show. It lives in the TopLevelHost, outside
    /// this window's logical tree, so it is cleared here for this window only (dialogs keep their frame).
    /// </summary>
    private void ApplyWindowFrameSurface(bool translucent)
    {
        Avalonia.Visual root = this;
        while (Avalonia.VisualTree.VisualExtensions.GetVisualParent(root) is { } parent) root = parent;
        foreach (var frame in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<Border>().Where(b => b.Name == "PART_WindowFrame"))
        {
            if (translucent) frame.Background = Brushes.Transparent;
            else frame.ClearValue(Border.BackgroundProperty);
        }
    }

    /// <summary>
    /// Applies exactly one window material and keeps it in sync with the theme, the opacity and the window
    /// state. The blur is requested from DWM, so it covers whatever is actually behind the window (other
    /// windows included) instead of the wallpaper-only brush the compositor offers.
    /// </summary>
    private void ApplyWindowsBackdrop()
    {
        var translucent = Translucent;
        ApplyWindowFrameSurface(translucent);
        if (!OperatingSystem.IsWindows()) return;
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return;
        var material = translucent ? _settings.BackdropMaterial : "off";
        var canvas = Token(SharedTokenKey.ColorBgLayout, Colors.Black);
        // The tint lives in the surface brushes (they carry the palette colour at the requested opacity), so
        // the window material only supplies the blur. A heavy tint here would darken the window twice.
        // Quantized to eight steps: one wheel notch must not cost two DwmSetWindowAttribute calls.
        var tint = (byte)(Math.Round(Math.Round(28 * Math.Clamp(SurfaceAlpha, 0.35, 1)) / 8d) * 8);
        var signature = $"{material}|{tint}|{_settings.Theme}";
        if (_backdropSignature == signature) return;
        _backdropSignature = signature;
        var path = WindowsBackdrop.Apply(handle, material, _settings.Theme != "light", tint, canvas.R, canvas.G, canvas.B);
        Log.Information("Backdrop material={Material} path={Path} actual={Actual} alpha={Alpha} tint={Tint}", material, path, ActualTransparencyLevel, SurfaceAlpha, tint);
    }

    private void RefreshShortcuts()
    {
        _shortcuts = ShortcutMap.Resolve(_settings.Shortcuts);
        if (this.FindControl<TextBlock>("CommandPaletteShortcutText") is { } pillShortcut)
        {
            pillShortcut.Text = ShortcutMap.Hint(_shortcuts, "palette.open");
            pillShortcut.IsVisible = pillShortcut.Text.Length > 0;
        }
        // The terminals act on their own keys (copy, zoom, scrollback) with the user's bindings.
        var gestures = TerminalGestures.From(_shortcuts);
        foreach (var terminal in _terminals.Values) terminal.Gestures = gestures;
        _terminalGestures = gestures;
        // Every key hint in the interface ("{key:...}" in the strings) follows the new bindings.
        var map = _shortcuts;
        Localization.Strings.KeyHint = id => ShortcutMap.Hint(map, id);
        Localization.Strings.ApplyResources(Application.Current);
    }
    private Iciclecreek.Terminal.TerminalGestureTable _terminalGestures = TerminalGestures.From(ShortcutMap.Resolve(null));
    internal bool ShortcutMatches(string id, Key key, KeyModifiers modifiers) => ShortcutMap.Matches(_shortcuts, id, key, modifiers);
    private async void OnKeyDown(object? s,KeyEventArgs e)
    {
        if (HandleSwitcherKey(e)) return;
        var action = ShortcutMap.ActionFor(_shortcuts, e.Key, e.KeyModifiers);
        var terminalFocused = Session is { } focusedSession && _terminals.TryGetValue(focusedSession.Id, out var focusedTerm) && focusedTerm.IsKeyboardFocusWithin;
        if (terminalFocused && action is "terminal.search" or "terminal.ai-command")
        {
            var alternate = Session is { } alternateSession
                && _terminals.TryGetValue(alternateSession.Id, out var alternateTerminal)
                && alternateTerminal.IsAlternateBuffer;
            if (ShortcutMap.PassesThroughAlternateBuffer(action, e.KeyModifiers, OperatingSystem.IsMacOS(), alternate))
                return;
        }
        if (action == "terminal.paste" && terminalFocused)
        {
            // TermFold pastes itself, in every screen mode as it always has: copied files and screenshots become paths.
            e.Handled = true;
            await Guard(() => PasteIntoSessionAsync(Session!.Id));
            return;
        }
        // The terminal carries these out with its own rules (a copy without a selection reaches the program).
        if (action is not null && ShortcutMap.IsTerminalOwned(action) && terminalFocused) return;
        // Clipboard keys outside a terminal belong to whatever has the focus (a text field, a list).
        if (action is "terminal.copy" or "terminal.copy-or-interrupt" or "terminal.cut" or "terminal.select-input" or "terminal.paste" && !terminalFocused) return;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox &&
            action is not ("terminal.zoom-in" or "terminal.zoom-out" or "terminal.zoom-reset" or "window.opacity-up" or "window.opacity-down" or "window.opacity-reset"))
            return;
        // From a key, next/previous workspace hold the switcher open while their modifier is down.
        if (action is "workspace.next" or "workspace.previous")
        {
            e.Handled = true;
            var modifiers = e.KeyModifiers;
            await Guard(() => CycleWorkspaceFromKeyAsync(action == "workspace.next", modifiers));
            return;
        }
        if (action is "project.next" or "project.previous")
        {
            e.Handled = true;
            var modifiers = e.KeyModifiers;
            await Guard(() => CycleProjectFromKeyAsync(action == "project.next", modifiers));
            return;
        }
        if (action is not null)
        { e.Handled = true; await Guard(() => ExecuteShortcutAsync(action)); }
    }
    /// <summary>
    /// Adjusts the window-wide background opacity live; every surface and terminal follows it. The wheel
    /// gesture stays silent (the change is visible) while the keyboard shortcut reports the new value.
    /// </summary>
    internal Task ChangeSurfaceOpacity(int delta, bool reset = false, bool quiet = false)
    {
        _settings.TerminalBackgroundOpacity = reset
            ? 100
            : Math.Clamp(_settings.TerminalBackgroundOpacity + delta, 0, 100);
        // Persisting on every notch meant a SQLite write per wheel event; the in-memory value is the source
        // of truth and the debounce flushes it once the gesture stops.
        _settingsSavePending = true;
        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
        if (quiet) ScheduleSurfaceAppearance();
        else ApplySurfaceAppearance();
        if (!quiet) Notice(Localization.Strings.F("Notice.Opacity", _settings.TerminalBackgroundOpacity));
        return Task.CompletedTask;
    }

    /// <summary>Writes settings once a burst of live changes (wheel, resize) has settled.</summary>
    private void FlushPendingSettings()
    {
        _settingsSaveTimer.Stop();
        if (!_settingsSavePending) return;
        _settingsSavePending = false;
        _store.SaveSettings(_settings);
    }

    /// <summary>
    /// Coalesces wheel-driven opacity changes into one appearance update per frame. Re-deriving the palette
    /// brushes re-resolves every DynamicResource, so a fast spin must not do that per notch.
    /// </summary>
    private void ScheduleSurfaceAppearance()
    {
        if (_opacityApplyScheduled) return;
        _opacityApplyScheduled = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _opacityApplyScheduled = false;
            ApplySurfaceAppearance();
        }, Avalonia.Threading.DispatcherPriority.Render);
    }

    /// <summary>Windows Terminal steps the opacity by one percent per wheel notch.</summary>
    internal const int OpacityWheelStep = 1;

    /// <summary>
    /// Ctrl+Shift+wheel steps the background opacity and Ctrl+wheel zooms the text, both as in Windows
    /// Terminal. Kept separate from the key handler so the regression can drive it without a pointer.
    /// </summary>
    internal void HandleWheel(KeyModifiers modifiers, double delta)
    {
        if (Math.Abs(delta) < 0.01) return;
        if (modifiers.HasFlag(KeyModifiers.Control) && modifiers.HasFlag(KeyModifiers.Shift))
        {
            _ = ChangeSurfaceOpacity(delta > 0 ? OpacityWheelStep : -OpacityWheelStep, quiet: true);
            return;
        }
        if (!modifiers.HasFlag(KeyModifiers.Control)) return;
        if (Session is not { } session || !_terminals.TryGetValue(session.Id, out var terminal)) return;
        if (delta > 0) terminal.ZoomIn(); else terminal.ZoomOut();
    }

    /// <summary>Only Ctrl combinations are terminal gestures; everything else scrolls as usual.</summary>
    private void OnPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        e.Handled = true;
        HandleWheel(e.KeyModifiers, e.Delta.Y);
    }

    /// <summary>
    /// Windows Terminal's toggleFullscreen, reachable through F11 (rebindable) or Alt+Enter. AtomUI's toggle keeps
    /// its full-screen title bar in step but ignores a maximized window, while Windows Terminal goes full screen
    /// from any state, so a maximized window is restored first.
    /// </summary>
    internal new void ToggleFullScreen()
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
        }
        base.ToggleFullScreen();
    }

    private void RememberPane(string id)
    {
        _paneMru.Remove(id);
        _paneMru.Insert(0, id);
        if (_paneMru.Count > 16) _paneMru.RemoveRange(16, _paneMru.Count - 16);
    }

    /// <summary>Windows Terminal's ctrl+alt+left: back to the pane used before the current one.</summary>
    internal void FocusPreviousPane()
    {
        var current = _layout.SelectedSessionId;
        var visible = PaneLayout.SessionIds(_layout.Panes).ToHashSet(StringComparer.Ordinal);
        var target = _paneMru.FirstOrDefault(id => id != current && visible.Contains(id));
        if (target is null) return;
        ActivatePane(target);
    }

    /// <summary>Applies an operation to the focused pane's terminal, if one is live.</summary>
    private void RunTerminal(Action<TerminalControl> action)
    {
        if (Session is not { } session || !_terminals.TryGetValue(session.Id, out var terminal)) return;
        action(terminal);
    }

    /// <summary>
    /// Marker palette for the dot in front of a terminal title. The first entry means "follow the tool
    /// preset"; the rest are explicit picks and cycle on click.
    /// </summary>
    private static readonly string[] PaneMarkers =
        ["", "#7C8CFF", "#45C97A", "#E5C07B", "#E06C75", "#C678DD", "#56B6C2", "#4FB3D9"];

    private ToolProfile? ToolForSession(string sessionId)
    {
        var session = _sessions.FirstOrDefault(candidate => candidate.Id == sessionId);
        if (session is null) return null;
        var executable = Path.GetFileNameWithoutExtension(session.Executable);
        return _tools.FirstOrDefault(tool => string.Equals(
            Path.GetFileNameWithoutExtension(tool.Executable), executable, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Colour of the terminal marker dot: explicit pick first, tool preset otherwise.</summary>
    internal Color PaneMarkerColor(string sessionId)
    {
        var stored = _layout.SessionColors.GetValueOrDefault(sessionId) ?? "";
        var text = stored.Length == 0 ? ToolForSession(sessionId)?.Color ?? "#7C8CFF" : stored;
        return Color.TryParse(text, out var color) ? color : Colors.Gray;
    }

    private void ToggleSummonFromHotkey()
    {
        if (IsVisible && WindowState != WindowState.Minimized && IsActive)
        {
            _downloadWindow?.Hide();
            Hide();
            SetPolling(false);
            return;
        }
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        SetPolling(true);
        FocusActiveTerminal();
    }

    /// <summary>Advances the marker colour of one terminal and persists it with the layout.</summary>
    internal Color CyclePaneMarker(string sessionId)
    {
        var current = _layout.SessionColors.GetValueOrDefault(sessionId) ?? "";
        var index = Array.IndexOf(PaneMarkers, current);
        var next = index < 0 ? PaneMarkers[1] : PaneMarkers[(index + 1) % PaneMarkers.Length];
        if (next.Length == 0) _layout.SessionColors.Remove(sessionId);
        else _layout.SessionColors[sessionId] = next;
        SaveLayout();
        return PaneMarkerColor(sessionId);
    }

    internal Color SetPaneMarker(string sessionId, string hex)
    {
        if (string.IsNullOrEmpty(hex)) _layout.SessionColors.Remove(sessionId);
        else _layout.SessionColors[sessionId] = hex;
        SaveLayout();
        return PaneMarkerColor(sessionId);
    }

    /// <summary>
    /// The materials this OS can draw, in settings order. Acrylic, Mica and blur are DWM effects, so other
    /// platforms get plain transparency only; Mica needs Windows 11 (build 22000).
    /// </summary>
    internal static readonly string[] SupportedMaterials = OperatingSystem.IsWindows()
        ? (Environment.OSVersion.Version.Build >= 22000
            ? ["acrylic", "mica", "blur", "transparent", "off"]
            : ["acrylic", "blur", "transparent", "off"])
        : ["transparent", "off"];

    private static readonly string[] MaterialCycle = ["off", .. SupportedMaterials.Where(m => m != "off")];

    private static string MaterialLabel(string material) => material switch
    {
        "acrylic" => Localization.Strings.T("Material.Acrylic"),
        "mica" => Localization.Strings.T("Material.Mica"),
        "blur" => Localization.Strings.T("Material.Blur"),
        "transparent" => Localization.Strings.T("Material.Transparent"),
        _ => Localization.Strings.T("Material.Off")
    };

    /// <summary>Cycles the window material without opening the settings page, so the looks can be compared live.</summary>
    private Task CycleBackdropMaterialAsync()
    {
        var index = Array.IndexOf(MaterialCycle, _settings.BackdropMaterial);
        var next = MaterialCycle[(index + 1 + MaterialCycle.Length) % MaterialCycle.Length];
        _settings.BackdropMaterial = next;
        _store.SaveSettings(_settings);
        _backdropSignature = "";
        ApplySurfaceAppearance();
        Notice(Localization.Strings.F("Notice.Material", MaterialLabel(next)));
        return Task.CompletedTask;
    }

    /// <summary>Windows Terminal's ctrl+alt+1..8 switches to that tab; here it activates workspace N.</summary>
    private async Task ActivateWorkspaceIndexAsync(int index)
    {
        var workspaces = _layout.WorkspaceTabs.Where(w => w.ProjectId == _layout.SelectedProjectId).ToArray();
        if (index < 0 || index >= workspaces.Length) return;
        await SelectWorkspaceAsync(workspaces[index]);
    }

    internal async Task ExecuteShortcutAsync(string id)
    {
        switch (id)
        {
            case "terminal.paste":
                if (Session is { } paste) await PasteIntoSessionAsync(paste.Id);
                break;
            case "window.quit": Quit(); break;
            case "terminal.new": await NewSessionAsync(); break;
            case "terminal.pick-tool": await NewToolSessionAsync(); break;
            case "workspace.last":
                if (_layout.WorkspaceTabs.LastOrDefault(w => w.ProjectId == _layout.SelectedProjectId) is { } lastWorkspace)
                    await SelectWorkspaceAsync(lastWorkspace);
                break;
            case "pane.duplicate": await DuplicateSessionAsync(); break;
            case "attention.next": await JumpToNextAttentionAsync(); break;
            case var go when go.StartsWith("workspace.go-", StringComparison.Ordinal) && int.TryParse(go["workspace.go-".Length..], out var number):
                await ActivateWorkspaceIndexAsync(number - 1); break;
            case "terminal.copy" or "terminal.copy-or-interrupt":
                if (Session is { } copyFrom && _terminals.TryGetValue(copyFrom.Id, out var copyTerminal) && copyTerminal.Terminal?.Selection?.HasSelection == true)
                    await CopyFromTerminalAsync(copyTerminal);
                break;
            case "terminal.cut":
                if (Session is { } cutFrom && _terminals.TryGetValue(cutFrom.Id, out var cutTerminal))
                {
                    try { await cutTerminal.CutAsync(); }
                    catch (Exception ex) { ReportClipboardFailure(ClipboardOperation.Cut, ex); }
                }
                break;
            case "terminal.select-input": if (Session is { } selectIn && _terminals.TryGetValue(selectIn.Id, out var selectTerminal)) await selectTerminal.SelectInputAsync(); break;
            case "session.reopen": await ReopenLastClosedAsync(); break;
            case "Window.NewWindow":
            case "window.new":
                await OpenNewWindowAsync(); break;
            case "pane.broadcast": await ChooseBroadcastAsync(); break;
            case "pane.zoom": TogglePaneZoom(); break;
            case "git.diff": await OpenGitDiffDrawerAsync(); break;
            case "pane.focus-previous": FocusPreviousPane(); break;
            case "window.fullscreen": ToggleFullScreen(); break;
            case "window.settings": SettingsClick(this, new RoutedEventArgs()); break;
            case "window.material-cycle": await CycleBackdropMaterialAsync(); break;
            case "terminal.scroll-top": RunTerminal(terminal => terminal.ScrollToTop()); break;
            case "terminal.scroll-bottom": RunTerminal(terminal => terminal.ScrollToBottom()); break;
            case "terminal.scroll-page-up": RunTerminal(terminal => terminal.ScrollPageUp()); break;
            case "terminal.scroll-page-down": RunTerminal(terminal => terminal.ScrollPageDown()); break;
            case "terminal.clear-screen": RunTerminal(terminal => terminal.ClearScreen()); break;
            case "terminal.previous-prompt": RunTerminal(terminal => terminal.ScrollToPreviousPrompt()); break;
            case "terminal.next-prompt": RunTerminal(terminal => terminal.ScrollToNextPrompt()); break;
            case "Terminal.CopyLastCommandOutput":
            case "terminal.copy-last-command-output":
                if (Session is { } outputSession) await CopyLastCommandOutputAsync(outputSession.Id); break;
            case "workspace.new": await NewWorkspaceAsync(); break;
            case "pane.split-vertical": await CreateShellAsync("vertical"); break;
            case "pane.split-horizontal": await CreateShellAsync("horizontal"); break;
            case "pane.focus-left": MovePaneFocus(Key.Left); break;
            case "pane.focus-right": MovePaneFocus(Key.Right); break;
            case "pane.focus-up": MovePaneFocus(Key.Up); break;
            case "pane.focus-down": MovePaneFocus(Key.Down); break;
            case "pane.resize-left": AdjustActiveSplit(Key.Left); break;
            case "pane.resize-right": AdjustActiveSplit(Key.Right); break;
            case "pane.resize-up": AdjustActiveSplit(Key.Up); break;
            case "pane.resize-down": AdjustActiveSplit(Key.Down); break;
            case "workspace.next": await CycleSessionAsync(true); break;
            case "workspace.previous": await CycleSessionAsync(false); break;
            case "session.rename": BeginPaneTitleEdit(_layout.SelectedSessionId); break;
            case "workspace.rename": BeginWorkspaceTitleEdit(); break;
            case "session.close": if (Session is {} closing) await CloseSessionAsync(closing.Id); break;
            case "palette.open": CommandClick(this, new RoutedEventArgs()); break;
            case "terminal.search": OpenTerminalFind(); break;
            case "terminal.ai-command": OpenTerminalAiCommand(); break;
            case "folder.open": await OpenWorkspaceFolderAsync(); break;
            case "project.add": AddProjectClick(this, new RoutedEventArgs()); break;
            case "project.previous": await CycleProjectAsync(-1); break;
            case "project.next": await CycleProjectAsync(1); break;
            case "project.filter": ShowProjectFilter(true); break;
            case "sidebar.toggle": ToggleSidebar(); break;
            case "inspector.toggle": InspectorClick(this, new RoutedEventArgs()); break;
            case "terminal.zoom-in": if (Session is { } zoomIn && _terminals.TryGetValue(zoomIn.Id, out var zoomInTerminal)) zoomInTerminal.ZoomIn(); break;
            case "terminal.zoom-out": if (Session is { } zoomOut && _terminals.TryGetValue(zoomOut.Id, out var zoomOutTerminal)) zoomOutTerminal.ZoomOut(); break;
            case "terminal.zoom-reset": if (Session is { } zoomReset && _terminals.TryGetValue(zoomReset.Id, out var zoomResetTerminal)) zoomResetTerminal.ResetZoom(); break;
            // One opacity for the whole window: chrome and terminal move together, which is what makes the
            // result read as a translucent window instead of one see-through rectangle in the middle.
            case "window.opacity-up": await ChangeSurfaceOpacity(10); break;
            case "window.opacity-down": await ChangeSurfaceOpacity(-10); break;
            case "window.opacity-reset": await ChangeSurfaceOpacity(0, reset: true); break;
        }
    }
    private void OpenTerminalFind()
    {
        if (Session is not { } session || !_terminals.TryGetValue(session.Id, out var term))
        {
            Notice(Localization.Strings.T("Notice.NoActiveSession"));
            return;
        }
        this.FindControl<Controls.AiCommandBar>("AiCommandBarControl")?.Close(restoreFocus: false);
        C<Controls.TerminalFindBar>("TerminalFindBarControl").Open(term, FocusActiveTerminal);
    }

    private async Task CycleProjectAsync(int delta)
    {
        var ordered = _catalog.Ordered().ToList();
        if (ordered.Count <= 1) return;
        var currentIndex = ordered.FindIndex(p => p.Id == _layout.SelectedProjectId);
        var nextIndex = currentIndex < 0 ? 0 : (currentIndex + delta + ordered.Count) % ordered.Count;
        await SelectProjectAsync(ordered[nextIndex]);
    }

    private async Task SelectProjectAsync(ProjectProfile target)
    {
        await LoadProjectManifestAsync(target);
        SaveWorkspaceSnapshot();
        _layout.SelectedProjectId = target.Id;
        _collapsedProjectIds.Remove(target.Id);
        RestoreWorkspaceSnapshot(target.Id);
        SaveLayout(); RenderNavigation(); await RenderWorkspaceAsync();
        await RefreshGitStatusAsync();
        FocusActiveTerminal();
    }

    private async Task CycleSessionAsync(bool forward)
    {
        var workspaces = SwitchableWorkspaces().ToArray();
        if (workspaces.Length < 2) return;
        var index = Array.FindIndex(workspaces, w => w.Id == _layout.SelectedWorkspaceId);
        await SelectWorkspaceAsync(workspaces[(index + (forward ? 1 : -1) + workspaces.Length) % workspaces.Length]);
    }
}
