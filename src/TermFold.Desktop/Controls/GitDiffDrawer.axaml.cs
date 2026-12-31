using System.Diagnostics;
using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using TermFold.Data;

namespace TermFold.Desktop.Controls;

/// <summary>Right-side non-layout-shifting drawer for reviewing working-tree changes.</summary>
internal sealed partial class GitDiffDrawer : UserControl
{
    internal sealed record FileRow(string Path, bool Staged, bool Untracked, string StatusLabel);

    private readonly StackPanel _fileList;
    private readonly StackPanel _diffPanel;
    private readonly TextBlock _branchText;
    private readonly TextBlock _diffTitle;
    private readonly TextBlock _statusMessage;
    private readonly LineEdit _commitInput;
    private readonly Button _pinButton;
    private readonly Button _openExternalButton;
    private readonly Button _copyPathButton;
    private readonly Button _copyDiffButton;
    private IReadOnlyList<GitStatusEntry> _entries = [];
    private string? _branch;
    private string? _root;
    private bool _committing;
    private readonly Button _commitButton;
    private string? _selectedPath;
    private bool _selectedStaged;
    private GitCommandResult? _currentDiff;
    private bool _pinned;
    private readonly List<(Border Row, string Path, bool Staged)> _rows = [];

    public event Func<string, bool, Task>? FileSelected;
    public event Func<string, Task>? StageRequested;
    public event Func<string, Task>? UnstageRequested;
    public event Func<string, Task>? CommitRequested;
    public event Func<string, Task>? SendPathRequested;
    public event Func<string, Task>? SendDiffRequested;
    public event Action? CancelCommitRequested;
    public event Action? Closed;

    public bool IsPinned => _pinned;

