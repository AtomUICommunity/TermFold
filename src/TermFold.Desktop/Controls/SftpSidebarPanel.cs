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
    private readonly ScrollViewer _listScroll;
    private readonly StackPanel _list;
    private readonly TextBlock _status;
    private readonly StackPanel _metricsBox;
    private readonly Border _cpuBarFill;
    private readonly Border _memBarFill;
    private readonly TextBlock _cpuValueText;
    private readonly TextBlock _memValueText;
    private readonly CheckBox _metricsCheck;
    private readonly AtomUI.Desktop.Controls.Button _downloadButton;
    private readonly AtomUI.Desktop.Controls.Button _revealButton;
    private readonly Avalonia.Threading.DispatcherTimer _metricsTimer;
    private bool _metricsLoading;
    internal bool MetricsRunning => _metricsTimer.IsEnabled;
    private SftpEntry? _selectedEntry;
    private Border? _selectedBorder;
    private readonly List<(SftpEntry Entry, bool IsParent, Border Row)> _rows = new();
    private int _selectedIndex = -1;
    private string? _lastDownloadDir;
    private string? _lastDownloadedPath;
    private readonly SftpNavigation _navigation = new();
    private readonly SftpMetricsPolicy _metrics = new();
    private readonly TextBlock _targetText;
    private readonly Button _uploadButton;
    private readonly Button _retryMetricsButton;
    internal SftpTarget Target => _navigation.Target;
    private string _hostSpec => Target.HostSpec;
    private string _remotePath => Target.Directory;
    // Edits outlive the visible listing: the panel hides or changes host whenever another pane gets focus.
    private readonly Dictionary<(string HostSpec, string RemotePath), SftpTempFileSync> _editSyncs = new();

    public event Action? Closed;
    public event Func<Task>? SyncDirectoryRequested;
    /// <summary>Raised with a message for the user, because the panel may be hidden or show another host.</summary>
    public event Action<string>? EditSyncFailed;

    public SftpSidebarPanel()
    {
        AvaloniaXamlLoader.Load(this);
        _pathInput = this.FindControl<LineEdit>("PathInput")!;
        _listScroll = this.FindControl<ScrollViewer>("ListScroll")!;
        _list = this.FindControl<StackPanel>("ListPanel")!;
        _status = this.FindControl<TextBlock>("StatusText")!;
        _metricsBox = this.FindControl<StackPanel>("MetricsBox")!;
        _cpuBarFill = this.FindControl<Border>("CpuBarFill")!;
        _memBarFill = this.FindControl<Border>("MemBarFill")!;
        _cpuValueText = this.FindControl<TextBlock>("CpuValueText")!;
        _memValueText = this.FindControl<TextBlock>("MemValueText")!;
        _metricsCheck = this.FindControl<CheckBox>("MetricsCheck")!;
        _downloadButton = this.FindControl<AtomUI.Desktop.Controls.Button>("DownloadButton")!;
        _revealButton = this.FindControl<AtomUI.Desktop.Controls.Button>("RevealButton")!;
        _targetText = this.FindControl<TextBlock>("TargetText")!;
        _uploadButton = this.FindControl<Button>("UploadButton")!;
        _retryMetricsButton = this.FindControl<Button>("RetryMetricsButton")!;
        _uploadButton.IsEnabled = false;
        _metricsTimer = new Avalonia.Threading.DispatcherTimer { Interval = SftpMetricsPolicy.Interval };
        _metricsTimer.Tick += async (_, _) => await RefreshMetricsAsync();
        _metricsCheck.IsCheckedChanged += (_, _) => MetricsChanged(this, new RoutedEventArgs());
        _pathInput.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await LoadAsync(_pathInput.Text ?? ".");
                _listScroll.Focus();
            }
            else if (e.Key == Key.Down && _rows.Count > 0)
            {
                e.Handled = true;
                SelectIndex(0);
                _listScroll.Focus();
            }
        };
        _listScroll.AddHandler(KeyDownEvent, async (_, e) => await HandleListKeyDownAsync(e), Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) =>
        {
            _metricsTimer.Stop();
            StopAllEdits();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseClick(this, new RoutedEventArgs());
            }
        }, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var hasFiles = _navigation.IsReady && e.DataTransfer.TryGetFiles() is { Length: > 0 };
            e.DragEffects = hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
            if (hasFiles && Content is Border root) root.BorderBrush = new SolidColorBrush(Color.Parse("#1677FF"));
            e.Handled = true;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) =>
        {
            if (Content is Border root) root.ClearValue(Border.BorderBrushProperty);
        });
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (Content is Border root) root.ClearValue(Border.BorderBrushProperty);
            if (!_navigation.IsReady)
            {
                return;
            }
            var target = Target;
            var files = e.DataTransfer.TryGetFiles();
            if (files is null || files.Length == 0) return;
            e.Handled = true;
            await UploadFilesAsync(target, files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToArray());
        });
    }

    public void Open(string hostSpec)
    {
        var changed = _hostSpec != hostSpec;
        if (changed)
        {
            _metricsTimer.Stop();
            _cpuValueText.Text = "";
            _memValueText.Text = "";
            _cpuBarFill.Width = 0;
            _memBarFill.Width = 0;
            _ = LoadTargetAsync(hostSpec, ".");
        }
        var resume = _metricsCheck.IsChecked == true && !_metricsTimer.IsEnabled;
        if (resume)
        {
            StartMetrics();
        }
    }

    public Task LoadAsync(string remotePath) => LoadTargetAsync(_hostSpec, remotePath);

    private async Task LoadTargetAsync(string hostSpec, string remotePath)
    {
        if (string.IsNullOrWhiteSpace(hostSpec))
        {
            return;
        }
        var target = _navigation.Begin(hostSpec, remotePath);
        ClearEntries();
        _pathInput.Text = target.Directory;
        _targetText.Text = target.Label;
        ToolTip.SetTip(_targetText, target.Label);
        _status.Text = Localization.Strings.T("Sftp.Loading");
        try
        {
            var entries = await SftpService.ListAsync(target.HostSpec, target.Directory);
            if (!_navigation.Complete(target, true))
            {
                return;
            }
            RenderEntries(entries);
            _uploadButton.IsEnabled = true;
            _status.Text = entries.Count == 0 ? Localization.Strings.T("Sftp.Empty") : "";
        }
        catch (Exception ex)
        {
            if (_navigation.Complete(target, false))
            {
                _status.Text = Localization.Strings.F("Sftp.Failed", ex.Message);
                ClearEntries();
            }
        }
    }

    private void ClearEntries()
    {
        _list.Children.Clear();
        _rows.Clear();
        _selectedIndex = -1;
        _selectedEntry = null;
        _selectedBorder = null;
        _downloadButton.IsEnabled = false;
        _uploadButton.IsEnabled = false;
        _revealButton.IsVisible = false;
    }

    private void RenderEntries(IReadOnlyList<SftpEntry> entries)
    {
        if (_remotePath is not ("." or "/"))
        {
            var parentEntry = new SftpEntry("..", true, 0, "");
            var row = BuildRow(parentEntry, parent: true);
            _rows.Add((parentEntry, true, row));
            _list.Children.Add(row);
        }
        foreach (var entry in entries)
        {
            var row = BuildRow(entry, parent: false);
            _rows.Add((entry, false, row));
            _list.Children.Add(row);
        }
        if (_rows.Count > 0) SelectIndex(0);
    }

    private Border BuildRow(SftpEntry entry, bool parent)
    {
        var border = new Border { Padding = new Thickness(6, 4), CornerRadius = new CornerRadius(6), Background = Brushes.Transparent };
        border.Classes.Add("sftp-row");
        var target = Target;
        var remoteKey = CombineRemote(_remotePath, entry.Name);
        var editKey = (_hostSpec, remoteKey);
        var isSyncing = !entry.IsDirectory && !parent && _editSyncs.ContainsKey(editKey);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 6 };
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
            if (isSyncing)
            {
                var badge = new TextBlock
                {
                    Text = "⟳", Classes = { "secondary", "status" },
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTip.SetTip(badge, Localization.Strings.T("Sftp.SyncingBadgeTip"));
                Grid.SetColumn(badge, 2);
                grid.Children.Add(badge);
            }
            var size = new TextBlock
            {
                Text = FormatSize(entry.Size), Classes = { "secondary", "status" },
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(size, 3);
            grid.Children.Add(size);
        }
        border.Child = grid;
        border.PointerPressed += async (_, e) =>
        {
            if (Target != target || !e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
            {
                return;
            }
            _listScroll.Focus();
            SelectEntry(parent ? null : entry, border);
            if (entry.IsDirectory && (e.ClickCount >= 2 || parent))
            {
                await LoadAsync(parent ? ParentPath() : CombineRemote(_remotePath, entry.Name));
                _listScroll.Focus();
            }
        };
        // A menu may stay open after the row has been detached.
        MenuItem MenuItem(string key, Action action)
        {
            var item = new MenuItem { Header = Localization.Strings.T(key) };
            item.Click += (_, _) =>
            {
                if (Target == target && _navigation.IsReady)
                {
                    action();
                }
            };
            return item;
        }
        var menuItems = new List<object>
        {
            MenuItem("Sftp.Refresh", () => _ = LoadAsync(_remotePath)),
            MenuItem("Sftp.Download", () => _ = DownloadEntryAsync(entry)),
            MenuItem("Sftp.CopyRemotePath", () => _ = CopyRemotePathAsync(entry))
        };
        MenuItem? forceUpload = null;
        if (!entry.IsDirectory && !parent)
        {
            menuItems.Insert(1, MenuItem("Sftp.EditAndSync", () => _ = EditAndSyncEntryAsync(entry)));
            if (isSyncing)
            {
                forceUpload = MenuItem("Sftp.ForceUpload", () => _ = ForceUploadAsync(editKey, entry.Name));
                menuItems.Add(forceUpload);
                menuItems.Add(MenuItem("Sftp.StopEditSync", () => StopEditSync(editKey)));
            }
        }
        border.ContextMenu = new ContextMenu { ItemsSource = menuItems.ToArray() };
        if (forceUpload is not null)
        {
            border.ContextMenu.Opening += (_, _) =>
                forceUpload.IsVisible = _editSyncs.TryGetValue(editKey, out var sync) && sync.LastError is not null;
        }
        return border;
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
        var target = Target;
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(_lastDownloadDir) && Directory.Exists(_lastDownloadDir))
        {
            try { startFolder = await top.StorageProvider.TryGetFolderFromPathAsync(_lastDownloadDir); } catch { }
        }
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localization.Strings.T("Sftp.Download"),
            SuggestedFileName = entry.Name,
            SuggestedStartLocation = startFolder
        });
        var local = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(local)) return;
        _lastDownloadDir = Path.GetDirectoryName(local);
        try
        {
            if (Target == target)
            {
                _revealButton.IsVisible = false;
                _status.Text = $"{Localization.Strings.T("Sftp.Downloading")} -> {local}";
            }
            var progress = new Progress<(long Bytes, double BytesPerSec)>(p =>
            {
                if (target != Target)
                {
                    return;
                }
                _status.Text = $"{Localization.Strings.T("Sftp.Downloading")} ({FormatSize(p.Bytes)} · {FormatSize((long)p.BytesPerSec)}/s) -> {local}";
            });
            await SftpService.DownloadWithProgressAsync(target.HostSpec, target.PathFor(entry.Name), local, progress);
            if (target != Target)
            {
                return;
            }
            var finalSize = File.Exists(local) ? new FileInfo(local).Length : entry.Size;
            _lastDownloadedPath = local;
            _revealButton.IsVisible = true;
            _status.Text = $"{Localization.Strings.F("Sftp.Downloaded", local)} ({FormatSize(finalSize)})";
        }
        catch (Exception ex)
        {
            ReportTransferFailure(target, ex);
        }
    }

    private async Task CopyRemotePathAsync(SftpEntry entry)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is null) return;
        var target = Target;
        var remote = CombineRemote(target.Directory, entry.Name);
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(top.Clipboard, remote);
        if (target != Target)
        {
            return;
        }
        _revealButton.IsVisible = false;
        _status.Text = Localization.Strings.F("Sftp.CopiedPath", remote);
    }

    private void RevealClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastDownloadedPath)) return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_lastDownloadedPath}\"");
            }
            else if (OperatingSystem.IsMacOS())
            {
                System.Diagnostics.Process.Start("open", $"-R \"{_lastDownloadedPath}\"");
            }
            else
            {
                var dir = Path.GetDirectoryName(_lastDownloadedPath);
                if (!string.IsNullOrWhiteSpace(dir)) System.Diagnostics.Process.Start("xdg-open", dir);
            }
        }
        catch (Exception ex)
        {
            _status.Text = Localization.Strings.F("Sftp.Failed", ex.Message);
        }
    }

    private void SelectIndex(int index)
    {
        if (index < 0 || index >= _rows.Count) return;
        var (entry, isParent, row) = _rows[index];
        _selectedIndex = index;
        SelectEntry(isParent ? null : entry, row);
        row.BringIntoView();
    }

    private async Task HandleListKeyDownAsync(KeyEventArgs e)
    {
        if (_rows.Count == 0 && e.Key is not (Key.Left or Key.Back)) return;
        switch (e.Key)
        {
            case Key.Up:
                e.Handled = true;
                SelectIndex(_selectedIndex <= 0 ? 0 : _selectedIndex - 1);
                break;
            case Key.Down:
                e.Handled = true;
                SelectIndex(_selectedIndex < 0 ? 0 : Math.Min(_rows.Count - 1, _selectedIndex + 1));
                break;
            case Key.Left:
            case Key.Back:
                if (_remotePath is not ("." or "/"))
                {
                    e.Handled = true;
                    await LoadAsync(ParentPath());
                    _listScroll.Focus();
                }
                break;
            case Key.Right:
                if (_selectedIndex >= 0 && _selectedIndex < _rows.Count)
                {
                    var (entry, isParent, _) = _rows[_selectedIndex];
                    if (entry.IsDirectory)
                    {
                        e.Handled = true;
                        await LoadAsync(isParent ? ParentPath() : CombineRemote(_remotePath, entry.Name));
                        _listScroll.Focus();
                    }
                }
                break;
            case Key.Enter:
                if (_selectedIndex >= 0 && _selectedIndex < _rows.Count)
                {
                    e.Handled = true;
                    var (entry, isParent, _) = _rows[_selectedIndex];
                    if (entry.IsDirectory)
                    {
                        await LoadAsync(isParent ? ParentPath() : CombineRemote(_remotePath, entry.Name));
                        _listScroll.Focus();
                    }
                    else
                    {
                        await DownloadEntryAsync(entry);
                        _listScroll.Focus();
                    }
                }
                break;
            case Key.Apps:
            case Key.F10 when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                if (_selectedIndex >= 0 && _selectedIndex < _rows.Count)
                {
                    e.Handled = true;
                    _rows[_selectedIndex].Row.ContextMenu?.Open(_rows[_selectedIndex].Row);
                }
                break;
        }
    }

    private void SelectEntry(SftpEntry? entry, Border rowBorder)
    {
        if (_selectedBorder is not null) _selectedBorder.Background = Brushes.Transparent;
        _selectedEntry = entry;
        _selectedBorder = rowBorder;
        _selectedIndex = _rows.FindIndex(r => ReferenceEquals(r.Row, rowBorder));
        rowBorder.Background = new SolidColorBrush(Color.FromArgb(40, 22, 119, 255));
        _downloadButton.IsEnabled = entry is not null;
    }

    private async void DownloadClick(object? sender, RoutedEventArgs e)
    {
        if (_selectedEntry is { } entry) await DownloadEntryAsync(entry);
    }

    private void ReportTransferFailure(SftpTarget target, Exception ex)
    {
        var message = Localization.Strings.F("Sftp.Failed", ex.Message);
        if (target == Target)
        {
            _status.Text = message;
        }
        else
        {
            EditSyncFailed?.Invoke($"{target.Label} · {message}");
        }
    }

    private async Task UploadFilesAsync(SftpTarget target, string[] paths)
    {
        if (paths.Length == 0)
        {
            return;
        }
        try
        {
            if (target == Target)
            {
                _status.Text = Localization.Strings.T("Sftp.Uploading");
            }
            var sent = await target.UploadAsync(paths, ResolveUploadConflictAsync, SftpService.ListNamesAsync,
                (host, local, remote) => SftpService.UploadFileAsync(host, local, remote));
            if (Target == target)
            {
                if (sent == 0)
                {
                    _status.Text = Localization.Strings.T("Sftp.UploadSkipped");
                    return;
                }
                await LoadAsync(target.Directory);
            }
        }
        catch (Exception ex)
        {
            ReportTransferFailure(target, ex);
        }
    }

    private async Task<SftpUploadDecision> ResolveUploadConflictAsync(SftpTarget target, string name)
    {
        if (TopLevel.GetTopLevel(this) is not Window window)
        {
            return new(SftpConflictAction.Skip);
        }
        var dialog = new FormDialog(Localization.Strings.T("Sftp.ConflictTitle"), 480);
        dialog.Note(Localization.Strings.F("Sftp.ConflictDetail", target.Label, name));
        var options = dialog.Select(Localization.Strings.T("Sftp.ConflictAction"),
            [Localization.Strings.T("Sftp.Skip"), Localization.Strings.T("Sftp.Overwrite"), Localization.Strings.T("Sftp.Rename")]);
        var apply = dialog.Check(Localization.Strings.T("Sftp.ApplyAll"), false);
        dialog.Actions(() => Task.CompletedTask, Localization.Strings.T("Sftp.Continue"));
        if (!await dialog.ShowDialog<bool>(window))
        {
            return new(SftpConflictAction.Skip, true);
        }
        var action = options.SelectedIndex switch
        {
            1 => SftpConflictAction.Overwrite,
            2 => SftpConflictAction.Rename,
            _ => SftpConflictAction.Skip
        };
        return new(action, apply.IsChecked == true);
    }

    private async void GoClick(object? sender, RoutedEventArgs e) => await LoadAsync(_pathInput.Text ?? ".");
    private async void SyncDirClick(object? sender, RoutedEventArgs e)
    {
        if (SyncDirectoryRequested is not null) await SyncDirectoryRequested();
    }

    private void OpenInDefaultEditor(string path)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    private async Task EditAndSyncEntryAsync(SftpEntry entry)
    {
        if (entry.IsDirectory) return;
        if (!SftpTempFileSync.IsEditableSize(entry.Size))
        {
            _revealButton.IsVisible = false;
            _status.Text = Localization.Strings.T("Sftp.EditTooLarge");
            return;
        }
        var target = Target;
        var editKey = (target.HostSpec, RemotePath: CombineRemote(target.Directory, entry.Name));
        if (_editSyncs.TryGetValue(editKey, out var existing))
        {
            OpenInDefaultEditor(existing.LocalPath);
            return;
        }
        try
        {
            _status.Text = Localization.Strings.T("Sftp.EditDownloading");
            var sync = await SftpService.EditRemoteFileAsync(target.HostSpec, target.Directory, entry, OpenInDefaultEditor);
            sync.Synced += at => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_hostSpec == target.HostSpec && _remotePath == target.Directory)
                {
                    _status.Text = Localization.Strings.F("Sftp.AutoSynced", at.LocalDateTime.ToString("HH:mm:ss"));
                }
            });
            sync.Failed += (ex, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ReportEditFailure(editKey.HostSpec, entry.Name, ex));
            _editSyncs[editKey] = sync;
            if (target == Target)
            {
                await LoadAsync(target.Directory);
            }
        }
        catch (Exception ex)
        {
            ReportTransferFailure(target, ex);
        }
    }

    private void ReportEditFailure(string hostSpec, string name, Exception ex)
    {
        var reason = ex is SftpConflictException ? Localization.Strings.T("Sftp.RemoteChanged") : ex.Message;
        var message = Localization.Strings.F("Sftp.AutoSyncFailed", name, reason);
        if (_hostSpec == hostSpec) _status.Text = message;
        EditSyncFailed?.Invoke(message);
    }

    private async Task ForceUploadAsync((string HostSpec, string RemotePath) editKey, string name)
    {
        if (!_editSyncs.TryGetValue(editKey, out var sync)) return;
        // A successful upload reports itself through Synced.
        try { await sync.SyncNowAsync(overwriteRemote: true); }
        catch (Exception ex) { ReportEditFailure(editKey.HostSpec, name, ex); }
    }

    private async void StopEditSync((string HostSpec, string RemotePath) editKey)
    {
        if (!_editSyncs.Remove(editKey, out var sync)) return;
        var removed = sync.Stop(cleanup: true);
        if (IsVisible && !string.IsNullOrWhiteSpace(_hostSpec)) await LoadAsync(_remotePath);
        // After the reload, which clears the status line.
        _status.Text = removed
            ? Localization.Strings.T("Sftp.EditSyncStopped")
            : Localization.Strings.F("Sftp.EditSyncStoppedKept", sync.LocalPath);
    }

    private void StopAllEdits()
    {
        foreach (var sync in _editSyncs.Values)
        {
            if (!sync.Stop(cleanup: true)) Log.Warning("Kept an SFTP edit that was never uploaded: {Path}", sync.LocalPath);
        }
        _editSyncs.Clear();
    }

    public void ShowStatus(string message) => _status.Text = message;
    public void HidePanel()
    {
        _metricsTimer.Stop();
        IsVisible = false;
    }

    private void CloseClick(object? sender, RoutedEventArgs e)
    {
        HidePanel();
        Closed?.Invoke();
    }

    private async void UploadClick(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        if (!_navigation.IsReady)
        {
            return;
        }
        var target = Target;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localization.Strings.T("Sftp.UploadTip"), AllowMultiple = true
        });
        await UploadFilesAsync(target, files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToArray());
    }

    private void MetricsChanged(object? sender, RoutedEventArgs e)
    {
        if (_metricsCheck.IsChecked != true)
        {
            _metricsTimer.Stop();
            _metricsBox.IsVisible = false;
            return;
        }
        _metricsBox.IsVisible = true;
        StartMetrics();
    }

    private void RetryMetricsClick(object? sender, RoutedEventArgs e)
    {
        _metrics.Reset(_hostSpec);
        StartMetrics();
    }

    private void StartMetrics()
    {
        _retryMetricsButton.IsVisible = !_metrics.CanPoll(_hostSpec);
        if (_retryMetricsButton.IsVisible)
        {
            ShowMetricsStopped();
            return;
        }
        _metricsTimer.Start();
        _ = RefreshMetricsAsync();
    }

    private void ShowMetricsStopped()
    {
        _metricsTimer.Stop();
        _retryMetricsButton.IsVisible = true;
        _cpuBarFill.Width = _memBarFill.Width = 0;
        _memValueText.Text = "";
        _cpuValueText.Text = Localization.Strings.T(_metrics.Unsupported(_hostSpec) ? "Sftp.MetricsUnsupported" : "Sftp.MetricsStopped");
    }

    private async Task RefreshMetricsAsync()
    {
        // ssh can take longer than the timer interval; without this, slow hosts would collect ssh processes.
        if (_metricsLoading || !IsVisible || _metricsCheck.IsChecked != true || string.IsNullOrWhiteSpace(_hostSpec)) return;
        if (!_metrics.CanPoll(_hostSpec))
        {
            ShowMetricsStopped();
            return;
        }
        _metricsLoading = true;
        var hostSpec = _hostSpec;
        try
        {
            var output = await SftpService.RunRemoteAsync(hostSpec, SftpMetricsPolicy.Command);
            var supported = _metrics.Accept(hostSpec, output);
            if (_hostSpec != hostSpec)
            {
                return;
            }
            if (!supported)
            {
                ShowMetricsStopped();
                return;
            }
            var (cpuPct, loadText, memUsed, memTotal) = SftpService.ParseMetrics(output);
            var barMaxWidth = _cpuBarFill.Parent is Border track && track.Bounds.Width > 20 ? track.Bounds.Width : 120.0;
            _cpuBarFill.Width = Math.Max(4, barMaxWidth * cpuPct / 100.0);
            _cpuBarFill.Background = new SolidColorBrush(Color.Parse(cpuPct >= 80 ? "#FF4D4F" : cpuPct >= 50 ? "#FAAD14" : "#52C41A"));
            _cpuValueText.Text = $"{cpuPct}% ({loadText})";

            var memPct = memTotal > 0 ? (int)Math.Clamp(Math.Round(memUsed * 100.0 / memTotal), 0, 100) : 0;
            _memBarFill.Width = memTotal > 0 ? Math.Max(4, barMaxWidth * memPct / 100.0) : 0;
            _memBarFill.Background = new SolidColorBrush(Color.Parse(memPct >= 85 ? "#FF4D4F" : memPct >= 65 ? "#FAAD14" : "#1677FF"));
            _memValueText.Text = memTotal > 0 ? $"{memPct}% ({memUsed}/{memTotal}M)" : "--";
        }
        catch (Exception ex)
        {
            _metrics.Fail(hostSpec);
            if (_hostSpec == hostSpec)
            {
                _cpuValueText.Text = ex.Message;
                if (!_metrics.CanPoll(hostSpec))
                {
                    ShowMetricsStopped();
                }
            }
        }
        finally { _metricsLoading = false; }
    }
}
