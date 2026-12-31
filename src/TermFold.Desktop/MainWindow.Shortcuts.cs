using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using TermFold.Data;
using AButton = AtomUI.Desktop.Controls.Button;
using AButtonType = AtomUI.Desktop.Controls.ButtonType;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    private async void ShortcutsClick(object? sender, RoutedEventArgs e) => await Guard(ShowShortcutsDialogAsync);

    /// <summary>
    /// Editor for every command's keys: a command can have several keys or none. Stored as overrides over the
    /// catalog defaults, so a command added in a later version arrives with its own default key.
    /// </summary>
    internal async Task ShowShortcutsDialogAsync()
    {
        var dialog = new FormDialog(Localization.Strings.T("Shortcuts.Title"), 680);
        var resolved = ShortcutMap.Resolve(_settings.Shortcuts);
        var pending = ShortcutMap.Commands.ToDictionary(c => c.Id, c => resolved[c.Id].ToList(), StringComparer.Ordinal);
        var keyPanels = new Dictionary<string, WrapPanel>(StringComparer.Ordinal);
        var resetButtons = new Dictionary<string, AButton>(StringComparer.Ordinal);
        var rowsById = new Dictionary<string, Control>(StringComparer.Ordinal);
        var rows = new StackPanel { Spacing = 2 };
        var status = new TextBlock { Classes = { "secondary" }, FontSize = 12, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        // The command being recorded, and which of its keys is replaced (-1: a key is added).
        (string Id, int Index)? capturing = null;

        ShortcutCommand CommandOf(string id) => ShortcutMap.Commands.First(c => c.Id == id);

        void Render(string id)
        {
            var panel = keyPanels[id];
            panel.Children.Clear();
            var chords = pending[id];
            for (var i = 0; i < chords.Count; i++)
            {
                var index = i;
                var recording = capturing is { } c && c.Id == id && c.Index == index;
                var cap = new AButton
                {
                    Content = recording ? Localization.Strings.T("Shortcuts.Capturing") : chords[i].ToString(),
                    ButtonType = recording ? AButtonType.Primary : AButtonType.Default,
                    SizeType = AtomUI.CustomizableSizeType.Small,
                    Margin = new Thickness(0, 0, 0, 2)
                };
                ToolTip.SetTip(cap, Localization.Strings.T("Shortcuts.Edit"));
                cap.Click += (_, _) => BeginCapture(id, index);
                var remove = new AButton
                {
                    Content = "×",
                    ButtonType = AButtonType.Text,
                    SizeType = AtomUI.CustomizableSizeType.Small,
                    Margin = new Thickness(0, 0, 6, 2)
                };
                ToolTip.SetTip(remove, Localization.Strings.T("Shortcuts.RemoveKey"));
                remove.Click += (_, _) =>
                {
                    pending[id].RemoveAt(index);
                    capturing = null;
                    Render(id);
                    status.Text = Localization.Strings.F("Shortcuts.StatusRemoved", CommandOf(id).Label);
                };
                panel.Children.Add(cap);
                panel.Children.Add(remove);
            }
            var adding = capturing is { } a && a.Id == id && a.Index < 0;
            var add = new AButton
            {
                Content = adding ? Localization.Strings.T("Shortcuts.Capturing") : chords.Count == 0 ? Localization.Strings.T("Shortcuts.AddFirst") : "+",
                ButtonType = adding ? AButtonType.Primary : AButtonType.Dashed,
                SizeType = AtomUI.CustomizableSizeType.Small,
                Margin = new Thickness(0, 0, 0, 2)
            };
            ToolTip.SetTip(add, Localization.Strings.T("Shortcuts.AddKey"));
            add.Click += (_, _) => BeginCapture(id, -1);
            panel.Children.Add(add);
            resetButtons[id].IsVisible = !chords.SequenceEqual(CommandOf(id).DefaultChords);
        }

        string? takingOver = null;
        void BeginCapture(string id, int index)
        {
            takingOver = null;
            var previous = capturing?.Id;
            capturing = (id, index);
            status.Text = Localization.Strings.F("Shortcuts.StatusCapturing", CommandOf(id).Label);
            if (previous is not null && previous != id) Render(previous);
            Render(id);
        }

        void CancelCapture()
        {
            if (capturing is not { } c) return;
            capturing = null;
            Render(c.Id);
            status.Text = Localization.Strings.T("Shortcuts.StatusCanceled");
        }

        void ResetAll()
        {
            capturing = null;
            foreach (var command in ShortcutMap.Commands)
            {
                pending[command.Id] = command.DefaultChords.ToList();
                Render(command.Id);
            }
            status.Text = Localization.Strings.T("Shortcuts.StatusReset");
        }

        var filter = new AtomUI.Desktop.Controls.LineEdit
        {
            PlaceholderText = Localization.Strings.T("Shortcuts.Filter"),
            Margin = new Thickness(0, 0, 12, 6)
        };
        filter.TextChanged += (_, _) =>
        {
            var text = filter.Text?.Trim() ?? "";
            foreach (var command in ShortcutMap.Commands)
                rowsById[command.Id].IsVisible = text.Length == 0
                    || command.Label.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || command.Id.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || pending[command.Id].Any(chord => chord.ToString().Contains(text, StringComparison.OrdinalIgnoreCase));
        };
        dialog.Add(filter);

        foreach (var command in ShortcutMap.Commands)
        {
            var id = command.Id;
            var label = new TextBlock { Text = command.Label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            var keys = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var reset = new AButton { Content = "↺", ButtonType = AButtonType.Text, SizeType = AtomUI.CustomizableSizeType.Small, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(reset, Localization.Strings.F("Shortcuts.ResetOne", command.DefaultGesture));
            reset.Click += (_, _) =>
            {
                capturing = null;
                var defaults = CommandOf(id).DefaultChords;
                var users = ShortcutMap.Commands.Where(c => c.Id != id && pending[c.Id].Any(defaults.Contains)).ToList();
                if (users.Count > 0 && takingOver != id)
                {
                    // The same rule as while recording: a key does one thing. A second click takes it over.
                    takingOver = id;
                    status.Text = Localization.Strings.F("Shortcuts.ResetConflict", string.Join(", ", users.Select(c => c.Label)), CommandOf(id).DefaultGesture);
                    return;
                }
                takingOver = null;
                foreach (var other in users)
                {
                    pending[other.Id].RemoveAll(defaults.Contains);
                    Render(other.Id);
                }
                pending[id] = CommandOf(id).DefaultChords.ToList();
                Render(id);
                status.Text = Localization.Strings.F("Shortcuts.StatusUpdated", CommandOf(id).Label, CommandOf(id).DefaultGesture);
            };
            keyPanels[id] = keys;
            resetButtons[id] = reset;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*,Auto"), Margin = new Thickness(0, 2, 12, 2) };
            row.Children.Add(label);
            Grid.SetColumn(keys, 1); row.Children.Add(keys);
            Grid.SetColumn(reset, 2); row.Children.Add(reset);
            rows.Children.Add(row);
            rowsById[id] = row;
            Render(id);
        }

        dialog.Add(new ScrollViewer { Content = rows, MaxHeight = 440, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        dialog.Add(status);
        dialog.Note(Localization.Strings.T("Shortcuts.Note"));
        var resetAll = new AButton
        {
            Content = Localization.Strings.T("Shortcuts.ResetDefaults"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        resetAll.Click += (_, _) => ResetAll();
        dialog.Add(resetAll);

        dialog.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (capturing is not { } target) return;
            e.Handled = true;
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) { CancelCapture(); return; }
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
                return;
            var chord = new KeyChord(e.Key, e.KeyModifiers);
            // A key does one thing: the window would run whichever command it met first.
            if (ShortcutMap.Commands.FirstOrDefault(c => c.Id != target.Id && pending[c.Id].Contains(chord)) is { } conflict)
            {
                status.Text = Localization.Strings.F("Shortcuts.StatusConflict", conflict.Label, chord.ToString());
                return;
            }
            var list = pending[target.Id];
            if (target.Index >= 0 && target.Index < list.Count) list[target.Index] = chord;
            else if (!list.Contains(chord)) list.Add(chord);
            // Recording the key a command already has under another index leaves one copy of it.
            for (var i = list.Count - 1; i >= 0; i--)
                if (list[i] == chord && list.IndexOf(chord) != i) list.RemoveAt(i);
            capturing = null;
            Render(target.Id);
            status.Text = Localization.Strings.F("Shortcuts.StatusUpdated", CommandOf(target.Id).Label, chord.ToString());
        }, RoutingStrategies.Tunnel);

        dialog.EscapeHook = () =>
        {
            if (capturing is null) return false;
            CancelCapture();
            return true;
        };
        var opened = SettingsMerge.Clone(_settings);
        dialog.Actions(async () =>
        {
            var updated = System.Text.Json.JsonSerializer.Deserialize(
                System.Text.Json.JsonSerializer.Serialize(_settings, DesktopJsonContext.Instance.AppSettings),
                DesktopJsonContext.Instance.AppSettings)!;
            updated.Shortcuts = ShortcutMap.Compact(pending.ToDictionary(p => p.Key, p => ShortcutMap.FormatChords(p.Value), StringComparer.Ordinal));
            SaveSettingsEdit(opened, updated);
            // Pane headers and the exited-pane hint show keys too.
            await RenderWorkspaceAsync();
        });

        await dialog.ShowDialog<bool>(this);
    }
}
