using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TermFold.Data;
using Serilog;

namespace TermFold.Desktop.Controls;

/// <summary>Lightweight SFTP browser backed by the system sftp/ssh clients.</summary>
internal sealed partial class SftpSidebarPanel : UserControl
{
    private readonly LineEdit _pathInput;
    private readonly StackPanel _list;
    private readonly TextBlock _status;
    private readonly TextBlock _metricsText;
    private readonly CheckBox _metricsCheck;
    private string _hostSpec = "";
    private string _remotePath = ".";
    private bool _loading;

    public event Action? Closed;

    public SftpSidebarPanel()
    {
        AvaloniaXamlLoader.Load(this);
        _pathInput = this.FindControl<LineEdit>("PathInput")!;
        _list = this.FindControl<StackPanel>("ListPanel")!;
        _status = this.FindControl<TextBlock>("StatusText")!;
        _metricsText = this.FindControl<TextBlock>("MetricsText")!;
        _metricsCheck = this.FindControl<CheckBox>("MetricsCheck")!;
        _metricsCheck.IsCheckedChanged += (_, _) => MetricsChanged(this, new RoutedEventArgs());
        _pathInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await LoadAsync(_pathInput.Text ?? "."); }
        };
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = e.DataTransfer.TryGetFiles() is { Length: > 0 } ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            var files = e.DataTransfer.TryGetFiles();
            if (files is null || files.Length == 0) return;
            e.Handled = true;
            await UploadFilesAsync(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToArray());
        });
    }

    public void Open(string hostSpec)
    {
        if (string.Equals(_hostSpec, hostSpec, StringComparison.Ordinal) && _list.Children.Count > 0) return;
        if (!string.Equals(_hostSpec, hostSpec, StringComparison.Ordinal))
        {
            _hostSpec = hostSpec;
            _remotePath = ".";
            _metricsText.Text = "";
        }
        _ = LoadAsync(_remotePath);
    }

    public async Task LoadAsync(string remotePath)
    {
        if (_loading || string.IsNullOrWhiteSpace(_hostSpec)) return;
        _loading = true;
        _remotePath = string.IsNullOrWhiteSpace(remotePath) ? "." : remotePath.Trim();
        _pathInput.Text = _remotePath;
        _status.Text = Localization.Strings.T("Sftp.Loading");
        try
        {
            var entries = await SftpService.ListAsync(_hostSpec, _remotePath);
            RenderEntries(entries);
            _status.Text = entries.Count == 0 ? Localization.Strings.T("Sftp.Empty") : "";
        }
        catch (Exception ex)
        {
            _status.Text = Localization.Strings.F("Sftp.Failed", ex.Message);
            _list.Children.Clear();
        }
        finally { _loading = false; }
    }

    private void RenderEntries(IReadOnlyList<SftpEntry> entries)
    {
        _list.Children.Clear();
        if (_remotePath is not ("." or "/"))
        {
            _list.Children.Add(BuildRow(new SftpEntry("..", true, 0, ""), parent: true));
        }
        foreach (var entry in entries)
        {
            var row = BuildRow(entry, parent: false);
            _list.Children.Add(row);
        }
    }

    private Border BuildRow(SftpEntry entry, bool parent)
    {
        var border = new Border { Padding = new Thickness(6, 4), CornerRadius = new CornerRadius(6) };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(new PathIcon
        {
            Data = Geometry.Parse(entry.IsDirectory ? "M2 4 L8 4 L10 6 L18 6 L18 16 L2 16 Z" : "M4 2 H12 L16 6 V18 H4 Z"),
            Width = 14, Height = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.Parse(entry.IsDirectory ? "#E5C07B" : "#8B949E"))
        });
        var name = new TextBlock
        {
            Text = entry.Name, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        if (!entry.IsDirectory && !parent)
        {
            var size = new TextBlock
            {
                Text = FormatSize(entry.Size), Classes = { "secondary", "status" },
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(size, 2);
            grid.Children.Add(size);
        }
        border.Child = grid;
        border.PointerPressed += async (_, e) =>
        {
            if (e.GetCurrentPoint(border).Properties.IsLeftButtonPressed && entry.IsDirectory)
                await LoadAsync(parent ? ParentPath() : CombineRemote(_remotePath, entry.Name));
        };
        border.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                MenuItem("Sftp.Refresh", () => _ = LoadAsync(_remotePath)),
                MenuItem("Sftp.Download", () => _ = DownloadEntryAsync(entry))
            }
        };
        return border;
    }

    private static MenuItem MenuItem(string key, Action action)
    {
        var item = new MenuItem { Header = Localization.Strings.T(key) };
        item.Click += (_, _) => action();
        return item;
    }

    private string ParentPath()
    {
        if (_remotePath is "." or "/" or "") return "/";
        var trimmed = _remotePath.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        return index <= 0 ? "/" : trimmed[..index];
    }

    private static string CombineRemote(string directory, string name) =>
        directory is "." or "" ? name : directory.TrimEnd('/') + "/" + name;

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1_048_576 => $"{bytes / 1_048_576.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} B"
    };

    private async Task DownloadEntryAsync(SftpEntry entry)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Strings.T("Sftp.Download"), SuggestedFileName = entry.Name
        });
        var local = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(local)) return;
        try
        {
            _status.Text = Localization.Strings.T("Sftp.Downloading");
            await SftpService.DownloadAsync(_hostSpec, CombineRemote(_remotePath, entry.Name), local);
            _status.Text = Localization.Strings.F("Sftp.Downloaded", local);
        }
        catch (Exception ex) { _status.Text = Localization.Strings.F("Sftp.Failed", ex.Message); }
    }

    private async Task UploadFilesAsync(string[] paths)
    {
        if (paths.Length == 0) return;
        try
        {
            _status.Text = Localization.Strings.T("Sftp.Uploading");
            foreach (var path in paths)
                await SftpService.UploadAsync(_hostSpec, path, _remotePath);
            _status.Text = Localization.Strings.T("Sftp.Uploaded");
            await LoadAsync(_remotePath);
        }
        catch (Exception ex) { _status.Text = Localization.Strings.F("Sftp.Failed", ex.Message); }
    }

    private async void GoClick(object? sender, RoutedEventArgs e) => await LoadAsync(_pathInput.Text ?? ".");
    private void CloseClick(object? sender, RoutedEventArgs e)
    {
        IsVisible = false;
        Closed?.Invoke();
    }

    private async void UploadClick(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localization.Strings.T("Sftp.UploadTip"), AllowMultiple = true
        });
        await UploadFilesAsync(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToArray());
    }

    private async void MetricsChanged(object? sender, RoutedEventArgs e)
    {
        if (_metricsCheck.IsChecked != true) { _metricsText.Text = ""; return; }
        try
        {
            var output = await SftpService.RunRemoteAsync(_hostSpec, "cat /proc/loadavg; free -m");
            _metricsText.Text = SftpService.SummarizeMetrics(output);
        }
        catch (Exception ex) { _metricsText.Text = ex.Message; }
    }
}
