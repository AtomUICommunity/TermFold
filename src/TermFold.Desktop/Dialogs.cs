using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace TermFold.Desktop;

/// <summary>
/// A reusable vertical AtomUI <see cref="Form" /> section with trailing non-form controls, shared by
/// <see cref="FormDialog" /> and tabbed pages inside a dialog.
/// </summary>
internal sealed class FormSection
{
    public Form Fields { get; } = new()
    {
        FormLayout = FormLayout.Vertical, IsShowColon = false, RequiredMark = FormRequiredMark.Hidden
    };
    private readonly StackPanel _extraContent = new() { Spacing = 10 };
    public Control Root { get; }

    public FormSection()
    {
        Fields.IsVisible = false;
        Root = new StackPanel { Spacing = 12, Children = { Fields, _extraContent } };
    }

    /// <summary>Adds any control as its own row of the form.</summary>
    public T Add<T>(T content) where T : Control
    {
        // AtomUI FormItem requires its Content to implement IFormItemAware; layout containers
        // (StackPanel, ScrollViewer, TabControl) go into _extraContent below the form, preserving order once started.
        if (content is IFormItemAware && _extraContent.Children.Count == 0)
        {
            Fields.IsVisible = true;
            Fields.Items.Add(new FormItem { Content = content });
        }
        else
        {
            _extraContent.Children.Add(content);
        }
        return content;
    }

    /// <summary>A labelled text field; <paramref name="multiline" /> gives a growing <see cref="TextArea" />.</summary>
    public TextBox Text(string label, string? value = null, string? hint = null, bool multiline = false)
    {
        TextBox input = multiline
            ? new TextArea { Text = value ?? "", PlaceholderText = hint, MinLines = 3, MaxLines = 8, IsAutoSize = true }
            : new LineEdit { Text = value ?? "", PlaceholderText = hint };
        Fields.Items.Add(new FormItem { LabelText = label, Content = input });
        return input;
    }

    public LineEdit Path(string label, string? value, string? hint, Window owner, bool folder)
    {
        var input = new LineEdit { Text = value ?? "", PlaceholderText = hint };
        var browse = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.FolderOpenOutlined)
        };
        browse.Click += async (_, _) =>
        {
            if (folder)
            {
                var picked = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = label, AllowMultiple = false });
                if (picked.Count > 0) input.Text = picked[0].Path.LocalPath;
            }
            else
            {
                var picked = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = label, AllowMultiple = false });
                if (picked.Count > 0) input.Text = picked[0].Path.LocalPath;
            }
        };
        input.InnerRightContent = browse;
        Fields.Items.Add(new FormItem { LabelText = label, Content = input });
        return input;
    }

    public ChoiceField Select(string label, IEnumerable<string> items, int index = 0, bool searchable = false)
    {
        var field = new ChoiceField(items, index, searchable);
        Fields.Items.Add(new FormItem { LabelText = label, Content = field.Control });
        return field;
    }

    public AtomUI.Desktop.Controls.NumericUpDown Number(string label, double value, double min, double max, double increment = 1, string format = "0")
    {
        var input = new AtomUI.Desktop.Controls.NumericUpDown
        {
            Value = (decimal)Math.Clamp(value, min, max),
            Minimum = (decimal)min,
            Maximum = (decimal)max,
            Increment = (decimal)increment,
            FormatString = format,
            ClipValueToMinMax = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 140
        };
        Fields.Items.Add(new FormItem { LabelText = label, Content = input });
        return input;
    }

    public CheckBox Check(string label, bool value) => Add(new CheckBox { Content = label, IsChecked = value });

    public void Note(string text) => Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "secondary", "status" } });
}

/// <summary>
/// A modal form window built from AtomUI parts: an <see cref="AtomUI.Desktop.Controls.Window" /> for the frame and
/// title bar (only the close caption is shown), a vertical <see cref="Form" /> for the fields and a footer with the
/// primary and secondary actions. The save callback runs before the window closes; an exception it throws keeps the
/// window open and shows its message above the buttons.
/// </summary>
internal sealed class FormDialog : Window
{
    private readonly FormSection _rootSection = new();
    public Form Fields => _rootSection.Fields;
    private AtomUI.Desktop.Controls.TabControl? _tabs;
    private readonly Border _bodyHost;
    private readonly Border _contentPadding;
    private readonly ScrollViewer _rootScroll;
    private readonly Alert _error = new() { Type = AlertType.Error, IsShowIcon = true, IsVisible = false };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
    private readonly Control _actionBar;
    /// <summary>Lets a child dialog consume Escape (for example while recording a shortcut).</summary>
    internal Func<bool>? EscapeHook;

    public FormDialog(string title, double width = 560)
    {
        Title = title;
        Width = width;
        MaxHeight = 760;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        IsMinimizeCaptionButtonVisible = false;
        IsMaximizeCaptionButtonVisible = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape)
            {
                return;
            }
            e.Handled = true;
            if (EscapeHook?.Invoke() == true)
            {
                return;
            }
            Close(false);
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => this.GetLogicalDescendants().OfType<TextBox>().FirstOrDefault()?.Focus();

