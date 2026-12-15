using Avalonia.Input;
using TermFold.Data;

namespace TermFold.Desktop;

/// <summary>One rebindable command with its default gesture.</summary>
internal sealed record ShortcutCommand(string Id, string DefaultLabel, Key Key, KeyModifiers Modifiers)
{
    public string Label => Localization.Strings.T("Shortcut." + Id);
    public string DefaultGesture => ShortcutMap.Format(Key, Modifiers);
}

/// <summary>
/// Central catalog and parsing for key gestures. Settings store only overrides, so unknown or
/// removed commands keep working with their built-in defaults.
/// </summary>
internal static class ShortcutMap
{
    private static readonly ShortcutCommand[] StandardCommands =
    [
        new("terminal.new", "当前工作区新终端", Key.T, KeyModifiers.Control | KeyModifiers.Shift),
        new("workspace.new", "新建工作区", Key.N, KeyModifiers.Control | KeyModifiers.Shift),
        new("pane.split-vertical", "左右分屏", Key.OemPlus, KeyModifiers.Alt | KeyModifiers.Shift),
        new("pane.split-horizontal", "上下分屏", Key.OemMinus, KeyModifiers.Alt | KeyModifiers.Shift),
        new("pane.focus-left", "聚焦左侧窗格", Key.Left, KeyModifiers.Alt),
        new("pane.focus-right", "聚焦右侧窗格", Key.Right, KeyModifiers.Alt),
        new("pane.focus-up", "聚焦上方窗格", Key.Up, KeyModifiers.Alt),
        new("pane.focus-down", "聚焦下方窗格", Key.Down, KeyModifiers.Alt),
        new("pane.resize-left", "左移分隔条", Key.Left, KeyModifiers.Alt | KeyModifiers.Shift),
        new("pane.resize-right", "右移分隔条", Key.Right, KeyModifiers.Alt | KeyModifiers.Shift),
        new("pane.resize-up", "上移分隔条", Key.Up, KeyModifiers.Alt | KeyModifiers.Shift),
        new("pane.resize-down", "下移分隔条", Key.Down, KeyModifiers.Alt | KeyModifiers.Shift),
        new("workspace.next", "下一个工作区", Key.Tab, KeyModifiers.Control),
        new("workspace.previous", "上一个工作区", Key.Tab, KeyModifiers.Control | KeyModifiers.Shift),
        new("session.rename", "重命名当前终端", Key.F2, KeyModifiers.None),
        new("workspace.rename", "重命名当前工作区", Key.F2, KeyModifiers.Shift),
        new("session.close", "关闭当前终端", Key.W, KeyModifiers.Control | KeyModifiers.Shift),
        new("pane.duplicate", "复制当前终端（同目录同程序）", Key.D, KeyModifiers.Control | KeyModifiers.Shift),
        new("session.reopen", "重开最近关闭的终端", Key.T, KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt),
        new("pane.broadcast", "切换广播输入", Key.I, KeyModifiers.Control | KeyModifiers.Alt),
        new("pane.zoom", "放大 / 还原当前窗格", Key.Z, KeyModifiers.Control | KeyModifiers.Shift),
        new("pane.focus-previous", "回到上一个用过的窗格", Key.Left, KeyModifiers.Control | KeyModifiers.Alt),
        new("terminal.scroll-top", "滚动到最早历史", Key.Home, KeyModifiers.Control | KeyModifiers.Shift),
        new("terminal.scroll-bottom", "滚动到最新历史", Key.End, KeyModifiers.Control | KeyModifiers.Shift),
        new("terminal.scroll-page-up", "向上翻一页", Key.PageUp, KeyModifiers.Control | KeyModifiers.Shift),
        new("terminal.scroll-page-down", "向下翻一页", Key.PageDown, KeyModifiers.Control | KeyModifiers.Shift),
        new("palette.open", "命令面板", Key.P, KeyModifiers.Control | KeyModifiers.Shift),
        new("terminal.search", "搜索终端记录", Key.F, KeyModifiers.Control | KeyModifiers.Shift),
        new("folder.open", "在资源管理器中打开当前目录", Key.E, KeyModifiers.Control | KeyModifiers.Shift),
        new("project.add", "添加项目目录", Key.O, KeyModifiers.Control),
        new("project.previous", "上一个项目目录", Key.OemOpenBrackets, KeyModifiers.Control | KeyModifiers.Shift),
        new("project.next", "下一个项目目录", Key.OemCloseBrackets, KeyModifiers.Control | KeyModifiers.Shift),
        new("project.filter", "筛选项目或会话", Key.F, KeyModifiers.Control),
        new("sidebar.toggle", "收起 / 展开左侧面板", Key.B, KeyModifiers.Control),
        new("inspector.toggle", "切换详情面板", Key.I, KeyModifiers.Control | KeyModifiers.Shift),
        new("terminal.zoom-in", "放大终端字号", Key.OemPlus, KeyModifiers.Control),
        new("terminal.zoom-out", "缩小终端字号", Key.OemMinus, KeyModifiers.Control),
        new("terminal.zoom-reset", "重置终端字号", Key.D0, KeyModifiers.Control),
        new("window.fullscreen", "切换全屏（Alt+Enter 同样可用）", Key.F11, KeyModifiers.None),
        new("window.settings", "打开设置", Key.OemComma, KeyModifiers.Control),
        new("window.material-cycle", "循环切换透明材质", Key.M, KeyModifiers.Control | KeyModifiers.Alt),
        new("window.opacity-up", "提高窗口背景不透明度", Key.Up, KeyModifiers.Control | KeyModifiers.Alt),
        new("window.opacity-down", "降低窗口背景不透明度", Key.Down, KeyModifiers.Control | KeyModifiers.Alt),
        new("window.opacity-reset", "恢复窗口背景不透明度", Key.D0, KeyModifiers.Control | KeyModifiers.Alt),
        new("workspace.last", "切换到当前项目最后一个工作区", Key.D9, KeyModifiers.Control | KeyModifiers.Alt),
        new("terminal.pick-tool", "选择工具新建终端", Key.Space, KeyModifiers.Control | KeyModifiers.Shift)
    ];

