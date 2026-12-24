using Avalonia.Input;
using TermFold.Data;

namespace TermFold.Desktop;

/// <summary>A key with its modifiers.</summary>
internal readonly record struct KeyChord(Key Key, KeyModifiers Modifiers)
{
    public override string ToString() => ShortcutMap.Format(Key, Modifiers);
}

/// <summary>Where a command's keys work, and so which other commands they may not share a key with.</summary>
internal enum ShortcutScope
{
    /// <summary>Anywhere in the window.</summary>
    Window,
    /// <summary>On the pane of a terminal that has exited (restart, resume, close).</summary>
    ExitedPane
}

/// <summary>
/// One rebindable command: its first key, and the further keys it answers to by default (Shift+Insert beside
/// Ctrl+Shift+V, the keypad beside the main row). Every key can be changed or removed.
/// </summary>
internal sealed record ShortcutCommand(string Id, string DefaultLabel, Key Key, KeyModifiers Modifiers)
{
    public IReadOnlyList<KeyChord> Alternates { get; init; } = [];
    public ShortcutScope Scope { get; init; } = ShortcutScope.Window;
    /// <summary>Unbound by default on this platform (the command exists, no key reaches it yet).</summary>
    public bool UnboundByDefault { get; init; }
    public IReadOnlyList<KeyChord> DefaultChords => UnboundByDefault ? [] : [new KeyChord(Key, Modifiers), .. Alternates];
    public string Label => Localization.Strings.T("Shortcut." + Id);
    public string DefaultGesture => ShortcutMap.FormatChords(DefaultChords);
}

/// <summary>
/// Central catalog and parsing for key gestures. Settings store only overrides, so unknown or removed commands
/// keep working with their built-in defaults. An override lists one or more keys separated by " / ", or
/// "none" for a command with no key.
/// </summary>
internal static class ShortcutMap
{
    public const string ChordSeparator = " / ";
    public const string Unbound = "none";

    private static KeyChord C(Key key, KeyModifiers modifiers) => new(key, modifiers);
    private const KeyModifiers Ctrl = KeyModifiers.Control, Shift = KeyModifiers.Shift, Alt = KeyModifiers.Alt;

