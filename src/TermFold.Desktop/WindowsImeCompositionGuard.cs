using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia.Controls;

namespace TermFold.Desktop;

/// <summary>
/// Prevents duplicate character delivery on Windows when an IME (such as Rime / Weasel) commits
/// a composition string during a modifier key-up (e.g. Shift to switch to ASCII mode).
/// </summary>
/// <remarks>
/// Avalonia's Win32 WindowImpl handles WM_IME_COMPOSITION (GCS_RESULTSTR) and raises TextInput,
/// then still lets the message fall through to DefWindowProc, which synthesizes fallback WM_CHAR
/// messages. Avalonia relies on an internal _ignoreWmChar flag cleared on WM_KEYUP, so when an IME
/// commits during Shift key-up, WM_KEYUP resets _ignoreWmChar before the queued fallback WM_CHARs
/// are drained—delivering the committed text a second time (AvaloniaUI/Avalonia#20036).
/// </remarks>
internal static class WindowsImeCompositionGuard
{
    private const uint WmKeyDown = 0x0100;
    private const uint WmChar = 0x0102;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmImeComposition = 0x010F;
    private const long GcsResultStr = 0x0800;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkProcessKey = 0xE5;

    [SupportedOSPlatform("windows")]
    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hImc);

    [SupportedOSPlatform("windows")]
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern int ImmGetCompositionStringW(IntPtr hImc, uint dwIndex, byte[]? lpBuf, int dwBufLen);

    /// <summary>
    /// Attaches a Win32 WndProc hook to <paramref name="topLevel"/> that swallows duplicate
    /// DefWindowProc-synthesized WM_CHAR messages immediately following WM_IME_COMPOSITION(GCS_RESULTSTR).
    /// </summary>
    public static void Attach(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindows())
            return;

        AttachWindows(topLevel);
    }

    [SupportedOSPlatform("windows")]
    private static void AttachWindows(TopLevel topLevel)
    {
        var filter = new DuplicateCharFilter();
        Win32Properties.AddWndProcHookCallback(topLevel, (IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            switch (msg)
            {
                case WmImeComposition when (lParam.ToInt64() & GcsResultStr) != 0:
                {
                    var committed = ReadCompositionResult(hWnd);
                    if (!string.IsNullOrEmpty(committed))
                        filter.RecordCommitted(committed, Stopwatch.GetTimestamp());
                    break;
                }
                case WmChar:
                {
                    var ch = (char)(wParam.ToInt64() & 0xFFFF);
                    if (filter.ShouldSwallowChar(ch, Stopwatch.GetTimestamp()))
                    {
                        handled = true;
                        return IntPtr.Zero;
                    }
                    break;
                }
                case WmKeyDown or WmSysKeyDown:
                {
                    var vk = (int)(wParam.ToInt64() & 0xFFFF);
                    filter.OnKeyDown(vk);
                    break;
                }
            }

            return IntPtr.Zero;
        });
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadCompositionResult(IntPtr hWnd)
    {
        var hImc = ImmGetContext(hWnd);
        if (hImc == IntPtr.Zero)
            return null;

        try
        {
            var byteLen = ImmGetCompositionStringW(hImc, (uint)GcsResultStr, null, 0);
            if (byteLen <= 0)
                return null;

            var buffer = new byte[byteLen];
            var copied = ImmGetCompositionStringW(hImc, (uint)GcsResultStr, buffer, byteLen);
            if (copied <= 0)
                return null;

            return Encoding.Unicode.GetString(buffer, 0, Math.Min(copied, byteLen));
        }
        finally
        {
            ImmReleaseContext(hWnd, hImc);
        }
    }

    private static bool IsModifierVk(int vk) => vk is VkShift or VkControl or VkMenu
        or VkLWin or VkRWin
        or VkLShift or VkRShift or VkLControl or VkRControl or VkLMenu or VkRMenu;

    internal sealed class DuplicateCharFilter
    {
        private static readonly long MaxAgeTicks = Stopwatch.Frequency / 5; // 200ms

        private string _pendingText = "";
        private int _pendingIndex;
        private long _timestamp;

        public void RecordCommitted(string text, long timestamp)
        {
            _pendingText = text;
            _pendingIndex = 0;
            _timestamp = timestamp;
        }

        public bool ShouldSwallowChar(char ch, long timestamp)
        {
            if (_pendingIndex >= _pendingText.Length)
                return false;

            if (timestamp - _timestamp > MaxAgeTicks)
            {
                Reset();
                return false;
            }

            if (ch != _pendingText[_pendingIndex])
            {
                Reset();
                return false;
            }

            _pendingIndex++;
            if (_pendingIndex >= _pendingText.Length)
                Reset();

            return true;
        }

        public void OnKeyDown(int vk)
        {
            if (_pendingIndex < _pendingText.Length && vk != VkProcessKey && !IsModifierVk(vk))
                Reset();
        }

        private void Reset()
        {
            _pendingText = "";
            _pendingIndex = 0;
        }
    }
}