        // The footer sits outside the scroll area so Save/Reset stay visible in long forms.
        _actionBar = new StackPanel
        {
            Name = "DialogActionBar", IsVisible = false, Spacing = 8, Margin = new Thickness(24, 0, 24, 16),
            Children = { new Separator(), _error, _actions }
        };
        var shell = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        _contentPadding = new Border { Padding = new Thickness(24, 12, 24, 8), Child = _rootSection.Root };
        _rootScroll = new ScrollViewer
        {
            Content = _contentPadding,
            MaxHeight = 680
        };
        _bodyHost = new Border { Child = _rootScroll };
        shell.Children.Add(_bodyHost);
        Grid.SetRow(_actionBar, 1);
        shell.Children.Add(_actionBar);
        Content = shell;
    }

    public FormSection AddTab(string header)
    {
        if (_tabs is null)
        {
            _tabs = new AtomUI.Desktop.Controls.TabControl();
            _rootSection.Add(_tabs);
            // Keep the tab header strip pinned at the top; each tab's body scrolls independently.
            _rootScroll.Content = null;
            _contentPadding.Padding = new Thickness(24, 0, 24, 8);
            _bodyHost.Child = _contentPadding;
        }
        var section = new FormSection();
        _tabs.Items.Add(new AtomUI.Desktop.Controls.TabItem
        {
            Header = header,
            Content = new ScrollViewer
            {
                MaxHeight = 560,
                Content = new Border { Padding = new Thickness(0, 8, 12, 4), Child = section.Root }
            }
        });
        return section;
    }

    /// <summary>Adds any control as its own row of the form.</summary>
    public T Add<T>(T content) where T : Control => _rootSection.Add(content);

    /// <summary>A labelled text field; <paramref name="multiline" /> gives a growing <see cref="TextArea" />.</summary>
    public TextBox Text(string label, string? value = null, string? hint = null, bool multiline = false) => _rootSection.Text(label, value, hint, multiline);

    public LineEdit Path(string label, string? value, string? hint, Window owner, bool folder) => _rootSection.Path(label, value, hint, owner, folder);

    public ChoiceField Select(string label, IEnumerable<string> items, int index = 0) => _rootSection.Select(label, items, index);

    public AtomUI.Desktop.Controls.NumericUpDown Number(string label, double value, double min, double max, double increment = 1, string format = "0") =>
        _rootSection.Number(label, value, min, max, increment, format);

    public CheckBox Check(string label, bool value) => _rootSection.Check(label, value);

    public void Note(string text) => _rootSection.Note(text);

    public void Actions(Func<Task> save, string? label = null, Func<Task>? reset = null)
    {
        _actions.Children.Clear();
        if (reset is not null)
        {
            var resetButton = new Button { Content = Localization.Strings.T("Dialog.Reset") };
            resetButton.Click += async (_, _) =>
            {
                resetButton.IsEnabled = false;
                try
                {
                    await reset();
                    _error.IsVisible = false;
                }
                catch (Exception ex)
                {
                    ShowError(ex);
                }
                finally
                {
                    resetButton.IsEnabled = true;
                }
            };
            _actions.Children.Add(resetButton);
        }
        var cancel = new Button { Content = Localization.Strings.T("Dialog.Cancel") };
        cancel.Click += (_, _) => Close(false);
        var ok = new Button { Content = label ?? Localization.Strings.T("Dialog.Save"), ButtonType = ButtonType.Primary, IsDefault = true };
        ok.Click += async (_, _) =>
        {
            ok.IsLoading = true;
            try
            {
                await save();
                Close(true);
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                ok.IsLoading = false;
            }
        };
        _actions.Children.Add(cancel);
        _actions.Children.Add(ok);
        _actionBar.IsVisible = true;
    }

    private void ShowError(Exception ex)
    {
        _error.Message = Localization.Strings.FormatError(ex);
        _error.IsVisible = true;
    }

    public static Dictionary<string,string> ParseEnvironment(string? text)
    {
        var env = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim(); if (line.StartsWith('#') || line.Length == 0) { continue; }
            var split = line.IndexOf('='); if (split <= 0) { throw new ArgumentException(Localization.Strings.T("Dialog.EnvFormatErr")); }
            env[line[..split].Trim()] = line[(split+1)..];
        }
        return env;
    }
    public static string FormatEnvironment(IEnumerable<KeyValuePair<string,string>> env) => string.Join("\n", env.Select(x => $"{x.Key}={x.Value}"));
    public static List<string> ParseArguments(string? value)
    {
        // A JSON array preserves spaces and quoting without passing through a shell.
        if (string.IsNullOrWhiteSpace(value)) { return []; }
        return System.Text.Json.JsonSerializer.Deserialize(value, DesktopJsonContext.Instance.ListString) ?? [];
    }
}

/// <summary>
/// A single-choice <see cref="AtomUI.Desktop.Controls.Select" /> over a fixed list of labels, addressed by index the
/// way the settings code stores its choices.
/// </summary>
internal sealed class ChoiceField
{
    private readonly SelectOption[] _options;

    public ChoiceField(IEnumerable<string> labels, int index, bool searchable = false)
    {
        _options = labels.Select(label => new SelectOption { Header = label }).ToArray();
        Control = new AtomUI.Desktop.Controls.Select
        {
            OptionsSource = _options,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsFilterEnabled = searchable
        };
        SelectedIndex = index;
        Control.SelectionChanged += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public AtomUI.Desktop.Controls.Select Control { get; }
    public string? SelectedText => Control.SelectedOption is SelectOption option ? option.Header?.ToString() : null;

    public int SelectedIndex
    {
        get => Control.SelectedOption is SelectOption option ? Array.IndexOf(_options, option) : -1;
        set => Control.SelectedOption = value >= 0 && value < _options.Length ? _options[value] : null;
    }

    public event EventHandler? SelectionChanged;
}