    public GitDiffDrawer()
    {
        AvaloniaXamlLoader.Load(this);
        _fileList = this.FindControl<StackPanel>("FileListPanel")!;
        _diffPanel = this.FindControl<StackPanel>("DiffPanel")!;
        _branchText = this.FindControl<TextBlock>("BranchText")!;
        _diffTitle = this.FindControl<TextBlock>("DiffTitle")!;
        _statusMessage = this.FindControl<TextBlock>("StatusMessage")!;
        _commitInput = this.FindControl<LineEdit>("CommitInput")!;
        _commitButton = this.FindControl<Button>("CommitButton")!;
        _pinButton = this.FindControl<Button>("PinButton")!;
        _openExternalButton = this.FindControl<Button>("OpenExternalButton")!;
        _copyPathButton = this.FindControl<Button>("CopyPathButton")!;
        _copyDiffButton = this.FindControl<Button>("CopyDiffButton")!;
        _commitInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; await SubmitCommitAsync(); }
        };
        AddHandler(Avalonia.Input.InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; CloseClick(this, new RoutedEventArgs()); }
        }, RoutingStrategies.Tunnel);
        _copyPathButton.IsEnabled = false;
        _copyDiffButton.IsEnabled = false;
        _openExternalButton.IsVisible = false;
    }

    public static IReadOnlyList<FileRow> BuildRows(IReadOnlyList<GitStatusEntry> entries)
    {
        var rows = new List<FileRow>();
        foreach (var entry in entries)
        {
            if (entry.IndexStatus == '?' && entry.WorkTreeStatus == '?')
            {
                rows.Add(new FileRow(entry.Path, false, true, "U"));
                continue;
            }
            if (entry.IndexStatus is not (' ' or '?'))
                rows.Add(new FileRow(entry.Path, true, false, entry.IndexStatus.ToString()));
            if (entry.WorkTreeStatus is not (' ' or '?'))
                rows.Add(new FileRow(entry.Path, false, false, entry.WorkTreeStatus.ToString()));
        }
        return rows;
    }

    public void SetStatus(string? branch, IReadOnlyList<GitStatusEntry> entries, string? root = null)
    {
        _branch = branch;
        _entries = entries;
        _root = root;
        _branchText.Text = root is null ? ""
            : $"{System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root))} · " + (string.IsNullOrWhiteSpace(branch)
                ? Localization.Strings.T("Git.UnknownBranch")
                : Localization.Strings.F("GitDiff.BranchFmt", branch));
        ToolTip.SetTip(_branchText, root);
        _commitButton.IsEnabled = _committing || root is not null;
        RebuildRows();
    }

    public void SetStatusMessage(string? message, bool error = false)
    {
        _statusMessage.Text = message ?? "";
        if (error) _statusMessage.Classes.Add("error");
        else _statusMessage.Classes.Remove("error");
        _statusMessage.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    public void SetDiff(string path, bool staged, GitCommandResult result)
    {
        _selectedPath = path;
        _selectedStaged = staged;
        _currentDiff = result;
        _diffTitle.Text = path;
        _copyPathButton.IsEnabled = true;
        _copyDiffButton.IsEnabled = result.Succeeded && !string.IsNullOrEmpty(result.Output);
        _openExternalButton.IsVisible = result.Truncated;
        UpdateSelection();
        RenderDiff(result);
    }

    public void ClearDiff()
    {
        _selectedPath = null;
        _selectedStaged = false;
        _currentDiff = null;
        _diffTitle.Text = "";
        _copyPathButton.IsEnabled = false;
        _copyDiffButton.IsEnabled = false;
        _openExternalButton.IsVisible = false;
        UpdateSelection();
        RenderDiff(null);
    }

    public void RefreshLocalization()
    {
        SetStatus(_branch, _entries, _root);
        SetCommitting(_committing);
        if (_selectedPath is { } path && _currentDiff is { } diff) SetDiff(path, _selectedStaged, diff);
    }

    private void RebuildRows()
    {
        _fileList.Children.Clear();
        _rows.Clear();
        if (_root is null)
        {
            return;
        }
        var rows = BuildRows(_entries);
        if (rows.Count == 0)
        {
            _fileList.Children.Add(new TextBlock
            {
                Text = Localization.Strings.T("GitDiff.NoChanges"),
                Classes = { "secondary" },
                Margin = new Thickness(6, 8)
            });
            return;
        }
        foreach (var row in rows)
        {
            var border = new Border { Classes = { "file-row" } };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
            var select = new Button
            {
                ButtonType = ButtonType.Text,
                SizeType = CustomizableSizeType.Small,
                Background = Brushes.Transparent,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 0)
            };
            var text = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 5 };
            var badge = new TextBlock
            {
                Text = row.StatusLabel,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(row.Untracked ? Color.Parse("#8B949E")
                    : row.Staged ? Color.Parse("#3FB950") : Color.Parse("#E06C75"))
            };
            var kind = new TextBlock
            {
                Text = row.Untracked ? Localization.Strings.T("GitDiff.Untracked")
                    : row.Staged ? Localization.Strings.T("GitDiff.Staged") : Localization.Strings.T("GitDiff.Unstaged"),
                Classes = { "secondary", "status" },
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            var name = new TextBlock
            {
                Text = row.Path,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            text.Children.Add(badge);
            text.Children.Add(kind);
            text.Children.Add(name);
            select.Content = text;
            select.Click += async (_, _) =>
            {
                _selectedPath = row.Path;
                _selectedStaged = row.Staged;
                UpdateSelection();
                if (FileSelected is not null) await FileSelected(row.Path, row.Staged);
            };
            grid.Children.Add(select);
            {
                var action = new Button
                {
                    Content = Localization.Strings.T(row.Staged ? "GitDiff.UnstageBtn" : "GitDiff.StageBtn"),
                    ButtonType = ButtonType.Text,
                    SizeType = CustomizableSizeType.Small,
                    Padding = new Thickness(4, 0),
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                };
                Grid.SetColumn(action, 1);
                action.Click += async (_, _) =>
                {
                    if (row.Staged) { if (UnstageRequested is not null) await UnstageRequested(row.Path); }
                    else if (StageRequested is not null) await StageRequested(row.Path);
                };
                grid.Children.Add(action);
            }
            border.Child = grid;
            _fileList.Children.Add(border);
            _rows.Add((border, row.Path, row.Staged));
        }
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        foreach (var (row, path, staged) in _rows)
        {
            if (path == _selectedPath && staged == _selectedStaged) row.Classes.Add("selected");
            else row.Classes.Remove("selected");
        }
    }

    private void RenderDiff(GitCommandResult? result)
    {
        _diffPanel.Children.Clear();
        if (result is null) return;
        var isLight = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;
        var errColor = isLight ? Color.Parse("#CF222E") : Color.Parse("#F85149");
        var addColor = isLight ? Color.Parse("#1A7F37") : Color.Parse("#3FB950");
        var hunkColor = isLight ? Color.Parse("#57606A") : Color.Parse("#8B949E");
        var textColor = isLight ? Color.Parse("#1F2328") : Color.Parse("#C9D1D9");
        var warnColor = isLight ? Color.Parse("#9A6700") : Color.Parse("#E5C07B");
        if (!result.Succeeded)
        {
            _diffPanel.Children.Add(DiffLine(string.IsNullOrWhiteSpace(result.Error)
                ? Localization.Strings.T("GitDiff.LoadFailed") : result.Error!, errColor));
            return;
        }
        if (string.IsNullOrEmpty(result.Output))
        {
            _diffPanel.Children.Add(DiffLine(Localization.Strings.T("GitDiff.EmptyDiff"), hunkColor));
        }
        else
        {
            foreach (var line in result.Output.Replace("\r\n", "\n").Split('\n'))
            {
                var color = line.StartsWith('+') ? addColor
                    : line.StartsWith('-') ? errColor
                    : line.StartsWith("@@") ? hunkColor
                    : textColor;
                _diffPanel.Children.Add(DiffLine(line, color));
            }
        }
        if (result.Truncated)
            _diffPanel.Children.Add(DiffLine(Localization.Strings.T("GitDiff.Truncated"), warnColor));
    }

    private static TextBlock DiffLine(string text, Color color) => new()
    {
        Text = text,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
        FontSize = 12,
        Foreground = new SolidColorBrush(color),
        TextWrapping = TextWrapping.NoWrap
    };

    private async void CommitClick(object? sender, RoutedEventArgs e)
    {
        if (_committing)
        {
            CancelCommitRequested?.Invoke();
        }
        else
        {
            await SubmitCommitAsync();
        }
    }

    public void SetCommitting(bool committing)
    {
        _committing = committing;
        _commitButton.Content = Localization.Strings.T(committing ? "Dialog.Cancel" : "GitDiff.CommitBtn");
        _commitButton.ButtonType = committing ? ButtonType.Default : ButtonType.Primary;
        _commitButton.IsEnabled = committing || _root is not null;
        _commitInput.IsReadOnly = committing;
    }

    public string CommitMessage { get => _commitInput.Text ?? ""; set => _commitInput.Text = value; }

    private async Task SubmitCommitAsync()
    {
        if (_committing || _root is null)
        {
            return;
        }
        var message = (_commitInput.Text ?? "").Trim();
        if (message.Length == 0)
        {
            SetStatusMessage(Localization.Strings.T("GitDiff.CommitMessageRequired"), true);
            return;
        }
        if (CommitRequested is not null) await CommitRequested(message);
    }

    public void ClearCommitInput() => _commitInput.Text = "";

    private async void CopyPathClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedPath is not null && SendPathRequested is not null)
        {
            await SendPathRequested(_selectedPath);
            if (!IsPinned) CloseClick(this, new RoutedEventArgs());
        }
    }

    private async void CopyDiffClick(object? sender, RoutedEventArgs e)
    {
        if (_currentDiff is { Output.Length: > 0 } diff && SendDiffRequested is not null)
        {
            await SendDiffRequested(diff.Output);
            if (!IsPinned) CloseClick(this, new RoutedEventArgs());
        }
    }

    private void OpenExternalClick(object? sender, RoutedEventArgs e)
    {
        if (_currentDiff is not { } diff) return;
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"termfold-diff-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.patch");
            File.WriteAllText(path, diff.Output);
            var info = OperatingSystem.IsWindows()
                ? new ProcessStartInfo(path) { UseShellExecute = true }
                : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { path }, UseShellExecute = false };
            Process.Start(info);
        }
        catch (Exception ex) { SetStatusMessage(ex.Message, true); }
    }

    private void PinClick(object? sender, RoutedEventArgs e)
    {
        _pinned = !_pinned;
        _pinButton.ButtonType = _pinned ? ButtonType.Primary : ButtonType.Text;
    }

    private void CloseClick(object? sender, RoutedEventArgs e)
    {
        IsVisible = false;
        Closed?.Invoke();
    }
}
