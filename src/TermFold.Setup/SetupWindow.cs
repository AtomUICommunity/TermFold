using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TermFold.Setup;

[SupportedOSPlatform("windows")]
internal sealed class SetupWindow
{
    private const int LogicalWidth = 540;
    private const int LogicalHeight = 380;

    private const uint WsPopup = 0x80000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsChild = 0x40000000;
    private const uint WsTabStop = 0x00010000;
    private const uint EsAutoHScroll = 0x0080;
    private const uint WsExAppWindow = 0x00040000;

    private const int WmCreate = 0x0001;
    private const int WmDestroy = 0x0002;
    private const int WmPaint = 0x000F;
    private const int WmEraseBkgnd = 0x0014;
    private const int WmTimer = 0x0113;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmCtlColorEdit = 0x0133;
    private const int WmSetFont = 0x0030;
    private const int WmAppProgress = 0x8001;
    private const int WmAppDone = 0x8002;
    private const int WmAppError = 0x8003;

    private const int HtCaption = 2;
    private const int WmNcLButtonDown = 0x00A1;
    private const int SwShow = 5;
    private const int SwHide = 0;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private const uint TimerAnimId = 1;

    private enum PageKind { Welcome, Uninstall, Progress, Done, Error }

    private readonly SetupOptions _options;
    private readonly PayloadReader.EmbeddedPayloadInfo? _payload;

    private PageKind _page;
    private double _progress;
    private string _statusText = "";
    private string _errorText = "";
    private bool _desktopChecked;
    private bool _pathChecked;
    private bool _contextMenuChecked;
    private bool _launchChecked;

    private IntPtr _hwnd;
    private IntPtr _editHwnd;
    private IntPtr _editBgBrush;
    private IntPtr _editFont;
    private IntPtr _gdipToken;
    private IntPtr _logoBitmap;
    private float _dpiScale = 1.0f;

    // Windows 11 (build 22000+) rounds the window itself through DWM with an 8px radius.
    // Windows 10 ignores that attribute, so there the window is clipped with a region instead.
    private static readonly bool DwmRoundsCorners = Environment.OSVersion.Version.Build >= 22000;
    private static float CornerRadius => DwmRoundsCorners ? 8f : 12f;

    // Honors Windows' "Show animations in Windows" setting (SPI_GETCLIENTAREAANIMATION).
    private static readonly bool AnimationsEnabled = !SystemParametersInfoW(0x1042, 0, out var on, 0) || on != 0;
    private double _doneAt = -1;

    private readonly Stopwatch _animWatch = Stopwatch.StartNew();
    private int _hoverId;
    private string _pendingDir;
    private bool _isDark = DetectDarkTheme();

    // Logical hit rects
    private readonly RectF _langRect = new(416, 12, 38, 28);
    private readonly RectF _themeRect = new(460, 12, 32, 28);
    private readonly RectF _closeRect = new(498, 12, 28, 28);
    private readonly RectF _browseRect = new(432, 166, 80, 32);
    private readonly RectF _desktopCheckRect = new(28, 214, 340, 24);
    private readonly RectF _pathCheckRect = new(28, 244, 420, 24);
    private readonly RectF _contextMenuCheckRect = new(28, 274, 450, 24);
    private readonly RectF _cancelBtnRect = new(320, 314, 88, 36);
    private readonly RectF _primaryBtnRect = new(418, 314, 94, 36);
    private readonly RectF _launchCheckRect = new(28, 224, 300, 24);

    private ThemePalette Theme => _isDark ? ThemePalette.Dark : ThemePalette.Light;

    private readonly WndProcDelegate _wndProc;

