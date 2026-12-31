using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Theme.Resources;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Iciclecreek.Terminal;
using TermFold.Data;

namespace TermFold.Desktop.Controls;

/// <summary>
/// Floating card for turning a natural-language request into a shell command. Writes the command into the
/// active terminal without appending Enter, and returns focus to the terminal when closed.
/// </summary>
internal sealed class AiCommandBar : Border
{
    private readonly LineEdit _inputBox;
    private readonly Border _commandFrame;
    private readonly LineEdit _commandBox;
    private readonly TextBlock _explanationText;
    private readonly TextBlock _dangerText;
    private readonly TextBlock _statusText;
    private readonly Button _fillButton;
    private readonly Button _regenerateButton;
    private readonly Button _cancelButton;
    private readonly Button _settingsButton;
    private TerminalControl? _target;
    private CancellationTokenSource? _cts;
    private bool _generating;
    private AiCommandSuggestion? _suggestion;
    private readonly TextBlock _targetLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private string _targetName = "";
    private Action? _onClosed;
    private string? _statusMode;
    private string? _statusDetail;

    public Func<string, CancellationToken, Task<AiCommandResult>>? GenerateAsync { get; set; }
    public Func<string, Task>? FillCommand { get; set; }
    public Action? OpenSettings { get; set; }
    public CancellationToken LifetimeToken { get; set; }