    private static ShortcutCommand[] Standard(bool windows) =>
    [
        new("terminal.new", "当前工作区新终端", Key.T, Ctrl | Shift),
        new("workspace.new", "新建工作区", Key.N, Ctrl | Shift),
        new("pane.split-vertical", "左右分屏", Key.OemPlus, Alt | Shift),
        new("pane.split-horizontal", "上下分屏", Key.OemMinus, Alt | Shift),
        new("pane.focus-left", "聚焦左侧窗格", Key.Left, Alt),
        new("pane.focus-right", "聚焦右侧窗格", Key.Right, Alt),
        new("pane.focus-up", "聚焦上方窗格", Key.Up, Alt),
        new("pane.focus-down", "聚焦下方窗格", Key.Down, Alt),
        new("pane.resize-left", "左移分隔条", Key.Left, Alt | Shift),
        new("pane.resize-right", "右移分隔条", Key.Right, Alt | Shift),
        new("pane.resize-up", "上移分隔条", Key.Up, Alt | Shift),
        new("pane.resize-down", "下移分隔条", Key.Down, Alt | Shift),
        new("workspace.next", "下一个工作区", Key.Tab, Ctrl),
        new("workspace.previous", "上一个工作区", Key.Tab, Ctrl | Shift),
        new("session.rename", "重命名当前终端", Key.F2, KeyModifiers.None),
        new("workspace.rename", "重命名当前工作区", Key.F2, Shift),
        new("Window.NewWindow", "打开新的辅助窗口", Key.N, Ctrl | Shift | Alt),
        new("session.close", "关闭当前终端", Key.W, Ctrl | Shift),
        new("pane.duplicate", "复制当前终端（同目录同程序）", Key.D, Ctrl | Shift),
        new("session.reopen", "重开最近关闭的终端", Key.T, Ctrl | Shift | Alt),
        new("pane.broadcast", "切换广播输入", Key.I, Ctrl | Alt),
        new("pane.zoom", "放大 / 还原当前窗格", Key.Z, Ctrl | Shift),
        new("git.diff", "打开 Git Diff 审阅抽屉", Key.G, Ctrl | Shift),
        new("pane.focus-previous", "回到上一个用过的窗格", Key.Left, Ctrl | Alt),
        new("terminal.copy", "复制选中内容", Key.C, Ctrl | Shift) { Alternates = [C(Key.Insert, Ctrl)] },
        new("terminal.copy-or-interrupt", "有选中内容时复制，否则中断程序", Key.C, Ctrl),
        new("terminal.paste", "粘贴", Key.V, Ctrl | Shift) { Alternates = windows ? [C(Key.Insert, Shift), C(Key.V, Ctrl)] : [C(Key.Insert, Shift)] },
        new("terminal.cut", "剪切命令行中的选中内容", Key.X, Ctrl) { UnboundByDefault = !windows },
        new("terminal.select-input", "选中当前命令行", Key.A, Ctrl | Shift) { Alternates = windows ? [C(Key.A, Ctrl)] : [] },
        new("terminal.scroll-top", "滚动到最早历史", Key.Home, Ctrl | Shift),
        new("terminal.scroll-bottom", "滚动到最新历史", Key.End, Ctrl | Shift),
        new("terminal.scroll-page-up", "向上翻一页", Key.PageUp, Ctrl | Shift) { Alternates = [C(Key.PageUp, Shift)] },
        new("terminal.scroll-page-down", "向下翻一页", Key.PageDown, Ctrl | Shift) { Alternates = [C(Key.PageDown, Shift)] },
        new("terminal.clear-screen", "清屏", Key.K, Ctrl | Shift),
        new("terminal.previous-prompt", "跳到上一条命令", Key.Up, Ctrl | Shift),
        new("terminal.next-prompt", "跳到下一条命令", Key.Down, Ctrl | Shift),
        new("Terminal.CopyLastCommandOutput", "复制命令块的完整输出", Key.O, Ctrl | Shift),
        new("palette.open", "命令面板", Key.P, Ctrl | Shift),
        new("terminal.search", "搜索终端记录", Key.F, Ctrl),
        new("terminal.ai-command", "AI 命令生成", Key.K, Ctrl),
        new("folder.open", "在资源管理器中打开当前目录", Key.E, Ctrl | Shift),
        new("project.add", "添加项目目录", Key.O, Ctrl),
        new("project.previous", "上一个项目目录", Key.OemOpenBrackets, Ctrl | Shift),
        new("project.next", "下一个项目目录", Key.OemCloseBrackets, Ctrl | Shift),
        new("project.filter", "筛选项目或会话", Key.F, Ctrl | Shift),
        new("sidebar.toggle", "收起 / 展开左侧面板", Key.B, Ctrl),
        new("inspector.toggle", "切换详情面板", Key.I, Ctrl | Shift),
        new("terminal.zoom-in", "放大终端字号", Key.OemPlus, Ctrl) { Alternates = [C(Key.OemPlus, Ctrl | Shift), C(Key.Add, Ctrl)] },
        new("terminal.zoom-out", "缩小终端字号", Key.OemMinus, Ctrl) { Alternates = [C(Key.Subtract, Ctrl)] },
        new("terminal.zoom-reset", "重置终端字号", Key.D0, Ctrl) { Alternates = [C(Key.NumPad0, Ctrl)] },
        new("window.fullscreen", "切换全屏", Key.F11, KeyModifiers.None) { Alternates = [C(Key.Enter, Alt)] },
        new("window.settings", "打开设置", Key.OemComma, Ctrl),
        new("window.material-cycle", "循环切换透明材质", Key.M, Ctrl | Alt),
        new("window.opacity-up", "提高窗口背景不透明度", Key.Up, Ctrl | Alt),
        new("window.opacity-down", "降低窗口背景不透明度", Key.Down, Ctrl | Alt),
        new("window.opacity-reset", "恢复窗口背景不透明度", Key.D0, Ctrl | Alt),
        .. Enumerable.Range(1, 8).Select(n => new ShortcutCommand($"workspace.go-{n}", $"切换到第 {n} 个工作区", Key.D0 + n, Ctrl | Alt)
            { Alternates = [C(Key.NumPad0 + n, Ctrl | Alt)] }),
        new("workspace.last", "切换到当前项目最后一个工作区", Key.D9, Ctrl | Alt) { Alternates = [C(Key.NumPad9, Ctrl | Alt)] },
        new("terminal.pick-tool", "选择工具新建终端", Key.Space, Ctrl | Shift),
        new("attention.next", "跳到下一个等你的终端", Key.J, Ctrl | Shift),
        new("window.quit", "退出应用", Key.Q, Ctrl | Shift) { UnboundByDefault = true },
        new("pane.exited-restart", "已退出的窗格：重新运行", Key.Enter, KeyModifiers.None) { Scope = ShortcutScope.ExitedPane },
        new("pane.exited-resume", "已退出的窗格：续接会话", Key.Enter, Ctrl) { Scope = ShortcutScope.ExitedPane },
        new("pane.exited-close", "已退出的窗格：关闭", Key.Escape, KeyModifiers.None) { Scope = ShortcutScope.ExitedPane }
    ];

