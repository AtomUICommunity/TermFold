using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace TermFold.Desktop.Interop;

/// <summary>
/// Registers a single system-wide Win32 hotkey on the main window so TermFold can be summoned
/// or hidden from anywhere (Quake-style toggle).
/// </summary>
internal sealed class WindowsGlobalHotkey : IDisposable
{
    private const int HotkeyId = 0x5446; // 'TF'
    private const uint WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private readonly Window _window;
    private readonly Action _onPressed;
    private IntPtr _hwnd;
    private bool _registered;
    private bool _hookAttached;

    public static readonly (string Id, string LabelKey, uint Modifiers, uint Vk)[] Presets =
    [
        ("", "Settings.HotkeyOff", 0, 0),
        ("Alt+Oem3", "", ModAlt, 0xC0),                // Alt + ~
        ("Ctrl+Alt+Space", "", ModControl | ModAlt, 0x20),
        ("Ctrl+Shift+Space", "", ModControl | ModShift, 0x20),
    ];

    public WindowsGlobalHotkey(Window window, Action onPressed)
    {
        _window = window;
        _onPressed = onPressed;
    }

    public static string DisplayLabel(string id) => id switch
    {
        "Alt+Oem3" => "Alt + ~",
        "Ctrl+Alt+Space" => "Ctrl + Alt + Space",
        "Ctrl+Shift+Space" => "Ctrl + Shift + Space",
        _ => Localization.Strings.T("Settings.HotkeyOff")
    };

    public bool Apply(string? presetId)
    {
        if (!OperatingSystem.IsWindows()) return true;

        var handle = _window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return true;

        if (!_hookAttached)
        {
            Win32Properties.AddWndProcHookCallback(_window, WndProc);
            _hookAttached = true;
        }

        Unregister();
        _hwnd = handle;

        if (string.IsNullOrWhiteSpace(presetId)) return true;
        var preset = Presets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(preset.Id)) return true;

        _registered = RegisterHotKey(_hwnd, HotkeyId, preset.Modifiers | ModNoRepeat, preset.Vk);
        return _registered;
    }

    public void Unregister()
    {
        if (!OperatingSystem.IsWindows() || !_registered || _hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, HotkeyId);
        _registered = false;
    }

    public void Dispose()
    {
        Unregister();
        if (_hookAttached)
        {
            Win32Properties.RemoveWndProcHookCallback(_window, WndProc);
            _hookAttached = false;
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _onPressed();
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