    public AiCommandBar()
    {
        Classes.Add("card");
        MaxWidth = 480;
        Padding = new Thickness(12, 10);
        CornerRadius = new CornerRadius(8);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 40, 16, 0);
        IsVisible = false;

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelAndClose();
            }
        }, RoutingStrategies.Tunnel);

        _inputBox = new LineEdit
        {
            PlaceholderText = Localization.Strings.T("AiCommand.Placeholder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _inputBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = StartGenerationAsync();
            }
        };

        _statusText = new TextBlock
        {
            Classes = { "secondary", "status" },
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _commandBox = new LineEdit
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            StyleVariant = InputControlStyleVariant.Borderless,
            SizeType = CustomizableSizeType.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        _commandBox.TextChanged += (_, _) => UpdateDangerState(AiCommandService.IsDangerousCommand(_commandBox.Text));
        _commandBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await FillAsync();
            }
        };

        _commandFrame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            IsVisible = false,
            Child = _commandBox
        };
        _commandFrame[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceLine");

        _explanationText = new TextBlock
        {
            Classes = { "secondary", "status" },
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _dangerText = new TextBlock
        {
            Classes = { "error", "status" },
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };

        _fillButton = new Button
        {
            Content = Localization.Strings.T("AiCommand.Fill"),
            ButtonType = ButtonType.Primary,
            SizeType = CustomizableSizeType.Small,
            IsVisible = false
        };
        _fillButton.Click += async (_, _) => await FillAsync();

        _regenerateButton = new Button
        {
            Content = Localization.Strings.T("AiCommand.Regenerate"),
            ButtonType = ButtonType.Default,
            SizeType = CustomizableSizeType.Small,
            IsVisible = false
        };
        _regenerateButton.Click += (_, _) => _ = StartGenerationAsync();

        _settingsButton = new Button
        {
            Content = Localization.Strings.T("AiCommand.OpenSettings"),
            ButtonType = ButtonType.Primary,
            SizeType = CustomizableSizeType.Small,
            IsVisible = false
        };
        _settingsButton.Click += (_, _) =>
        {
            var action = OpenSettings;
            Close(restoreFocus: false);
            action?.Invoke();
        };

        _cancelButton = new Button
        {
            Content = Localization.Strings.T("AiCommand.Cancel"),
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small
        };
        _cancelButton.Click += (_, _) => CancelAndClose();

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _fillButton, _regenerateButton, _settingsButton, _cancelButton }
        };

        Child = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Children = { _targetLabel, _inputBox, _statusText, _commandFrame, _explanationText, _dangerText, actions }
        };
        RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        _targetLabel.Text = Localization.Strings.F("AiCommand.Target", _targetName);
        _inputBox.PlaceholderText = Localization.Strings.T("AiCommand.Placeholder");
        Avalonia.Automation.AutomationProperties.SetName(_inputBox, _inputBox.PlaceholderText);
        Avalonia.Automation.AutomationProperties.SetName(_commandBox, _targetLabel.Text);
        _dangerText.Text = Localization.Strings.T("AiCommand.DangerWarning");
        _fillButton.Content = Localization.Strings.T("AiCommand.Fill");
        _regenerateButton.Content = Localization.Strings.T("AiCommand.Regenerate");
        _cancelButton.Content = Localization.Strings.T("AiCommand.Cancel");
        _settingsButton.Content = Localization.Strings.T("AiCommand.OpenSettings");
        if (_statusMode is not null) SetStatus(_statusMode, _statusDetail);
    }

    public void Open(TerminalControl target, Action? onClosed = null, string targetName = "")
    {
        CancelRequest();
        if (!ReferenceEquals(_target, target) && _target is not null)
            _target.LayoutUpdated -= OnTargetLayoutUpdated;
        _target = target;
        _targetName = targetName;
        _target.LayoutUpdated -= OnTargetLayoutUpdated;
        _target.LayoutUpdated += OnTargetLayoutUpdated;
        _onClosed = onClosed;
        _generating = false;
        _filling = false;
        _suggestion = null;
        _inputBox.Text = "";
        _commandBox.Text = "";
        _commandFrame.IsVisible = false;
        _explanationText.IsVisible = false;
        _dangerText.IsVisible = false;
        _fillButton.IsVisible = false;
        _regenerateButton.IsVisible = false;
        _settingsButton.IsVisible = false;
        _cancelButton.IsVisible = true;
        SetStatus(null);
        RefreshLocalization();
        IsVisible = true;
        PositionToTarget();
        Dispatcher.UIThread.Post(PositionToTarget, DispatcherPriority.Render);
        _inputBox.Focus();
        _inputBox.SelectAll();
    }

    private void OnTargetLayoutUpdated(object? sender, EventArgs e)
    {
        if (IsVisible) PositionToTarget();
    }

    private void PositionToTarget()
    {
        if (_target is { } target && Parent is Visual container && container.Bounds.Width > 0)
        {
            Width = Math.Max(1, Math.Min(480, container.Bounds.Width - 24));
            var topRight = target.TranslatePoint(new Point(target.Bounds.Width, 0), container);
            if (topRight is { } p)
            {
                var rightMargin = Math.Max(12, container.Bounds.Width - p.X + 12);
                var maxRight = Math.Max(12, container.Bounds.Width - Math.Max(Bounds.Width, 380) - 8);
                rightMargin = Math.Clamp(rightMargin, 12, maxRight);
                var topMargin = Math.Max(8, p.Y + 8);
                var next = new Thickness(0, topMargin, rightMargin, 0);
                if (!Margin.Equals(next)) Margin = next;
                return;
            }
        }
        Margin = new Thickness(0, 40, 16, 0);
    }

    public void Close(bool restoreFocus = true)
    {
        CancelRequest();
        if (_target is not null) _target.LayoutUpdated -= OnTargetLayoutUpdated;
        _target = null;
        _generating = false;
        _suggestion = null;
        IsVisible = false;
        _inputBox.Text = "";
        _commandBox.Text = "";
        _commandFrame.IsVisible = false;
        _explanationText.IsVisible = false;
        _dangerText.IsVisible = false;
        _fillButton.IsVisible = false;
        _regenerateButton.IsVisible = false;
        _settingsButton.IsVisible = false;
        SetStatus(null);
        var callback = _onClosed;
        _onClosed = null;
        if (restoreFocus) callback?.Invoke();
    }

    public void CloseIfTarget(TerminalControl target)
    {
        if (ReferenceEquals(_target, target))
            Close(restoreFocus: false);
    }

    private void CancelAndClose()
    {
        CancelRequest();
        Close(restoreFocus: true);
    }

    private bool _filling;

    private void CancelRequest()
    {
        var cts = _cts;
        _cts = null;
        _generating = false;
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
    }

    private async Task StartGenerationAsync()
    {
        if (_generating) return;
        var request = (_inputBox.Text ?? "").Trim();
        if (request.Length == 0)
        {
            SetStatus("empty");
            _inputBox.Focus();
            return;
        }
        if (GenerateAsync is null) return;
        CancelRequest();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(LifetimeToken);
        _cts = cts;
        _generating = true;
        _suggestion = null;
        _commandFrame.IsVisible = false;
        _explanationText.IsVisible = false;
        _dangerText.IsVisible = false;
        _fillButton.IsVisible = false;
        _regenerateButton.IsVisible = false;
        _settingsButton.IsVisible = false;
        _cancelButton.IsVisible = true;
        SetStatus("loading");
        try
        {
            var result = await GenerateAsync(request, cts.Token);
            if (!ReferenceEquals(_cts, cts) || cts.IsCancellationRequested || !IsVisible) return;
            _cts = null;
            _generating = false;
            ApplyResult(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_cts, cts) && IsVisible)
            {
                _cts = null;
                _generating = false;
                ApplyResult(new AiCommandResult(AiCommandStatus.Failed, Error: ex.Message));
            }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                _generating = false;
            }
            cts.Dispose();
        }
    }

    private void ApplyResult(AiCommandResult result)
    {
        if (result.Status == AiCommandStatus.Success && result.Suggestion is { Command.Length: > 0 } suggestion)
        {
            _suggestion = suggestion;
            _commandBox.Text = suggestion.Command;
            _commandFrame.IsVisible = true;
            _explanationText.Text = suggestion.Explanation;
            _explanationText.IsVisible = !string.IsNullOrWhiteSpace(suggestion.Explanation);
            UpdateDangerState(suggestion.IsDangerous || AiCommandService.IsDangerousCommand(suggestion.Command));
            _fillButton.IsVisible = true;
            _regenerateButton.IsVisible = true;
            _settingsButton.IsVisible = false;
            SetStatus(null);
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsVisible) return;
                _commandBox.Focus();
                _commandBox.SelectAll();
            }, DispatcherPriority.Input);
            return;
        }

        _suggestion = null;
        _commandFrame.IsVisible = false;
        _explanationText.IsVisible = false;
        _dangerText.IsVisible = false;
        _fillButton.IsVisible = false;
        _regenerateButton.IsVisible = true;
        if (result.Status == AiCommandStatus.NotConfigured)
        {
            _settingsButton.IsVisible = true;
            if (!string.IsNullOrWhiteSpace(result.Error))
                SetStatus("failed", result.Error);
            else
                SetStatus("notconfigured");
        }
        else
        {
            _settingsButton.IsVisible = false;
            SetStatus("failed", result.Error ?? Localization.Strings.T("AiCommand.UnknownError"));
        }
    }

    private void UpdateDangerState(bool dangerous)
    {
        if (_dangerText is null) return;
        _dangerText.IsVisible = dangerous;
        if (dangerous)
            _commandFrame.BorderBrush = ThemeTokens.Brush(this, SharedTokenKey.ColorError, Color.Parse("#FF4D4F"));
        else
            _commandFrame[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceLine");
    }

    private async Task FillAsync()
    {
        if (_filling) return;
        var raw = (_commandBox.Text ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (raw.Length == 0) return;
        _filling = true;
        _fillButton.IsEnabled = false;
        try
        {
            var fill = FillCommand;
            if (fill is not null)
                await fill(raw);
            Close(restoreFocus: true);
        }
        catch (Exception ex)
        {
            SetStatus("failed", ex.Message);
        }
        finally
        {
            _filling = false;
            _fillButton.IsEnabled = true;
        }
    }

    private void SetStatus(string? mode, string? detail = null)
    {
        _statusMode = mode;
        _statusDetail = detail;
        if (mode is null)
        {
            _statusText.IsVisible = false;
            _statusText.Text = "";
            return;
        }
        _statusText.IsVisible = true;
        _statusText.Text = mode switch
        {
            "loading" => Localization.Strings.T("AiCommand.Loading"),
            "notconfigured" => Localization.Strings.T("AiCommand.NotConfigured"),
            "empty" => Localization.Strings.T("AiCommand.EmptyInput"),
            "failed" => Localization.Strings.F("AiCommand.Failed", detail ?? ""),
            _ => ""
        };
    }
}
