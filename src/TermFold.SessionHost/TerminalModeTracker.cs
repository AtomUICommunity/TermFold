using System.Text;

namespace TermFold.SessionHost;

/// <summary>
/// Tracks terminal modes toggled by bytes evicted from a session's replay ring buffer, so a pane that
/// attaches after the buffer has trimmed starts in the same screen buffer and input modes the live PTY
/// expects (e.g. alternate screen <c>?1049h</c>, mouse tracking, bracketed paste, win32-input-mode,
/// Kitty keyboard protocol).
/// </summary>
internal sealed class TerminalModeTracker
{
    private enum ParseState
    {
        Ground,
        Esc,
        EscIntermediate,
        Csi,
        Osc,
        String,
        StringEsc
    }

    private const int MaxKittyStackDepth = 16;

    private ParseState _state = ParseState.Ground;
    private readonly byte[] _csiBuf = new byte[64];
    private int _csiLen;
    private bool _csiOverflow;

    // 0 = normal screen; 1049, 1047, or 47 = active alternate screen mode.
    private int _altScreenMode;
    private bool _appCursorKeys;
    private bool _cursorVisible = true;
    // 0 = off; 1000, 1002, or 1003 = active mouse tracking mode.
    private int _mouseTracking;
    private bool _focusReporting;
    private bool _mouse1006;
    private bool _alternateScroll = true;
    private bool _mouse1015;
    private bool _mouse1016;
    private bool _bracketedPaste;
    private bool _pasteNotification;
    private bool _win32InputMode;
    private int _modifyOtherKeys;

    // Kitty keyboard state is per screen buffer (main vs alternate).
    private int _mainKittyBase;
    private readonly List<int> _mainKittyStack = [];
    private int _altKittyBase;
    private readonly List<int> _altKittyStack = [];

