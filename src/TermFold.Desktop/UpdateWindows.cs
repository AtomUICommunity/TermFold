using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace TermFold.Desktop;

/// <summary>
/// Shared frame of the update windows: an AtomUI window whose title bar carries the title and the close caption,
/// with a padded body and a right-aligned action row, matching <see cref="FormDialog" />.
/// </summary>
internal abstract class UpdateWindowBase : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(24, 12, 24, 20), Spacing = 14 };

    protected UpdateWindowBase(string title, double width)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        IsMinimizeCaptionButtonVisible = false;
        IsMaximizeCaptionButtonVisible = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = Body;
    }

    protected void AddActions(params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        foreach (var button in buttons)
        {
            row.Children.Add(button);
        }
        Body.Children.Add(new Separator());
        Body.Children.Add(row);
    }

    protected static Button DefaultButton(string label) => new() { Content = label };

    protected static Button PrimaryButton(string label) => new() { Content = label, ButtonType = ButtonType.Primary };
}

/// <summary>
/// Non-modal download window: closing it (X, Esc or 「后台下载」) keeps the transfer running, which is
/// why it must never be shown with ShowDialog.
/// </summary>
internal sealed class UpdateDownloadWindow : UpdateWindowBase
{
    private readonly UpdateCoordinator _coordinator;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Value = 0, IsProgressInfoVisible = false };
    private readonly TextBlock _percent = new() { FontSize = 12.5, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _detail = new() { Margin = new Thickness(10, 0, 0, 0), FontSize = 11, Classes = { "secondary" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _note = new()
    {
        Text = Localization.Strings.T("Updates.DownloadNote"),
        TextWrapping = TextWrapping.Wrap, FontSize = 11, Classes = { "secondary" }
    };
    private readonly Button _background;
    private readonly Button _cancel = DefaultButton(Localization.Strings.T("Updates.Cancel"));
    private readonly Button _install = PrimaryButton(Localization.Strings.T("Updates.InstallBtn"));
    private readonly Button _skip = DefaultButton(Localization.Strings.T("Updates.Skip"));
    private readonly TextBlock _version = new() { FontSize = 13, Classes = { "secondary" } };
    private readonly TextBlock _warning = new() { TextWrapping = TextWrapping.Wrap };
    private string? _readyVersion;
    internal event Action? ReviewRequested;
    internal event Action? InstallRequested;

    internal bool IsModal => false;

    internal UpdateDownloadWindow(UpdateCoordinator coordinator)
        : base(Localization.Strings.T("Updates.DownloadTitle"), 460)
    {
        _coordinator = coordinator;
        Body.Children.Add(_version);
        Body.Children.Add(_bar);
        var stats = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        stats.Children.Add(_percent); Grid.SetColumn(_detail, 1); stats.Children.Add(_detail);
        Body.Children.Add(stats);
        Body.Children.Add(_note);
        Body.Children.Add(_warning);
        _background = DefaultButton(Localization.Strings.T("Updates.Background"));
        _background.Click += (_, _) => Hide();
        _cancel.Click += (_, _) => { _coordinator.CancelDownload(); Hide(); };
        _skip.Click += (_, _) => { _coordinator.Skip(); Hide(); };
        _install.Click += (_, _) => { if (_install.IsEnabled && _readyVersion != null) InstallRequested?.Invoke(); };
        AddActions(_skip, _background, _cancel, _install);
        Opened += (_, _) => Refresh();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && !IsVisible) _readyVersion = null;
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true; Hide();
        }, RoutingStrategies.Tunnel);
        Refresh();
    }

    private bool _closeForReal;

    /// <summary>Closes the window for good; every other close request only hides it, the transfer continues.</summary>
    internal void CloseForReal()
    {
        _closeForReal = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closeForReal)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    internal void Refresh()
    {
        var version = _coordinator.State.Version ?? AppVersion.Current;
        var ready = _coordinator.Stage == UpdateStage.Ready;
        _version.Text = $"TermFold {version}";
        Title = Localization.Strings.T(ready ? "Updates.InstallConfirmTitle" : "Updates.DownloadTitle");
        _background.Content = Localization.Strings.T(ready ? "Updates.Later" : "Updates.Background");
        _background.IsEnabled = ready || _coordinator.Stage == UpdateStage.Downloading;
        _cancel.IsVisible = !ready;
        _skip.IsVisible = _install.IsVisible = ready;
        _note.Text = ready ? Localization.Strings.F("Updates.InstallConfirmNote", version)
                           : Localization.Strings.T("Updates.DownloadNote");
        if (ready)
        {
            _bar.Value = 1;
            _percent.Text = "100%";
            _detail.Text = Size(_coordinator.State.Size);
            if (IsVisible && _readyVersion != version)
            {
                _readyVersion = version;
                SetReview(null, false);
                ReviewRequested?.Invoke();
            }
            return;
        }
        _readyVersion = null;
        _warning.IsVisible = false;
        var progress = _coordinator.Progress;
        var fraction = progress?.Fraction ?? 0;
        _bar.Value = fraction;
        _percent.Text = $"{fraction * 100:0}%";
        _detail.Text = progress is null || progress.Received <= 0
            ? Localization.Strings.T("Updates.Connecting")
            : $"{Size(progress.Received)} / {Size(progress.Total)}"
              + (progress.BytesPerSecond > 1 ? $"  ·  {Size((long)progress.BytesPerSecond)}/s" : "")
              + (progress.Remaining is { } remaining && remaining.TotalSeconds < 3600 ? Localization.Strings.F("Updates.Remaining", remaining.ToString("mm\\:ss")) : "");
        if (_coordinator.Stage == UpdateStage.Failed) Hide();
    }

    internal void SetReview(string? warning, bool enabled, bool retry = false, bool? skippable = null)
    {
        _install.Content = Localization.Strings.T(retry ? "Updates.RetryReview" : "Updates.InstallBtn");
        _warning.Text = warning;
        _warning.IsVisible = !string.IsNullOrEmpty(warning);
        _install.IsEnabled = enabled;
        _skip.IsEnabled = skippable ?? enabled;
    }

    internal static string Size(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024 / 1024:0.0} GB",
        >= 1024L * 1024 => $"{bytes / 1024d / 1024:0.0} MB",
        >= 1024 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes} B"
    };
}