    public static IReadOnlyList<ShortcutCommand> Commands { get; } = Defaults(OperatingSystem.IsMacOS());

    internal static IReadOnlyList<ShortcutCommand> Defaults(bool mac) => Defaults(mac, OperatingSystem.IsWindows());

    internal static IReadOnlyList<ShortcutCommand> Defaults(bool mac, bool windows)
    {
        if (!mac) return Standard(windows);
        const KeyModifiers cmd = KeyModifiers.Meta;
        return Standard(windows: false).Select(c => c.Id switch
        {
            "terminal.new" or "workspace.new" or "session.close" or "terminal.search" or "terminal.ai-command" or "project.add"
                or "sidebar.toggle" or "window.settings" => c with { Modifiers = cmd },
            "terminal.zoom-in" => c with { Modifiers = cmd, Alternates = [C(Key.OemPlus, cmd | Shift), C(Key.Add, cmd)] },
            "terminal.zoom-out" => c with { Modifiers = cmd, Alternates = [C(Key.Subtract, cmd)] },
            "terminal.zoom-reset" => c with { Modifiers = cmd, Alternates = [C(Key.NumPad0, cmd)] },
            "workspace.last" => c with { Modifiers = cmd, Alternates = [C(Key.NumPad9, cmd)] },
            _ when c.Id.StartsWith("workspace.go-", StringComparison.Ordinal) => c with { Modifiers = cmd, Alternates = [C(c.Alternates[0].Key, cmd)] },
            "palette.open" or "inspector.toggle" or "folder.open" or "project.filter" or "session.reopen"
                or "project.previous" or "project.next"
                => c with { Modifiers = cmd | Shift },
            "pane.split-vertical" => c with { Key = Key.D, Modifiers = cmd },
            "pane.split-horizontal" => c with { Key = Key.D, Modifiers = cmd | Shift },
            "window.fullscreen" => c with { Key = Key.F, Modifiers = cmd | Ctrl, Alternates = [] },
            "attention.next" => c with { Key = Key.U, Modifiers = cmd | Shift },
            // The clipboard lives on Cmd; the Ctrl+Shift chords stay as the second key, no shell binds them.
            "terminal.copy" => c with { Modifiers = cmd, Alternates = [C(Key.C, Ctrl | Shift)] },
            "terminal.copy-or-interrupt" => c with { UnboundByDefault = true },
            "terminal.paste" => c with { Modifiers = cmd, Alternates = [C(Key.V, Ctrl | Shift)] },
            "terminal.cut" => c with { Modifiers = cmd, UnboundByDefault = false },
            "terminal.select-input" => c with { Modifiers = cmd, Alternates = [C(Key.A, Ctrl | Shift)] },
            "terminal.scroll-page-up" => c with { Alternates = [C(Key.PageUp, cmd)] },
            "terminal.scroll-page-down" => c with { Alternates = [C(Key.PageDown, cmd)] },
            "terminal.scroll-top" => c with { Alternates = [C(Key.Home, cmd)] },
            "terminal.scroll-bottom" => c with { Alternates = [C(Key.End, cmd)] },
            "window.quit" => c with { Modifiers = cmd, UnboundByDefault = false },
            "pane.exited-resume" => c with { Modifiers = cmd },
            _ => c
        }).ToArray();
    }

    /// <summary>
    /// Commands the focused terminal carries out itself, with rules a key map cannot express: a copy without a
    /// selection reaches the program as Ctrl+C, a cut needs a selection in the input, and a full-screen program
    /// keeps its plain Ctrl keys. The window hands it their keys (see <see cref="TerminalGestures"/>).
    /// </summary>
    public static bool IsTerminalOwned(string id) => id is "terminal.copy" or "terminal.copy-or-interrupt" or "terminal.cut"
        or "terminal.select-input";

    /// <summary>
    /// Full-screen programs (Vim, less, OpenCode) own bare Ctrl chords such as Ctrl+F and Ctrl+K on Windows
    /// and Linux. Those bare chords reach the program while the active terminal sits on the alternate screen;
    /// a modified chord (Ctrl+Shift+F) or Command+F on macOS keeps its window command.
    /// </summary>
    internal static bool PassesThroughAlternateBuffer(string? commandId, KeyModifiers modifiers, bool isMac, bool isAlternateBuffer) =>
        !isMac && isAlternateBuffer && modifiers == KeyModifiers.Control
        && commandId is "terminal.search" or "terminal.ai-command";

