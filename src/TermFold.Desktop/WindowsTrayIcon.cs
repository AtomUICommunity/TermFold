using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Threading;

namespace TermFold.Desktop;

/// <summary>
/// Windows tray icon on top of <c>Shell_NotifyIcon</c> with a native Win32 popup menu.
/// </summary>
/// <remarks>
/// Avalonia 12 renders <c>TrayIcon.Menu</c> with its own controls
/// (<c>Avalonia.Win32.TrayIconImpl.TrayPopupRoot</c> + <c>TrayIconMenuFlyoutPresenter</c>). TermFold
/// deliberately ships without FluentTheme, so those stock presenters have no template: the popup came
/// up with no size, right-clicking the icon looked dead and the only quit entry was unreachable. A
/// Win32 menu needs no app theme and looks native.
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_MENU_CALLBACK = WM_APP + 1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    // Sent (with NOTIFYICON_VERSION 0 too) when the user clicks the balloon itself, not its close button.
    private const int NIN_BALLOONUSERCLICK = 0x0405;
    private const uint WM_NULL = 0x0000;
    private const uint WM_DESTROY = 0x0002;
    private const uint NIF_MESSAGE = 0x1;
    private const uint NIF_ICON = 0x2;
    private const uint NIF_TIP = 0x4;
    private const uint NIM_ADD = 0x0;
    private const uint NIM_DELETE = 0x2;
    private const uint MF_STRING = 0x0;
    private const uint MF_SEPARATOR = 0x800;
    private const uint TPM_RETURNCMD = 0x100;
    private const uint TPM_RIGHTBUTTON = 0x2;
    private const uint TPM_NONOTIFY = 0x80;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x10;
    private const uint LR_DEFAULTSIZE = 0x40;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private static readonly IntPtr IdcArrow = new(32512);

    private readonly Dictionary<uint, Action> _commands = new();
    private readonly Action _show;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _hInstance;
    private readonly IntPtr _menu;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private readonly uint _taskbarCreated;
    private readonly string _toolTip;
    private readonly WndProc _wndProc;
    private readonly string _className;
    private bool _added;
    private bool _disposed;

    /// <summary>The user clicked the last balloon. Raised on the UI thread.</summary>
    public event Action? BalloonClicked;

    internal WindowsTrayIcon(string toolTip, string? iconPath, Action show, IEnumerable<TrayEntry> entries)
    {
        _show = show;
        _toolTip = toolTip;
        _className = "TermFoldTrayWindow-" + Guid.NewGuid().ToString("N")[..12];
        _wndProc = WndProcHook;
        _hInstance = GetModuleHandleW(null);
        var wc = new WNDCLASSEXW
        {
            cbSize = Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = _className
        };
        if (RegisterClassExW(ref wc) == 0) throw new InvalidOperationException("RegisterClassEx failed for the tray window.");
        // A hidden top-level window, not a message-only one: Shell_NotifyIcon callbacks and the
        // broadcast TaskbarCreated message only reach windows that live on the desktop.
        _hwnd = CreateWindowExW(0, _className, "TermFold tray", WS_POPUP, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed for the tray window.");
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");

        _menu = CreatePopupMenu();
        var labels = new List<string>();
        uint id = 1;
        foreach (var entry in entries)
        {
            if (entry.SeparatorBefore) AppendMenuW(_menu, MF_SEPARATOR, UIntPtr.Zero, null);
            if (entry.Label is null) continue;
            AppendMenuW(_menu, MF_STRING, (UIntPtr)id, entry.Label);
            _commands[id] = entry.Action!;
            labels.Add(entry.Label);
            id++;
        }
        Serilog.Log.Information("Tray menu: {Count} entries ({Labels})", labels.Count, string.Join(" | ", labels));
        _icon = LoadImageW(IntPtr.Zero, iconPath is null ? null : Path.GetFullPath(iconPath), IMAGE_ICON, 0, 0,
            LR_LOADFROMFILE | LR_DEFAULTSIZE);
        _ownsIcon = _icon != IntPtr.Zero;
        if (_icon == IntPtr.Zero) _icon = LoadIconW(IntPtr.Zero, IdcArrow);
        AddIcon(toolTip);
    }

    private void AddIcon(string toolTip)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_MENU_CALLBACK,
            hIcon = _icon,
            szTip = toolTip.Length > 127 ? toolTip[..127] : toolTip
        };
        _added = Shell_NotifyIconW(NIM_ADD, ref data);
    }

    /// <summary>Shows a native Windows tray balloon / toast notification.</summary>
    public bool ShowBalloon(string title, string message, bool silent = false)
    {
        if (!_added || _hwnd == IntPtr.Zero) return false;
        const uint NIM_MODIFY = 1;
        const uint NIF_INFO = 0x10;
        const uint NIIF_INFO = 0x1;
        const uint NIIF_USER = 0x4;
        const uint NIIF_NOSOUND = 0x10;
        const uint NIIF_LARGE_ICON = 0x20;
        var flags = _icon != IntPtr.Zero ? (NIIF_USER | NIIF_LARGE_ICON) : NIIF_INFO;
        if (silent) flags |= NIIF_NOSOUND;
        var data = new NOTIFYICONDATAW
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_INFO,
            szInfoTitle = title.Length > 63 ? title[..63] : title,
            szInfo = message.Length > 255 ? message[..255] : message,
            dwInfoFlags = flags,
            hBalloonIcon = _icon
        };
        return Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private IntPtr WndProcHook(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_MENU_CALLBACK)
        {
            // The shell packs the notification code into the low word of lParam.
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                    Dispatcher.UIThread.Post(_show);
                    return IntPtr.Zero;
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    ShowMenu();
                    return IntPtr.Zero;
                case NIN_BALLOONUSERCLICK:
                    Dispatcher.UIThread.Post(() => (BalloonClicked ?? _show)());
                    return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restarted: the shell dropped every icon, so register ours again.
            AddIcon(_toolTip);
            return IntPtr.Zero;
        }
        if (msg == WM_DESTROY) return IntPtr.Zero;
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (!GetCursorPos(out var point)) return;
        // The foreground/background dance is required: without it the menu does not close when the
        // user clicks elsewhere (the classic Shell_NotifyIcon + TrackPopupMenu quirk).
        SetForegroundWindow(_hwnd);
        var command = TrackPopupMenuEx(_menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY,
            point.X, point.Y, _hwnd, IntPtr.Zero);
        PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        if (command != 0 && _commands.TryGetValue((uint)command, out var action))
            Dispatcher.UIThread.Post(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            var data = new NOTIFYICONDATAW { cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _hwnd, uID = 1 };
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }
        if (_menu != IntPtr.Zero) DestroyMenu(_menu);
        if (_ownsIcon && _icon != IntPtr.Zero) DestroyIcon(_icon);
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        UnregisterClassW(_className, _hInstance);
    }

    internal readonly record struct TrayEntry(string? Label, Action? Action, bool SeparatorBefore = false);

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public int cbSize;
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string className, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr hInstance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr newItem, string? text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr instance, string? name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
}