/// <summary>
/// Install window hosted by the updater copy of the app. It owns the whole replace step, so the app
/// itself can exit before any file is touched.
/// </summary>
internal sealed class UpdateInstallWindow : UpdateWindowBase
{
    private readonly TermFold.Data.UpdateInstallPlan _plan;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, Value = 0, IsProgressInfoVisible = false };
    private readonly TextBlock _step = new() { FontSize = 12.5, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
    private readonly Alert _error = new() { Type = AlertType.Error, IsShowIcon = true, IsVisible = false };
    private readonly Button _close;
    private bool _running = true;

    internal UpdateInstallWindow(TermFold.Data.UpdateInstallPlan plan) : base(Localization.Strings.T("Updates.InstallTitle"), 480)
    {
        _plan = plan;
        Body.Children.Add(new TextBlock { Text = $"TermFold {plan.Version}", FontSize = 13, Classes = { "secondary" } });
        Body.Children.Add(_bar);
        Body.Children.Add(_step);
        Body.Children.Add(_error);
        _close = DefaultButton(Localization.Strings.T("Dialog.Close"));
        _close.IsVisible = false;
        _close.Click += (_, _) => Close();
        AddActions(_close);
        Opened += async (_, _) => await RunAsync();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Files are being replaced; closing mid-way could leave a half-copied installation.
        if (_running)
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    private async Task RunAsync()
    {
        try
        {
            var progress = new Progress<(string Step, double Value)>(value =>
            {
                _step.Text = value.Step;
                _bar.Value = Math.Clamp(value.Value, 0, 1);
            });
            var (success, error) = await UpdateRunner.ApplyDetailedAsync(_plan, progress);
            if (success)
            {
                _step.Text = Localization.Strings.T("Updates.InstallDone");
                _bar.Value = 1;
                await Task.Delay(900);
                _running = false;
                Close();
            }
            else
            {
                var summary = Localization.Strings.T("Updates.InstallFailed");
                ShowFailure(string.IsNullOrWhiteSpace(error) ? summary : $"{summary}\n{error}");
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Applying the update failed");
            ShowFailure(Localization.Strings.FormatError(ex));
        }
        finally { _running = false; }
    }

    private void ShowFailure(string message)
    {
        _error.Message = message;
        _error.IsVisible = true;
        _bar.Status = AtomUI.Controls.ProgressStatus.Exception;
        _step.Text = Localization.Strings.T("Updates.Stopped");
        _close.IsVisible = true;
    }
}