    public static IEnumerable<ShortcutCommand> ExtraPaletteCommands => Commands.Where(command => command.Scope == ShortcutScope.Window && (command.Id is
        "pane.duplicate" or "pane.focus-previous" or "workspace.next" or "workspace.previous" or "workspace.last"
        or "workspace.rename" or "project.previous" or "project.next" or "window.fullscreen" or "window.material-cycle"
        || command.Id.StartsWith("pane.focus-", StringComparison.Ordinal)
        || command.Id.StartsWith("pane.resize-", StringComparison.Ordinal)
        || command.Id.StartsWith("terminal.scroll-", StringComparison.Ordinal)
        || command.Id == "terminal.clear-screen"
        || command.Id == "terminal.ai-command"
        || command.Id is "terminal.previous-prompt" or "terminal.next-prompt" or "Terminal.CopyLastCommandOutput" or "Window.NewWindow" or "git.diff"
        || command.Id.StartsWith("terminal.zoom-", StringComparison.Ordinal)
        || command.Id.StartsWith("window.opacity-", StringComparison.Ordinal)));

    /// <summary>The window command <paramref name="key"/> runs, or null.</summary>
    public static string? ActionFor(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> map, Key key, KeyModifiers modifiers) =>
        ActionFor(map, key, modifiers, ShortcutScope.Window);

    public static string? ActionFor(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> map, Key key, KeyModifiers modifiers, ShortcutScope scope)
    {
        // A key the user assigned wins over a default of another command that came with a newer version.
        string? fallback = null;
        var chord = new KeyChord(key, modifiers);
        foreach (var command in Commands)
        {
            if (command.Scope != scope || !Matches(map, command.Id, key, modifiers)) continue;
            if (!command.DefaultChords.Contains(chord)) return command.Id;
            fallback ??= command.Id;
        }
        return fallback;
    }

    /// <summary>Resolves overrides on top of the defaults; an unusable override falls back to the defaults.</summary>
    public static Dictionary<string, IReadOnlyList<KeyChord>> Resolve(IReadOnlyDictionary<string, string>? overrides)
    {
        var map = new Dictionary<string, IReadOnlyList<KeyChord>>(StringComparer.Ordinal);
        foreach (var command in Commands)
            map[command.Id] = overrides is not null && overrides.TryGetValue(command.Id, out var text) && TryParseChords(text, out var chords)
                ? chords : command.DefaultChords;
        return map;
    }