    public static IReadOnlyList<ShortcutCommand> Commands { get; } = Defaults(OperatingSystem.IsMacOS());

    internal static IReadOnlyList<ShortcutCommand> Defaults(bool mac)
    {
        if (!mac) return StandardCommands;
        const KeyModifiers cmd = KeyModifiers.Meta;
        return StandardCommands.Select(c => c.Id switch
        {
            "terminal.new" or "workspace.new" or "session.close" or "terminal.search" or "project.add"
                or "sidebar.toggle" or "terminal.zoom-in" or "terminal.zoom-out" or "terminal.zoom-reset"
                or "window.settings" or "workspace.last" => c with { Modifiers = cmd },
            "palette.open" or "inspector.toggle" or "folder.open" or "project.filter" or "session.reopen"
                or "project.previous" or "project.next"
                => c with { Modifiers = cmd | KeyModifiers.Shift },
            "pane.split-vertical" => c with { Key = Key.D, Modifiers = cmd },
            "pane.split-horizontal" => c with { Key = Key.D, Modifiers = cmd | KeyModifiers.Shift },
            "window.fullscreen" => c with { Key = Key.F, Modifiers = cmd | KeyModifiers.Control },
            _ => c
        }).Concat(new ShortcutCommand[]
        {
            new("terminal.copy", "复制", Key.C, cmd),
            new("terminal.paste", "粘贴", Key.V, cmd),
            new("window.quit", "退出应用", Key.Q, cmd)
        }).ToArray();
    }