    public void Feed(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            switch (_state)
            {
                case ParseState.Ground:
                    if (b == 0x1B) _state = ParseState.Esc;
                    break;

                case ParseState.Esc:
                    if (b == (byte)'[')
                    {
                        _csiLen = 0;
                        _csiOverflow = false;
                        _state = ParseState.Csi;
                    }
                    else if (b == (byte)']')
                    {
                        _state = ParseState.Osc;
                    }
                    else if (b is (byte)'P' or (byte)'X' or (byte)'^' or (byte)'_')
                    {
                        _state = ParseState.String;
                    }
                    else if (b == (byte)'c')
                    {
                        ResetAllModes();
                        _state = ParseState.Ground;
                    }
                    else if (b is >= 0x20 and <= 0x2F)
                    {
                        _state = ParseState.EscIntermediate;
                    }
                    else if (b != 0x1B)
                    {
                        _state = ParseState.Ground;
                    }
                    break;

                case ParseState.EscIntermediate:
                    if (b == 0x1B) _state = ParseState.Esc;
                    else if (b is < 0x20 or > 0x2F) _state = ParseState.Ground;
                    break;

                case ParseState.Osc:
                    if (b == 0x07) _state = ParseState.Ground;
                    else if (b == 0x1B) _state = ParseState.StringEsc;
                    break;

                case ParseState.String:
                    if (b == 0x1B) _state = ParseState.StringEsc;
                    break;

                case ParseState.StringEsc:
                    if (b == (byte)'\\') _state = ParseState.Ground;
                    else if (b == (byte)'[')
                    {
                        _csiLen = 0;
                        _csiOverflow = false;
                        _state = ParseState.Csi;
                    }
                    else if (b != 0x1B)
                    {
                        _state = ParseState.Ground;
                    }
                    break;

                case ParseState.Csi:
                    if (b is >= 0x20 and <= 0x3F)
                    {
                        if (_csiLen < _csiBuf.Length) _csiBuf[_csiLen++] = b;
                        else _csiOverflow = true;
                    }
                    else if (b is >= 0x40 and <= 0x7E)
                    {
                        if (!_csiOverflow) HandleCsi(_csiBuf.AsSpan(0, _csiLen), b);
                        _state = ParseState.Ground;
                    }
                    else if (b == 0x1B)
                    {
                        _state = ParseState.Esc;
                    }
                    else if (b is 0x18 or 0x1A)
                    {
                        _state = ParseState.Ground;
                    }
                    // Other C0 control bytes inside CSI are executed without aborting the sequence.
                    break;
            }
        }
    }

    public byte[] BuildPreamble()
    {
        var sb = new StringBuilder(64);
        // Enter alternate screen first so buffer-scoped modes (Kitty keyboard, cursor visibility)
        // apply to the active screen buffer.
        if (_altScreenMode != 0) sb.Append($"\u001b[?{_altScreenMode}h");
        if (_appCursorKeys) sb.Append("\u001b[?1h");
        if (!_cursorVisible) sb.Append("\u001b[?25l");
        if (_mouseTracking != 0) sb.Append($"\u001b[?{_mouseTracking}h");
        if (_focusReporting) sb.Append("\u001b[?1004h");
        if (_mouse1006) sb.Append("\u001b[?1006h");
        if (!_alternateScroll) sb.Append("\u001b[?1007l");
        if (_mouse1015) sb.Append("\u001b[?1015h");
        if (_mouse1016) sb.Append("\u001b[?1016h");
        if (_bracketedPaste) sb.Append("\u001b[?2004h");
        if (_pasteNotification) sb.Append("\u001b[?5522h");
        if (_win32InputMode) sb.Append("\u001b[?9001h");
        if (_modifyOtherKeys > 0) sb.Append($"\u001b[>4;{_modifyOtherKeys}m");

        var (kittyBase, kittyStack) = _altScreenMode != 0
            ? (_altKittyBase, _altKittyStack)
            : (_mainKittyBase, _mainKittyStack);
        if (kittyBase != 0) sb.Append($"\u001b[={kittyBase};1u");
        foreach (var flags in kittyStack) sb.Append($"\u001b[>{flags}u");

        return sb.Length == 0 ? [] : Encoding.ASCII.GetBytes(sb.ToString());
    }

    private void ResetAllModes()
    {
        _altScreenMode = 0;
        _appCursorKeys = false;
        _cursorVisible = true;
        _mouseTracking = 0;
        _focusReporting = false;
        _mouse1006 = false;
        _alternateScroll = true;
        _mouse1015 = false;
        _mouse1016 = false;
        _bracketedPaste = false;
        _pasteNotification = false;
        _win32InputMode = false;
        _modifyOtherKeys = 0;
        _mainKittyBase = 0;
        _mainKittyStack.Clear();
        _altKittyBase = 0;
        _altKittyStack.Clear();
    }

    private void HandleCsi(ReadOnlySpan<byte> body, byte finalByte)
    {
        if (body.IsEmpty) return;

        var prefix = body[0];
        if (prefix == (byte)'?' && finalByte is (byte)'h' or (byte)'l')
        {
            var enable = finalByte == (byte)'h';
            HandleDecPrivateMode(body[1..], enable);
        }
        else if (finalByte == (byte)'u' && prefix is (byte)'>' or (byte)'<' or (byte)'=')
        {
            HandleKittyKeyboard(prefix, body[1..]);
        }
        else if (finalByte == (byte)'m' && prefix == (byte)'>')
        {
            HandleModifyOtherKeys(body[1..]);
        }
    }

    private void HandleDecPrivateMode(ReadOnlySpan<byte> paramsSpan, bool enable)
    {
        var value = 0;
        var hasDigits = false;
        for (var i = 0; i <= paramsSpan.Length; i++)
        {
            var b = i < paramsSpan.Length ? paramsSpan[i] : (byte)';';
            if (b is >= (byte)'0' and <= (byte)'9')
            {
                value = value * 10 + (b - '0');
                hasDigits = true;
            }
            else if (b == (byte)';')
            {
                if (hasDigits) ApplyDecMode(value, enable);
                value = 0;
                hasDigits = false;
            }
            else
            {
                return;
            }
        }
    }

    private void ApplyDecMode(int mode, bool enable)
    {
        switch (mode)
        {
            case 1049:
            case 1047:
            case 47:
                _altScreenMode = enable ? mode : 0;
                break;
            case 1:
                _appCursorKeys = enable;
                break;
            case 25:
                _cursorVisible = enable;
                break;
            case 1000:
            case 1002:
            case 1003:
                if (enable) _mouseTracking = mode;
                else if (_mouseTracking == mode) _mouseTracking = 0;
                break;
            case 1004:
                _focusReporting = enable;
                break;
            case 1006:
                _mouse1006 = enable;
                break;
            case 1007:
                _alternateScroll = enable;
                break;
            case 1015:
                _mouse1015 = enable;
                break;
            case 1016:
                _mouse1016 = enable;
                break;
            case 2004:
                _bracketedPaste = enable;
                break;
            case 5522:
                _pasteNotification = enable;
                break;
            case 9001:
                _win32InputMode = enable;
                break;
        }
    }

    private void HandleKittyKeyboard(byte prefix, ReadOnlySpan<byte> paramsSpan)
    {
        ref var baseFlags = ref (_altScreenMode != 0 ? ref _altKittyBase : ref _mainKittyBase);
        var stack = _altScreenMode != 0 ? _altKittyStack : _mainKittyStack;

        if (!TryParseTwoParams(paramsSpan, out var p1, out var hasP1, out var p2, out var hasP2)) return;

        switch (prefix)
        {
            case (byte)'>':
                if (stack.Count < MaxKittyStackDepth) stack.Add(hasP1 ? p1 : 0);
                break;
            case (byte)'<':
                var count = Math.Max(1, hasP1 ? p1 : 1);
                var remove = Math.Min(count, stack.Count);
                if (remove > 0) stack.RemoveRange(stack.Count - remove, remove);
                break;
            case (byte)'=':
                var flags = hasP1 ? p1 : 0;
                var mode = hasP2 ? p2 : 1;
                if (stack.Count > 0)
                {
                    var top = stack[^1];
                    stack[^1] = mode switch { 2 => top | flags, 3 => top & ~flags, _ => flags };
                }
                else
                {
                    baseFlags = mode switch { 2 => baseFlags | flags, 3 => baseFlags & ~flags, _ => flags };
                }
                break;
        }
    }

    private void HandleModifyOtherKeys(ReadOnlySpan<byte> paramsSpan)
    {
        if (!TryParseTwoParams(paramsSpan, out var p1, out var hasP1, out var p2, out var hasP2)) return;
        if (!hasP1)
        {
            _modifyOtherKeys = 0;
        }
        else if (p1 == 4)
        {
            _modifyOtherKeys = hasP2 ? p2 : 0;
        }
    }

    private static bool TryParseTwoParams(
        ReadOnlySpan<byte> span,
        out int p1, out bool hasP1,
        out int p2, out bool hasP2)
    {
        p1 = 0; hasP1 = false;
        p2 = 0; hasP2 = false;
        var part = 0;
        foreach (var b in span)
        {
            if (b is >= (byte)'0' and <= (byte)'9')
            {
                if (part == 0) { p1 = p1 * 10 + (b - '0'); hasP1 = true; }
                else if (part == 1) { p2 = p2 * 10 + (b - '0'); hasP2 = true; }
            }
            else if (b == (byte)';')
            {
                part++;
            }
            else
            {
                return false;
            }
        }
        return true;
    }
}