    /// <summary>Keeps only entries that differ from the defaults so exported settings stay readable.</summary>
    public static Dictionary<string, string> Compact(IReadOnlyDictionary<string, string>? overrides)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (overrides is null) return result;
        foreach (var command in Commands)
        {
            if (!overrides.TryGetValue(command.Id, out var text) || !TryParseChords(text, out var chords)) continue;
            if (chords.SequenceEqual(command.DefaultChords)) continue;
            result[command.Id] = FormatChords(chords);
        }
        return result;
    }

    /// <summary>The keys of <paramref name="command"/> under <paramref name="overrides"/>.</summary>
    public static IReadOnlyList<KeyChord> ChordsFor(ShortcutCommand command, IReadOnlyDictionary<string, string>? overrides) =>
        overrides is not null && overrides.TryGetValue(command.Id, out var text) && TryParseChords(text, out var chords) ? chords : command.DefaultChords;

    public static string GestureFor(ShortcutCommand command, IReadOnlyDictionary<string, string>? overrides) => FormatChords(ChordsFor(command, overrides));

    /// <summary>The first key of a command, for menus and hints; empty when it has none.</summary>
    public static string Hint(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> map, string id) =>
        map.TryGetValue(id, out var chords) && chords.Count > 0 ? Format(chords[0].Key, chords[0].Modifiers) : "";

    public static bool Matches(IReadOnlyDictionary<string, IReadOnlyList<KeyChord>> map, string id, Key key, KeyModifiers modifiers) =>
        map.TryGetValue(id, out var chords) && chords.Contains(new KeyChord(key, modifiers));

    /// <summary>
    /// Parses "Ctrl+Shift+V / Shift+Insert" or "none". Fails when any part is not a key, so a typo never
    /// silently drops a binding; duplicates are removed.
    /// </summary>
    public static bool TryParseChords(string? text, out IReadOnlyList<KeyChord> chords)
    {
        chords = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (string.Equals(text.Trim(), Unbound, StringComparison.OrdinalIgnoreCase)) return true;
        var list = new List<KeyChord>();
        foreach (var part in text.Split(ChordSeparator.Trim(), StringSplitOptions.TrimEntries))
        {
            // A formatted key never contains "/" (the slash key is written OemQuestion), so "/" only separates.
            if (part.Length == 0) return false;
            if (!TryParse(part, out var key, out var modifiers)) return false;
            var chord = new KeyChord(key, modifiers);
            if (!list.Contains(chord)) list.Add(chord);
        }
        chords = list;
        return list.Count > 0;
    }

    public static string FormatChords(IReadOnlyList<KeyChord> chords) =>
        chords.Count == 0 ? Unbound : string.Join(ChordSeparator, chords.Select(c => Format(c.Key, c.Modifiers)));

    public static string Format(Key key, KeyModifiers modifiers) => Format(key, modifiers, OperatingSystem.IsMacOS());

    internal static string Format(Key key, KeyModifiers modifiers, bool mac)
    {
        if (mac)
            return (modifiers.HasFlag(KeyModifiers.Control) ? "⌃" : "")
                + (modifiers.HasFlag(KeyModifiers.Alt) ? "⌥" : "")
                + (modifiers.HasFlag(KeyModifiers.Shift) ? "⇧" : "")
                + (modifiers.HasFlag(KeyModifiers.Meta) ? "⌘" : "")
                + (key is >= Key.D0 and <= Key.D9 ? key.ToString()[1..] : key == Key.OemComma ? "," : KeyName(key));
        var parts = new List<string>();
        if (modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(KeyModifiers.Meta)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    public static string Format(string gesture) =>
        TryParse(gesture, out var key, out var modifiers) ? Format(key, modifiers) : gesture.Trim();

    public static bool TryParse(string? text, out Key key, out KeyModifiers modifiers)
    {
        key = Key.None;
        modifiers = KeyModifiers.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (trimmed[0] is '⌃' or '⌥' or '⇧' or '⌘')
            trimmed = trimmed.Replace("⌃", "Ctrl+").Replace("⌥", "Alt+").Replace("⇧", "Shift+").Replace("⌘", "Cmd+");
        // The plus key itself is written "Ctrl++": keep the trailing "+" as the key, not a separator.
        string keyText;
        string[] modifierParts;
        if (trimmed.EndsWith("++", StringComparison.Ordinal))
        {
            keyText = "+";
            modifierParts = trimmed[..^2].Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        else
        {
            var parts = trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return false;
            keyText = parts[^1];
            modifierParts = parts[..^1];
        }
        if (keyText.Length == 0) return false;
        foreach (var modifier in modifierParts)
        {
            switch (modifier.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= KeyModifiers.Control; break;
                case "alt" or "option": modifiers |= KeyModifiers.Alt; break;
                case "shift": modifiers |= KeyModifiers.Shift; break;
                case "win" or "meta" or "cmd" or "command": modifiers |= KeyModifiers.Meta; break;
                default: return false;
            }
        }
        if (keyText.Length == 1 && char.IsAsciiDigit(keyText[0])) keyText = "D" + keyText;
        if (!Enum.TryParse<Key>(NormalizeKeyName(keyText), ignoreCase: true, out key) || !Enum.IsDefined(key)) return false;
        return key is not (Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin);
    }

    private static string NormalizeKeyName(string text) => text.ToLowerInvariant() switch
    {
        "+" or "plus" => nameof(Key.OemPlus),
        "-" or "minus" => nameof(Key.OemMinus),
        "," => nameof(Key.OemComma),
        "[" => nameof(Key.OemOpenBrackets),
        "]" => nameof(Key.OemCloseBrackets),
        " " or "space" => nameof(Key.Space),
        "esc" => nameof(Key.Escape),
        "enter" or "return" => nameof(Key.Enter),
        "left" or "right" or "up" or "down" or "tab" or "f1" or "f2" or "f3" or "f4" or "f5" or "f6" or "f7" or "f8" or "f9" or "f10" or "f11" or "f12" => text[..1].ToUpperInvariant() + text[1..].ToLowerInvariant(),
        _ => text.Length == 1 ? text.ToUpperInvariant() : text
    };

    private static string KeyName(Key key) => key switch
    {
        Key.OemPlus => "+",
        Key.OemMinus => "-",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.Space => "Space",
        Key.Escape => "Esc",
        _ => key.ToString()
    };
}