    public static IEnumerable<ShortcutCommand> ExtraPaletteCommands => Commands.Where(command => command.Id is
        "pane.duplicate" or "pane.focus-previous" or "workspace.next" or "workspace.previous" or "workspace.last"
        or "workspace.rename" or "project.previous" or "project.next" or "window.fullscreen" or "window.material-cycle"
        || command.Id.StartsWith("pane.focus-", StringComparison.Ordinal)
        || command.Id.StartsWith("pane.resize-", StringComparison.Ordinal)
        || command.Id.StartsWith("terminal.scroll-", StringComparison.Ordinal)
        || command.Id.StartsWith("terminal.zoom-", StringComparison.Ordinal)
        || command.Id.StartsWith("window.opacity-", StringComparison.Ordinal));

    public static string? ActionFor(IReadOnlyDictionary<string, (Key Key, KeyModifiers Modifiers)> map, Key key, KeyModifiers modifiers)
    {
        // An explicit assignment from an older settings file wins over newly introduced defaults.
        string? fallback = null;
        foreach (var command in Commands)
        {
            if (!Matches(map, command.Id, key, modifiers)) continue;
            if (command.Key != key || command.Modifiers != modifiers) return command.Id;
            fallback ??= command.Id;
        }
        if (fallback is not null) return fallback;
        var zoomModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        string? alias = (key, modifiers) switch
        {
            (Key.Add, _) when modifiers == zoomModifier => "terminal.zoom-in",
            (Key.OemPlus, KeyModifiers.Meta | KeyModifiers.Shift) when OperatingSystem.IsMacOS() => "terminal.zoom-in",
            (Key.Subtract, _) when modifiers == zoomModifier => "terminal.zoom-out",
            (Key.NumPad0, _) when modifiers == zoomModifier => "terminal.zoom-reset",
            (Key.NumPad9, _) when modifiers == WorkspaceModifier => "workspace.last",
            (Key.Enter, KeyModifiers.Alt) => "window.fullscreen",
            _ => null
        };
        if (alias is null) return null;
        var original = Commands.First(command => command.Id == alias);
        return Matches(map, alias, original.Key, original.Modifiers) ? alias : null;
    }

    internal static KeyModifiers WorkspaceModifier => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control | KeyModifiers.Alt;

    /// <summary>Resolves overrides on top of the defaults; unusable overrides fall back silently.</summary>
    public static Dictionary<string, (Key Key, KeyModifiers Modifiers)> Resolve(IReadOnlyDictionary<string, string>? overrides)
    {
        var map = new Dictionary<string, (Key, KeyModifiers)>(StringComparer.Ordinal);
        foreach (var command in Commands)
        {
            if (overrides is not null && overrides.TryGetValue(command.Id, out var text) && TryParse(text, out var key, out var modifiers))
                map[command.Id] = (key, modifiers);
            else
                map[command.Id] = (command.Key, command.Modifiers);
        }
        return map;
    }

    /// <summary>Keeps only entries that differ from the defaults so exported settings stay readable.</summary>
    public static Dictionary<string, string> Compact(IReadOnlyDictionary<string, string>? overrides)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (overrides is null) return result;
        foreach (var command in Commands)
        {
            if (!overrides.TryGetValue(command.Id, out var text)) continue;
            var value = text.Trim();
            if (value.Length == 0 || value == command.DefaultGesture) continue;
            if (!TryParse(value, out _, out _)) continue;
            result[command.Id] = value;
        }
        return result;
    }

    public static string? GestureFor(ShortcutCommand command, IReadOnlyDictionary<string, string>? overrides) =>
        overrides is not null && overrides.TryGetValue(command.Id, out var text) && TryParse(text, out _, out _)
            ? Format(text) : command.DefaultGesture;

    public static bool Matches(IReadOnlyDictionary<string, (Key Key, KeyModifiers Modifiers)> map, string id, Key key, KeyModifiers modifiers) =>
        map.TryGetValue(id, out var binding) && binding.Key == key && binding.Modifiers == modifiers;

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