    public SetupWindow(SetupOptions options, PayloadReader.EmbeddedPayloadInfo? payload)
    {
        _options = options;
        _payload = payload;
        _desktopChecked = options.CreateDesktopIcon;
        _pathChecked = options.AddCliToPath;
        _contextMenuChecked = options.AddContextMenu;
        _launchChecked = !options.IsUninstall;
        _pendingDir = options.InstallDirectory;

        if (options.IsUninstall)
            _page = PageKind.Uninstall;
        else if (payload is null)
        {
            _page = PageKind.Error;
            _errorText = SetupStrings.T("Error.NoPayload");
        }
        else
        {
            _page = PageKind.Welcome;
        }

        _wndProc = WindowProc;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    public int Run()
    {
        SetThreadDpiAwarenessContext(new IntPtr(-4)); // Per-monitor v2
        var startupInput = new GdiplusStartupInput { GdiplusVersion = 1 };
        GdiplusStartup(out _gdipToken, ref startupInput, IntPtr.Zero);
        LoadEmbeddedLogo();

        var hInstance = GetModuleHandleW(null);
        const string className = "TermFoldSetupWindowClass";

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            hCursor = LoadCursorW(IntPtr.Zero, 32512), // IDC_ARROW
            lpszClassName = className
        };
        RegisterClassExW(ref wc);

        var screenW = GetSystemMetrics(0);
        var screenH = GetSystemMetrics(1);

        _hwnd = CreateWindowExW(
            WsExAppWindow,
            className,
            _options.IsUninstall ? SetupStrings.T("App.UninstallTitle") : SetupStrings.T("App.Title"),
            WsPopup | WsVisible | WsClipChildren,
            (screenW - LogicalWidth) / 2,
            (screenH - LogicalHeight) / 2,
            LogicalWidth,
            LogicalHeight,
            IntPtr.Zero,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        var dpi = GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96.0f : 1.0f;
        var scaledW = (int)Math.Round(LogicalWidth * _dpiScale);
        var scaledH = (int)Math.Round(LogicalHeight * _dpiScale);
        SetWindowPos(_hwnd, IntPtr.Zero, (screenW - scaledW) / 2, (screenH - scaledH) / 2, scaledW, scaledH, 0x0004); // SWP_NOZORDER

        int dark = _isDark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        int corner = DwmwcpRound;
        DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        UpdateCorners(scaledW, scaledH);

        CreateEditControl(hInstance);
        UpdateEditVisibility();
        SetTimer(_hwnd, TimerAnimId, 16, IntPtr.Zero);

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (_logoBitmap != IntPtr.Zero) GdipDisposeImage(_logoBitmap);
        if (_gdipToken != IntPtr.Zero) GdiplusShutdown(_gdipToken);
        if (_editBgBrush != IntPtr.Zero) DeleteObject(_editBgBrush);
        if (_editFont != IntPtr.Zero) DeleteObject(_editFont);
        return _page == PageKind.Error ? 1 : 0;
    }

    private void CreateEditControl(IntPtr hInstance)
    {
        _editBgBrush = CreateSolidBrush(Theme.EditBgColorRef);

        _editHwnd = CreateWindowExW(
            0,
            "EDIT",
            _pendingDir,
            WsChild | WsTabStop | EsAutoHScroll,
            0, 0, 0, 0,
            _hwnd,
            IntPtr.Zero,
            hInstance,
            IntPtr.Zero);

        LayoutDirectoryEdit();
    }

    private void RevealDirectoryEnd()
    {
        var end = new IntPtr(GetWindowTextLengthW(_editHwnd));
        SendMessageW(_editHwnd, 0x00B1, end, end); // EM_SETSEL
        SendMessageW(_editHwnd, 0x00B7, IntPtr.Zero, IntPtr.Zero); // EM_SCROLLCARET
    }

    private void LayoutDirectoryEdit()
    {
        if (_editHwnd == IntPtr.Zero) return;
        SetWindowPos(_editHwnd, IntPtr.Zero, (int)Math.Round(36 * _dpiScale), (int)Math.Round(173 * _dpiScale),
            (int)Math.Round(382 * _dpiScale), (int)Math.Round(20 * _dpiScale), 0x0014);
        var font = CreateFontW(-(int)Math.Floor(13 * _dpiScale), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        if (font == IntPtr.Zero) return;
        SendMessageW(_editHwnd, WmSetFont, font, new IntPtr(1));
        // The surrounding rounded field already provides horizontal padding.
        SendMessageW(_editHwnd, 0x00D3, new IntPtr(3), IntPtr.Zero); // EM_SETMARGINS
        if (_editFont != IntPtr.Zero) DeleteObject(_editFont);
        _editFont = font;
        // Keep the existing selection when the window moves between monitors.
        SendMessageW(_editHwnd, 0x00B7, IntPtr.Zero, IntPtr.Zero);
    }

    private void UpdateCorners(int width, int height)
    {
        if (DwmRoundsCorners) return;
        var diameter = (int)Math.Round(CornerRadius * 2 * _dpiScale);
        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, diameter, diameter);
        if (region != IntPtr.Zero && SetWindowRgn(_hwnd, region, true) == 0) DeleteObject(region);
    }

    private void UpdateEditVisibility()
    {
        if (_editHwnd == IntPtr.Zero) return;
        ShowWindow(_editHwnd, _page == PageKind.Welcome ? SwShow : SwHide);
    }

    private void ApplyDpi(int dpi, int left, int top)
    {
        if (dpi == 0) return;
        _dpiScale = dpi / 96f;
        var width = (int)Math.Round(LogicalWidth * _dpiScale);
        var height = (int)Math.Round(LogicalHeight * _dpiScale);
        SetWindowPos(_hwnd, IntPtr.Zero, left, top, width, height, 0x0014);
        UpdateCorners(width, height);
        LayoutDirectoryEdit();
        InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
#if VERIFY_SETUP_DPI
            // Only available in the dedicated single-monitor Sandbox build.
            case 0x8004 when wParam.ToInt64() is 96 or 120 or 144:
                ApplyDpi(wParam.ToInt32(), 40, 40);
                return IntPtr.Zero;
#endif
            case 0x02E0 when lParam != IntPtr.Zero && hwnd == _hwnd: // WM_DPICHANGED
                ApplyDpi((int)(wParam.ToInt64() & 0xffff), Marshal.ReadInt32(lParam), Marshal.ReadInt32(lParam, 4));
                return IntPtr.Zero;
            case WmEraseBkgnd:
                return new IntPtr(1);

            case WmPaint:
                PaintWindow(hwnd);
                return IntPtr.Zero;

            case WmTimer when wParam.ToInt64() == TimerAnimId:
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WmCtlColorEdit:
                SetTextColor(wParam, Theme.EditTextColorRef);
                SetBkColor(wParam, Theme.EditBgColorRef);
                return _editBgBrush;

            case WmMouseMove:
            {
                var pt = ToLogicalPoint(lParam);
                var nextHover = HitTest(pt);
                if (nextHover != _hoverId)
                {
                    _hoverId = nextHover;
                    InvalidateRect(hwnd, IntPtr.Zero, false);
                }
                return IntPtr.Zero;
            }

            case WmLButtonDown:
            {
                var pt = ToLogicalPoint(lParam);
                var hit = HitTest(pt);
                if (hit == 0 && pt.Y < 54)
                {
                    ReleaseCapture();
                    SendMessageW(hwnd, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
                    return IntPtr.Zero;
                }
                return IntPtr.Zero;
            }

            case WmLButtonUp:
            {
                var pt = ToLogicalPoint(lParam);
                HandleClick(HitTest(pt));
                return IntPtr.Zero;
            }

            case WmAppProgress:
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WmAppDone:
                _page = PageKind.Done;
                _doneAt = _animWatch.Elapsed.TotalSeconds;
                UpdateEditVisibility();
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WmAppError:
                _page = PageKind.Error;
                UpdateEditVisibility();
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WmDestroy:
                KillTimer(hwnd, TimerAnimId);
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private int HitTest(PointF pt)
    {
        if (_page != PageKind.Progress && _closeRect.Contains(pt)) return 1;
        if (_langRect.Contains(pt)) return 8;
        if (_themeRect.Contains(pt)) return 9;
        switch (_page)
        {
            case PageKind.Welcome:
                if (_browseRect.Contains(pt)) return 2;
                if (_desktopCheckRect.Contains(pt)) return 3;
                if (_pathCheckRect.Contains(pt)) return 4;
                if (_contextMenuCheckRect.Contains(pt)) return 10;
                if (_cancelBtnRect.Contains(pt)) return 5;
                if (_primaryBtnRect.Contains(pt)) return 6;
                break;
            case PageKind.Uninstall:
                if (_cancelBtnRect.Contains(pt)) return 5;
                if (_primaryBtnRect.Contains(pt)) return 6;
                break;
            case PageKind.Done:
                if (!_options.IsUninstall && _launchCheckRect.Contains(pt)) return 7;
                if (_primaryBtnRect.Contains(pt)) return 6;
                break;
            case PageKind.Error:
                if (_primaryBtnRect.Contains(pt)) return 6;
                break;
        }
        return 0;
    }

    private void HandleClick(int hitId)
    {
        switch (hitId)
        {
            case 1: // Close
            case 5: // Cancel
                DestroyWindow(_hwnd);
                break;
            case 2: // Browse
                BrowseDirectory();
                break;
            case 3:
                _desktopChecked = !_desktopChecked;
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                break;
            case 4:
                _pathChecked = !_pathChecked;
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                break;
            case 10:
                _contextMenuChecked = !_contextMenuChecked;
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                break;
            case 7:
                _launchChecked = !_launchChecked;
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                break;
            case 8: // Language toggle
                SetupStrings.CycleLanguage();
                SetWindowTextW(_hwnd, _options.IsUninstall ? SetupStrings.T("App.UninstallTitle") : SetupStrings.T("App.Title"));
                if (_payload is null && _page == PageKind.Error)
                    _errorText = SetupStrings.T("Error.NoPayload");
                InvalidateRect(_hwnd, IntPtr.Zero, false);
                break;
            case 9: // Theme toggle
                ToggleTheme();
                break;
            case 6: // Primary action
                if (_page == PageKind.Welcome) StartInstall();
                else if (_page == PageKind.Uninstall) StartUninstall();
                else if (_page == PageKind.Done) FinishAndClose();
                else if (_page == PageKind.Error) DestroyWindow(_hwnd);
                break;
        }
    }

    private void BrowseDirectory()
    {
        var bi = new BROWSEINFOW
        {
            hwndOwner = _hwnd,
            lpszTitle = SetupStrings.T("Welcome.DirLabel"),
            ulFlags = 0x0041 // BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE
        };
        var pidl = SHBrowseForFolderW(ref bi);
        if (pidl != IntPtr.Zero)
        {
            try
            {
                var buf = new char[260];
                if (SHGetPathFromIDListW(pidl, buf))
                {
                    var len = Array.IndexOf(buf, '\0');
                    var selected = new string(buf, 0, len >= 0 ? len : buf.Length);
                    if (!string.IsNullOrWhiteSpace(selected))
                    {
                        _pendingDir = selected;
                        SetWindowTextW(_editHwnd, selected);
                        RevealDirectoryEnd();
                    }
                }
            }
            finally
            {
                CoTaskMemFree(pidl);
            }
        }
    }

    private string ReadEditDirectory()
    {
        var len = GetWindowTextLengthW(_editHwnd);
        if (len <= 0) return _pendingDir;
        var buf = new char[len + 1];
        GetWindowTextW(_editHwnd, buf, buf.Length);
        var text = new string(buf, 0, len).Trim();
        return string.IsNullOrWhiteSpace(text) ? _pendingDir : text;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint flags);

    private bool CheckRunningProcesses(string directory)
    {
        const uint retryCancelWarning = 0x05 | 0x30 | 0x100;
        const int retry = 4;
        try
        {
            while (WindowsIntegration.IsInUse(directory))
            {
                if (MessageBoxW(_hwnd, SetupStrings.T("Error.InUse"), "TermFold", retryCancelWarning) != retry)
                    return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            MessageBoxW(_hwnd, ex.Message, "TermFold", 0x10);
            return false;
        }
    }

    private void StartInstall()
    {
        if (_payload is null) return;
        _pendingDir = ReadEditDirectory();
        if (!CheckRunningProcesses(_pendingDir)) return;
        _page = PageKind.Progress;
        _progress = 0.04;
        _statusText = SetupStrings.T("Step.Preparing");
        UpdateEditVisibility();

        var runOpts = _options with
        {
            InstallDirectory = _pendingDir,
            CreateDesktopIcon = _desktopChecked,
            AddCliToPath = _pathChecked,
            AddContextMenu = _contextMenuChecked
        };

        var progress = new Progress<(string Message, double Progress)>(p =>
        {
            _statusText = p.Message;
            _progress = p.Progress;
            PostMessageW(_hwnd, WmAppProgress, IntPtr.Zero, IntPtr.Zero);
        });

        _ = Task.Run(async () =>
        {
            try
            {
                await SetupEngine.RunInstallAsync(Environment.ProcessPath!, _payload, runOpts, progress);
                PostMessageW(_hwnd, WmAppDone, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                _errorText = ex.Message;
                PostMessageW(_hwnd, WmAppError, IntPtr.Zero, IntPtr.Zero);
            }
        });
    }

    public bool UninstallCompleted { get; private set; }

    private void StartUninstall()
    {
        var installDir = Path.GetDirectoryName(Environment.ProcessPath!) ?? _options.InstallDirectory;
        if (!CheckRunningProcesses(installDir)) return;
        _page = PageKind.Progress;
        _progress = 0.05;
        _statusText = SetupStrings.T("Step.Stopping");
        UpdateEditVisibility();

        var progress = new Progress<(string Message, double Progress)>(p =>
        {
            _statusText = p.Message;
            _progress = p.Progress;
            PostMessageW(_hwnd, WmAppProgress, IntPtr.Zero, IntPtr.Zero);
        });

        _ = Task.Run(async () =>
        {
            try
            {
                await SetupEngine.RunUninstallAsync(installDir, progress);
                UninstallCompleted = true;
                PostMessageW(_hwnd, WmAppDone, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                _errorText = ex.Message;
                PostMessageW(_hwnd, WmAppError, IntPtr.Zero, IntPtr.Zero);
            }
        });
    }

    private void FinishAndClose()
    {
        if (!_options.IsUninstall && _launchChecked)
        {
            var exe = Path.Combine(_pendingDir, "TermFold.exe");
            if (File.Exists(exe))
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = _pendingDir, UseShellExecute = true });
        }
        DestroyWindow(_hwnd);
    }

    private void PaintWindow(IntPtr hwnd)
    {
        var hdc = BeginPaint(hwnd, out var ps);
        var w = (int)Math.Round(LogicalWidth * _dpiScale);
        var h = (int)Math.Round(LogicalHeight * _dpiScale);

        var memDc = CreateCompatibleDC(hdc);
        var memBmp = CreateCompatibleBitmap(hdc, w, h);
        var oldBmp = SelectObject(memDc, memBmp);

        GdipCreateFromHDC(memDc, out var g);
        GdipSetSmoothingMode(g, 4); // AntiAlias
        GdipSetTextRenderingHint(g, 5); // ClearTypeGridFit
        GdipScaleWorldTransform(g, _dpiScale, _dpiScale, 0);

        var theme = Theme;

        // Background + subtle border
        FillSolidRect(g, theme.WindowBg, 0, 0, LogicalWidth, LogicalHeight);
        DrawRoundRectOutline(g, theme.WindowBorder, 0.5f, 0.5f, LogicalWidth - 1, LogicalHeight - 1, CornerRadius, 1f);

        // Top bar title + language/theme toggles + close button
        var ver = _payload is { Version.Length: > 0 } ? $" · v{_payload.Version}" : "";
        var barTitle = (_options.IsUninstall ? SetupStrings.T("App.UninstallTitle") : SetupStrings.T("App.Title")) + ver;
        DrawString(g, barTitle, 11.5f, false, theme.TextMuted, 28, 16, 380, 22);

        FillRoundRect(g, _hoverId == 8 ? theme.ControlHoverBg : theme.ControlBg, _langRect.X, _langRect.Y, _langRect.W, _langRect.H, 6);
        DrawStringCentered(g, SetupStrings.LanguageBadge, 10.5f, true, _hoverId == 8 ? theme.TextPrimary : theme.TextBody, _langRect.X, _langRect.Y, _langRect.W, _langRect.H);

        if (_hoverId == 9)
            FillRoundRect(g, theme.ControlBg, _themeRect.X, _themeRect.Y, _themeRect.W, _themeRect.H, 6);
        DrawThemeIcon(g, _themeRect, _isDark, _hoverId == 9 ? theme.TextPrimary : theme.TextMuted);

        if (_page != PageKind.Progress)
        {
            if (_hoverId == 1)
                FillRoundRect(g, theme.ControlBg, _closeRect.X, _closeRect.Y, _closeRect.W, _closeRect.H, 6);
            DrawString(g, "✕", 12f, false, _hoverId == 1 ? theme.TextPrimary : theme.TextMuted, _closeRect.X + 8, _closeRect.Y + 5, 20, 20);
        }

        // Animated logo header
        var elapsed = _animWatch.Elapsed.TotalSeconds;
        var intro = Math.Min(1.0, elapsed / 0.45);
        var ease = 1.0 - Math.Pow(1.0 - intro, 3.0);
        var pulse = 0.5 + 0.5 * Math.Sin(elapsed * 2.4);
        var glowAlpha = (uint)(Math.Round((0x28 + pulse * 0x40) * ease)) << 24;
        FillRoundRect(g, glowAlpha | (theme.Accent & 0x00FFFFFF), 28, 52, 60, 60, 15);

        var scale = (float)(0.78 + 0.22 * ease);
        var boxSize = 52f * scale;
        var boxX = 28 + (60 - boxSize) / 2f;
        var boxY = 52 + (60 - boxSize) / 2f;
        FillRoundRect(g, theme.SurfaceBg, boxX, boxY, boxSize, boxSize, 12 * scale);
        DrawRoundRectOutline(g, theme.Accent, boxX, boxY, boxSize, boxSize, 12 * scale, 1.3f);

        if (_logoBitmap != IntPtr.Zero)
        {
            var iconSize = 34f * scale;
            GdipDrawImageRectI(
                g,
                _logoBitmap,
                (int)Math.Round(28 + (60 - iconSize) / 2f),
                (int)Math.Round(52 + (60 - iconSize) / 2f),
                (int)Math.Round(iconSize),
                (int)Math.Round(iconSize));
        }

        DrawString(g, "TermFold", 21f, true, theme.TextPrimary, 104, 58, 300, 30);
        DrawString(g, SetupStrings.T("App.Subtitle"), 12.5f, false, theme.TextMuted, 104, 88, 380, 22);

        switch (_page)
        {
            case PageKind.Welcome:
                DrawString(g, SetupStrings.T("Welcome.DirLabel"), 12f, false, theme.TextMuted, 28, 142, 300, 20);
                FillRoundRect(g, theme.SurfaceBg, 28, 166, 396, 32, 7);
                DrawRoundRectOutline(g, theme.SurfaceBorder, 28, 166, 396, 32, 7, 1f);
                DrawButton(g, _browseRect, SetupStrings.T("Welcome.Browse"), theme.ControlBg, theme.ControlHoverBg, theme.TextBody, _hoverId == 2);
                DrawCheckbox(g, _desktopCheckRect, _desktopChecked, SetupStrings.T("Welcome.DesktopIcon"), _hoverId == 3);
                DrawCheckbox(g, _pathCheckRect, _pathChecked, SetupStrings.T("Welcome.AddPath"), _hoverId == 4);
                DrawCheckbox(g, _contextMenuCheckRect, _contextMenuChecked, SetupStrings.T("Welcome.ContextMenu"), _hoverId == 10);
                DrawButton(g, _cancelBtnRect, SetupStrings.T("Welcome.Cancel"), theme.ControlBg, theme.ControlHoverBg, theme.TextBody, _hoverId == 5);
                DrawButton(g, _primaryBtnRect, SetupStrings.T("Welcome.Install"), theme.PrimaryBtn, theme.PrimaryBtnHover, 0xFFFFFFFF, _hoverId == 6);
                break;

            case PageKind.Uninstall:
                DrawString(g, SetupStrings.T("Uninstall.Prompt"), 14.5f, true, theme.TextPrimary, 28, 150, 480, 26);
                DrawString(g, SetupStrings.T("Uninstall.Note"), 12.5f, false, theme.TextMuted, 28, 184, 480, 44);
                DrawButton(g, _cancelBtnRect, SetupStrings.T("Welcome.Cancel"), theme.ControlBg, theme.ControlHoverBg, theme.TextBody, _hoverId == 5);
                DrawButton(g, _primaryBtnRect, SetupStrings.T("Uninstall.Confirm"), theme.DangerBtn, theme.DangerBtnHover, 0xFFFFFFFF, _hoverId == 6);
                break;

            case PageKind.Progress:
                DrawString(g, _statusText, 13f, false, theme.TextBody, 28, 186, 484, 24);
                FillRoundRect(g, theme.ControlBg, 28, 222, 484, 10, 5);
                var fillW = Math.Max(10f, (float)(484 * Math.Clamp(_progress, 0, 1)));
                FillRoundRect(g, theme.Accent, 28, 222, fillW, 10, 5);
                if (AnimationsEnabled && _progress < 1)
                {
                    // A soft highlight sweeps across the filled part, so a pause in progress never looks like a hang.
                    const float band = 70f;
                    var phase = (float)(elapsed % 1.6 / 1.6);
                    var bandX = 28 - band + (fillW + band) * phase;
                    var x0 = Math.Max(28f, bandX);
                    var x1 = Math.Min(28 + fillW, bandX + band);
                    if (x1 - x0 > 1)
                        FillRoundRect(g, 0x38FFFFFF, x0, 222, x1 - x0, 10, 5);
                }
                break;

            case PageKind.Done:
                var doneMsg = _options.IsUninstall ? SetupStrings.T("Step.Uninstalled") : SetupStrings.T("Step.Done");
                DrawSuccessBadge(g, 28, 170, theme.SuccessText, AnimationsEnabled && _doneAt >= 0 ? elapsed - _doneAt : 10);
                DrawString(g, doneMsg, 15.5f, true, theme.SuccessText, 62, 168, 446, 28);
                if (!_options.IsUninstall)
                    DrawCheckbox(g, _launchCheckRect, _launchChecked, SetupStrings.T("Done.Launch"), _hoverId == 7);
                DrawButton(g, _primaryBtnRect, SetupStrings.T("Done.Finish"), theme.SuccessBtn, theme.SuccessBtnHover, 0xFFFFFFFF, _hoverId == 6);
                break;

            case PageKind.Error:
                DrawString(g, SetupStrings.T("Error.Title"), 15f, true, theme.ErrorText, 28, 154, 480, 26);
                DrawString(g, _errorText, 12.5f, false, theme.ErrorText, 28, 188, 480, 90);
                DrawButton(g, _primaryBtnRect, SetupStrings.T("Error.Close"), theme.ControlBg, theme.ControlHoverBg, theme.TextBody, _hoverId == 6);
                break;
        }

        GdipDeleteGraphics(g);
        BitBlt(hdc, 0, 0, w, h, memDc, 0, 0, 0x00CC0020); // SRCCOPY

        SelectObject(memDc, oldBmp);
        DeleteObject(memBmp);
        DeleteDC(memDc);
        EndPaint(hwnd, ref ps);
    }

    private void DrawButton(IntPtr g, RectF r, string text, uint bg, uint hoverBg, uint fg, bool hovered)
    {
        FillRoundRect(g, hovered ? hoverBg : bg, r.X, r.Y, r.W, r.H, 8);
        DrawStringCentered(g, text, 12.5f, true, fg, r.X, r.Y, r.W, r.H);
    }

    private void DrawCheckbox(IntPtr g, RectF r, bool isChecked, string label, bool hovered)
    {
        var theme = Theme;
        var bx = r.X;
        var by = r.Y + 3;
        FillRoundRect(g, isChecked ? theme.PrimaryBtn : theme.SurfaceBg, bx, by, 18, 18, 5);
        DrawRoundRectOutline(g, isChecked ? theme.PrimaryBtnHover : (hovered ? theme.TextMuted : theme.SurfaceBorder), bx, by, 18, 18, 5, 1.2f);
        if (isChecked)
            DrawCheckmark(g, bx, by, 0xFFFFFFFF);
        DrawString(g, label, 12.5f, false, theme.TextBody, bx + 26, r.Y + 2, r.W - 28, 22);
    }

    private static void DrawCheckmark(IntPtr g, float bx, float by, uint argb)
    {
        GdipCreatePath(0, out var path);
        GdipAddPathLine(path, bx + 4.5f, by + 9.4f, bx + 7.6f, by + 12.5f);
        GdipAddPathLine(path, bx + 7.6f, by + 12.5f, bx + 13.6f, by + 5.8f);
        GdipCreatePen1(argb, 2.0f, 0, out var pen);
        GdipSetPenStartCap(pen, 2); // LineCapRound
        GdipSetPenEndCap(pen, 2);   // LineCapRound
        GdipSetPenLineJoin(pen, 2); // LineJoinRound
        GdipDrawPath(g, pen, path);
        GdipDeletePen(pen);
        GdipDeletePath(path);
    }

    /// <summary>A success circle whose check mark draws itself over about 0.4s after <paramref name="t" /> starts at 0.</summary>
    private static void DrawSuccessBadge(IntPtr g, float x, float y, uint argb, double t)
    {
        var ring = (float)Math.Clamp(t / 0.18, 0, 1);
        var size = 24f * (0.6f + 0.4f * (1 - (1 - ring) * (1 - ring)));
        var off = (24f - size) / 2f;
        FillRoundRect(g, (uint)(0x30 * ring) << 24 | (argb & 0x00FFFFFF), x + off, y + off, size, size, size / 2f);
        var draw = Math.Clamp((t - 0.12) / 0.3, 0, 1);
        if (draw <= 0) return;
        draw = 1 - Math.Pow(1 - draw, 3);
        // The tick is two strokes, 1:2 in length; draw them in order along their combined length.
        float ax = x + 7f, ay = y + 12.5f, bx = x + 10.5f, by = y + 16f, cx = x + 17.5f, cy = y + 8.5f;
        GdipCreatePen1(argb, 2.2f, 0, out var pen);
        GdipSetPenStartCap(pen, 2);
        GdipSetPenEndCap(pen, 2);
        var first = Math.Min(1, draw * 3);
        GdipDrawLine(g, pen, ax, ay, ax + (bx - ax) * (float)first, ay + (by - ay) * (float)first);
        var second = Math.Clamp((draw * 3 - 1) / 2, 0, 1);
        if (second > 0)
            GdipDrawLine(g, pen, bx, by, bx + (cx - bx) * (float)second, by + (cy - by) * (float)second);
        GdipDeletePen(pen);
    }

    private static void DrawThemeIcon(IntPtr g, RectF r, bool isDark, uint argb)
    {
        var cx = r.X + r.W / 2f;
        var cy = r.Y + r.H / 2f;
        GdipCreatePen1(argb, 1.5f, 0, out var pen);
        GdipSetPenStartCap(pen, 2);
        GdipSetPenEndCap(pen, 2);
        if (isDark)
        {
            // Sun icon (click to switch to light)
            GdipDrawEllipse(g, pen, cx - 3.5f, cy - 3.5f, 7f, 7f);
            for (var i = 0; i < 8; i++)
            {
                var angle = i * MathF.PI / 4f;
                var cos = MathF.Cos(angle);
                var sin = MathF.Sin(angle);
                GdipDrawLine(g, pen, cx + cos * 5.5f, cy + sin * 5.5f, cx + cos * 7.2f, cy + sin * 7.2f);
            }
        }
        else
        {
            // Crescent moon icon (click to switch to dark)
            GdipCreatePath(0, out var path);
            GdipAddPathArc(path, cx - 6f, cy - 6f, 12f, 12f, 40f, 250f);
            GdipAddPathArc(path, cx - 2.2f, cy - 6.8f, 9.5f, 9.5f, 260f, -195f);
            GdipClosePathFigure(path);
            GdipDrawPath(g, pen, path);
            GdipDeletePath(path);
        }
        GdipDeletePen(pen);
    }

    private void ToggleTheme()
    {
        _isDark = !_isDark;
        int dark = _isDark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        if (_editBgBrush != IntPtr.Zero) DeleteObject(_editBgBrush);
        _editBgBrush = CreateSolidBrush(Theme.EditBgColorRef);
        if (_editHwnd != IntPtr.Zero) InvalidateRect(_editHwnd, IntPtr.Zero, true);
        InvalidateRect(_hwnd, IntPtr.Zero, false);
    }

    private static bool DetectDarkTheme()
    {
        try
        {
            var val = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                0);
            return val is not int light || light == 0;
        }
        catch
        {
            return true;
        }
    }

    private readonly record struct ThemePalette(
        uint WindowBg,
        uint WindowBorder,
        uint SurfaceBg,
        uint SurfaceBorder,
        uint ControlBg,
        uint ControlHoverBg,
        uint TextPrimary,
        uint TextBody,
        uint TextMuted,
        uint EditBgColorRef,
        uint EditTextColorRef,
        uint Accent,
        uint PrimaryBtn,
        uint PrimaryBtnHover,
        uint SuccessText,
        uint SuccessBtn,
        uint SuccessBtnHover,
        uint DangerBtn,
        uint DangerBtnHover,
        uint ErrorText)
    {
        public static readonly ThemePalette Dark = new(
            WindowBg: 0xFF0D1117,
            WindowBorder: 0xFF2B3442,
            SurfaceBg: 0xFF161B22,
            SurfaceBorder: 0xFF30363D,
            ControlBg: 0xFF21262D,
            ControlHoverBg: 0xFF2D333B,
            TextPrimary: 0xFFF0F6FC,
            TextBody: 0xFFC9D1D9,
            TextMuted: 0xFF8B949E,
            EditBgColorRef: 0x00221B16,
            EditTextColorRef: 0x00FCF6F0,
            Accent: 0xFF38BDF8,
            PrimaryBtn: 0xFF1F6FEB,
            PrimaryBtnHover: 0xFF388BFD,
            SuccessText: 0xFF3FB950,
            SuccessBtn: 0xFF238636,
            SuccessBtnHover: 0xFF2EA043,
            DangerBtn: 0xFFDA3633,
            DangerBtnHover: 0xFFF85149,
            ErrorText: 0xFFF85149);

        public static readonly ThemePalette Light = new(
            WindowBg: 0xFFF6F8FA,
            WindowBorder: 0xFFD0D7DE,
            SurfaceBg: 0xFFFFFFFF,
            SurfaceBorder: 0xFFD0D7DE,
            ControlBg: 0xFFEAEEF2,
            ControlHoverBg: 0xFFD8DEE4,
            TextPrimary: 0xFF1F2328,
            TextBody: 0xFF24292F,
            TextMuted: 0xFF656D76,
            EditBgColorRef: 0x00FFFFFF,
            EditTextColorRef: 0x0028231F,
            Accent: 0xFF0969DA,
            PrimaryBtn: 0xFF0969DA,
            PrimaryBtnHover: 0xFF0550AE,
            SuccessText: 0xFF1A7F37,
            SuccessBtn: 0xFF1F883D,
            SuccessBtnHover: 0xFF1A7F37,
            DangerBtn: 0xFFCF222E,
            DangerBtnHover: 0xFFA40E26,
            ErrorText: 0xFFCF222E);
    }

    private PointF ToLogicalPoint(IntPtr lParam)
    {
        var raw = lParam.ToInt64();
        var x = (short)(raw & 0xFFFF);
        var y = (short)((raw >> 16) & 0xFFFF);
        return new PointF(x / _dpiScale, y / _dpiScale);
    }

    private void LoadEmbeddedLogo()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.png");
        if (stream is null) return;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var bytes = ms.ToArray();
        var istream = SHCreateMemStream(bytes, (uint)bytes.Length);
        if (istream == IntPtr.Zero) return;
        try
        {
            GdipCreateBitmapFromStream(istream, out _logoBitmap);
        }
        finally
        {
            Marshal.Release(istream);
        }
    }

    private static void FillSolidRect(IntPtr g, uint argb, float x, float y, float w, float h)
    {
        GdipCreateSolidFill(argb, out var brush);
        GdipFillRectangle(g, brush, x, y, w, h);
        GdipDeleteBrush(brush);
    }

    private static void FillRoundRect(IntPtr g, uint argb, float x, float y, float w, float h, float r)
    {
        GdipCreatePath(0, out var path);
        AddRoundRectToPath(path, x, y, w, h, r);
        GdipCreateSolidFill(argb, out var brush);
        GdipFillPath(g, brush, path);
        GdipDeleteBrush(brush);
        GdipDeletePath(path);
    }

    private static void DrawRoundRectOutline(IntPtr g, uint argb, float x, float y, float w, float h, float r, float width)
    {
        GdipCreatePath(0, out var path);
        AddRoundRectToPath(path, x, y, w, h, r);
        GdipCreatePen1(argb, width, 0, out var pen);
        GdipDrawPath(g, pen, path);
        GdipDeletePen(pen);
        GdipDeletePath(path);
    }

    private static void AddRoundRectToPath(IntPtr path, float x, float y, float w, float h, float r)
    {
        var d = r * 2;
        GdipAddPathArc(path, x, y, d, d, 180, 90);
        GdipAddPathArc(path, x + w - d, y, d, d, 270, 90);
        GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90);
        GdipAddPathArc(path, x, y + h - d, d, d, 90, 90);
        GdipClosePathFigure(path);
    }

    private static void DrawString(IntPtr g, string text, float size, bool bold, uint argb, float x, float y, float w, float h)
    {
        GdipCreateFontFamilyFromName("Segoe UI", IntPtr.Zero, out var family);
        GdipCreateFont(family, size, bold ? 1 : 0, 3, out var font); // UnitPixel = 2, UnitPoint = 3 -> use UnitPixel=2? Wait: 12pt at 96dpi; UnitPoint(3) or UnitPixel(2)
        GdipCreateStringFormat(0, 0, out var fmt);
        GdipCreateSolidFill(argb, out var brush);
        var rect = new RectF(x, y, w, h);
        GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
        GdipDeleteBrush(brush);
        GdipDeleteStringFormat(fmt);
        GdipDeleteFont(font);
        GdipDeleteFontFamily(family);
    }

    private static void DrawStringCentered(IntPtr g, string text, float size, bool bold, uint argb, float x, float y, float w, float h)
    {
        GdipCreateFontFamilyFromName("Segoe UI", IntPtr.Zero, out var family);
        GdipCreateFont(family, size, bold ? 1 : 0, 3, out var font);
        GdipCreateStringFormat(0, 0, out var fmt);
        GdipSetStringFormatAlign(fmt, 1); // Center
        GdipSetStringFormatLineAlign(fmt, 1); // Center
        GdipCreateSolidFill(argb, out var brush);
        var rect = new RectF(x, y, w, h);
        GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
        GdipDeleteBrush(brush);
        GdipDeleteStringFormat(fmt);
        GdipDeleteFont(font);
        GdipDeleteFontFamily(family);
    }

    private readonly record struct PointF(float X, float Y);
    private readonly record struct RectF(float X, float Y, float W, float H)
    {
        public bool Contains(PointF p) => p.X >= X && p.X <= X + W && p.Y >= Y && p.Y <= Y + H;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public int rcLeft, rcTop, rcRight, rcBottom;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BROWSEINFOW
    {
        public IntPtr hwndOwner;
        public IntPtr pidlRoot;
        public IntPtr pszDisplayName;
        public string lpszTitle;
        public uint ulFlags;
        public IntPtr lpfn;
        public IntPtr lParam;
        public int iImage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public bool SuppressBackgroundThread;
        public bool SuppressExternalCodecs;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr hInstance, int lpCursorName);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);
    [DllImport("user32.dll")] private static extern nuint SetTimer(IntPtr hWnd, nuint nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport("user32.dll")] private static extern bool KillTimer(IntPtr hWnd, nuint uIDEvent);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr hWnd, string lpString);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight, uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision, uint iQuality, uint iPitchAndFamily, string pszFaceName);

    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);

    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream(byte[] pInit, uint cbInit);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHBrowseForFolderW(ref BROWSEINFOW lpbi);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListW(IntPtr pidl, [Out] char[] pszPath);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out IntPtr token, ref GdiplusStartupInput input, IntPtr output);
    [DllImport("gdiplus.dll")] private static extern void GdiplusShutdown(IntPtr token);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateFromHDC(IntPtr hdc, out IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipSetSmoothingMode(IntPtr graphics, int smoothingMode);
    [DllImport("gdiplus.dll")] private static extern int GdipSetTextRenderingHint(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll")] private static extern int GdipScaleWorldTransform(IntPtr graphics, float sx, float sy, int order);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateBitmapFromStream(IntPtr stream, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr image);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawImageRectI(IntPtr graphics, IntPtr image, int x, int y, int width, int height);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateSolidFill(uint color, out IntPtr brush);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteBrush(IntPtr brush);
    [DllImport("gdiplus.dll")] private static extern int GdipFillRectangle(IntPtr graphics, IntPtr brush, float x, float y, float width, float height);
    [DllImport("gdiplus.dll")] private static extern int GdipCreatePath(int brushMode, out IntPtr path);
    [DllImport("gdiplus.dll")] private static extern int GdipDeletePath(IntPtr path);
    [DllImport("gdiplus.dll")] private static extern int GdipAddPathArc(IntPtr path, float x, float y, float width, float height, float startAngle, float sweepAngle);
    [DllImport("gdiplus.dll")] private static extern int GdipAddPathLine(IntPtr path, float x1, float y1, float x2, float y2);
    [DllImport("gdiplus.dll")] private static extern int GdipClosePathFigure(IntPtr path);
    [DllImport("gdiplus.dll")] private static extern int GdipFillPath(IntPtr graphics, IntPtr brush, IntPtr path);
    [DllImport("gdiplus.dll")] private static extern int GdipCreatePen1(uint color, float width, int unit, out IntPtr pen);
    [DllImport("gdiplus.dll")] private static extern int GdipDeletePen(IntPtr pen);
    [DllImport("gdiplus.dll")] private static extern int GdipSetPenStartCap(IntPtr pen, int startCap);
    [DllImport("gdiplus.dll")] private static extern int GdipSetPenEndCap(IntPtr pen, int endCap);
    [DllImport("gdiplus.dll")] private static extern int GdipSetPenLineJoin(IntPtr pen, int lineJoin);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawPath(IntPtr graphics, IntPtr pen, IntPtr path);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawLine(IntPtr graphics, IntPtr pen, float x1, float y1, float x2, float y2);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawEllipse(IntPtr graphics, IntPtr pen, float x, float y, float width, float height);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipCreateFontFamilyFromName(string name, IntPtr fontCollection, out IntPtr fontFamily);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteFontFamily(IntPtr fontFamily);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateFont(IntPtr fontFamily, float emSize, int style, int unit, out IntPtr font);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteFont(IntPtr font);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateStringFormat(int formatAttributes, int language, out IntPtr format);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteStringFormat(IntPtr format);
    [DllImport("gdiplus.dll")] private static extern int GdipSetStringFormatAlign(IntPtr format, int align);
    [DllImport("gdiplus.dll")] private static extern int GdipSetStringFormatLineAlign(IntPtr format, int align);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipDrawString(IntPtr graphics, string str, int length, IntPtr font, ref RectF layoutRect, IntPtr stringFormat, IntPtr brush);
}
