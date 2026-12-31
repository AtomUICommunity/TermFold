using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Iciclecreek.Terminal;
using XTerm.Search;

namespace TermFold.Desktop.Controls;

/// <summary>
/// Floating AtomUI search bar for the active terminal buffer, backed by TerminalControl's
/// built-in XTerm BufferSearch API (literal) and a debounced regex scanner.
/// </summary>
internal sealed class TerminalFindBar : Border
{
    private readonly LineEdit _queryBox;
    private readonly Avalonia.Controls.TextBlock _countLabel;
    private readonly Button _caseButton;
    private readonly Button _regexButton;
    private readonly Button _wholeWordButton;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly Button _closeButton;
    private TerminalControl? _target;
    private bool _caseSensitive;
    private bool _useRegex;
    private bool _wholeWord;
    private CancellationTokenSource? _searchCts;
    private RegexSearchStatus _regexStatus;
    private IReadOnlyList<TerminalRegexMatch> _regexMatches = [];
    private int _regexCurrentIndex = -1;
    private Action? _onClosed;

    public TerminalFindBar()
    {
        Classes.Add("card");
        Padding = new Thickness(8, 6);
        CornerRadius = new CornerRadius(8);
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 40, 16, 0);
        IsVisible = false;

        _queryBox = new LineEdit
        {
            Width = 220,
            SizeType = CustomizableSizeType.Small,
            PlaceholderText = Localization.Strings.T("TerminalFind.Placeholder")
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        }, RoutingStrategies.Tunnel);
        _queryBox.TextChanged += (_, _) => ScheduleSearch();
        _queryBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) FindPrevious();
                else FindNext();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };

        _countLabel = new Avalonia.Controls.TextBlock
        {
            Text = "0 / 0",
            Classes = { "secondary" },
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 44,
            Margin = new Thickness(4, 0)
        };

        static void SetEdgeTip(Control button)
        {
            ToolTip.SetPlacement(button, PlacementMode.BottomEdgeAlignedRight);
            ToolTip.SetIsPointAtCenter(button, true);
        }

        _caseButton = new Button
        {
            Content = "Aa",
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small
        };
        SetEdgeTip(_caseButton);
        _caseButton.Click += (_, _) =>
        {
            _caseSensitive = !_caseSensitive;
            _caseButton.ButtonType = _caseSensitive ? ButtonType.Primary : ButtonType.Text;
            ScheduleSearch();
            _queryBox.Focus();
        };

        _regexButton = new Button
        {
            Content = "(.*)",
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small
        };
        SetEdgeTip(_regexButton);
        _regexButton.Click += (_, _) =>
        {
            _useRegex = !_useRegex;
            _regexButton.ButtonType = _useRegex ? ButtonType.Primary : ButtonType.Text;
            _target?.ClearSearch();
            ScheduleSearch();
            _queryBox.Focus();
        };

        _wholeWordButton = new Button
        {
            Content = "\\b",
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small
        };
        SetEdgeTip(_wholeWordButton);
        _wholeWordButton.Click += (_, _) =>
        {
            _wholeWord = !_wholeWord;
            _wholeWordButton.ButtonType = _wholeWord ? ButtonType.Primary : ButtonType.Text;
            ScheduleSearch();
            _queryBox.Focus();
        };

        _prevButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.UpOutlined)
        };
        SetEdgeTip(_prevButton);
        _prevButton.Click += (_, _) => FindPrevious();

        _nextButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.DownOutlined)
        };
        SetEdgeTip(_nextButton);
        _nextButton.Click += (_, _) => FindNext();

        _closeButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.CloseOutlined)
        };
        SetEdgeTip(_closeButton);
        _closeButton.Click += (_, _) => Close();

        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children = { _queryBox, _countLabel, _caseButton, _regexButton, _wholeWordButton, _prevButton, _nextButton, _closeButton }
        };
        RefreshLocalization();
    }

    private static void SetTip(Control button, string tip)
    {
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
    }

    public void RefreshLocalization()
    {
        Avalonia.Automation.AutomationProperties.SetName(_queryBox, Localization.Strings.T("TerminalFind.Placeholder"));
        _queryBox.PlaceholderText = Localization.Strings.T("TerminalFind.Placeholder");
        SetTip(_caseButton, Localization.Strings.T("TerminalFind.CaseSensitive"));
        SetTip(_regexButton, Localization.Strings.T("TerminalFind.Regex"));
        SetTip(_wholeWordButton, Localization.Strings.T("TerminalFind.WholeWord"));
        SetTip(_prevButton, Localization.Strings.T("TerminalFind.Previous"));
        SetTip(_nextButton, Localization.Strings.T("TerminalFind.Next"));
        SetTip(_closeButton, Localization.Strings.T("TerminalFind.Close"));
    }

    public void Open(TerminalControl target, Action? onClosed = null)
    {
        if (!ReferenceEquals(_target, target))
        {
            if (_target is not null) _target.LayoutUpdated -= OnTargetLayoutUpdated;
            _searchCts?.Cancel();
            _target?.ClearSearch();
        }

        _target = target;
        _target.LayoutUpdated -= OnTargetLayoutUpdated;
        _target.LayoutUpdated += OnTargetLayoutUpdated;
        _onClosed = onClosed;
        _regexMatches = [];
        _regexCurrentIndex = -1;
        RefreshLocalization();
        IsVisible = true;
        PositionToTarget();
        Avalonia.Threading.Dispatcher.UIThread.Post(PositionToTarget, Avalonia.Threading.DispatcherPriority.Render);
        if (!string.IsNullOrEmpty(_queryBox.Text))
            ScheduleSearch();
        _queryBox.Focus();
        _queryBox.SelectAll();
    }

    private void OnTargetLayoutUpdated(object? sender, EventArgs e)
    {
        if (IsVisible) PositionToTarget();
    }

    private void PositionToTarget()
    {
        if (_target is { } target && Parent is Visual container && container.Bounds.Width > 0)
        {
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
        _searchCts?.Cancel();
        _regexMatches = [];
        _regexCurrentIndex = -1;
        if (_target is not null) _target.LayoutUpdated -= OnTargetLayoutUpdated;
        _target?.ClearSearch();
        _target = null;
        IsVisible = false;
        _countLabel.Text = "0 / 0";
        var callback = _onClosed;
        _onClosed = null;
        if (restoreFocus) callback?.Invoke();
    }

    public void CloseIfTarget(TerminalControl target)
    {
        if (ReferenceEquals(_target, target))
            Close(restoreFocus: false);
    }

    private void ScheduleSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = DebounceAndSearchAsync(cts);
    }

    private async Task DebounceAndSearchAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(120, cts.Token);
            await RunSearchAsync(cts.Token);
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunSearchAsync(CancellationToken token)
    {
        var target = _target;
        if (target is null || token.IsCancellationRequested) return;
        var query = _queryBox.Text ?? "";
        if (string.IsNullOrEmpty(query))
        {
            target.ClearSearch();
            _regexMatches = [];
            _regexCurrentIndex = -1;
            _countLabel.Text = "0 / 0";
            return;
        }
        if (_useRegex)
        {
            target.ClearSearch();
            var lines = SnapshotLines(target);
            RegexSearchResult result;
            try
            {
                var caseSensitive = _caseSensitive;
                var wholeWord = _wholeWord;
                result = await Task.Run(() => TerminalSearchPattern.Search(lines, query, caseSensitive,
                    wholeWord, cancellationToken: token), token);
            }
            catch (OperationCanceledException) { return; }
            if (token.IsCancellationRequested || !ReferenceEquals(_target, target)) return;
            _regexStatus = result.Status;
            var matches = result.Matches;
            _regexMatches = matches;
            _regexCurrentIndex = matches.Count > 0 ? 0 : -1;
            if (matches.Count > 0) ScrollToMatch(target, matches[0]);
            UpdateCount();
            return;
        }
        _regexMatches = [];
        _regexCurrentIndex = -1;
        try
        {
            await target.FindInBufferAsync(query, new SearchOptions
            {
                CaseSensitive = _caseSensitive,
                WholeWord = _wholeWord
            }, token);
        }
        catch (OperationCanceledException) { return; }
        if (!token.IsCancellationRequested && ReferenceEquals(_target, target)) UpdateCount();
    }

    private static IReadOnlyList<string> SnapshotLines(TerminalControl target)
    {
        try
        {
            var lines = target.Terminal.Buffer.Lines;
            var snapshot = new List<string>(lines.Length);
            for (var i = 0; i < lines.Length; i++)
                snapshot.Add(lines[i]?.TranslateToString(trimRight: true) ?? "");
            return snapshot;
        }
        catch { return []; }
    }

    private void ScrollToMatch(TerminalControl target, TerminalRegexMatch match)
    {
        try
        {
            var rows = Math.Max(1, target.Terminal.Rows);
            var top = Math.Clamp(match.Line - rows / 2, 0, Math.Max(0, target.MaxScrollback));
            target.Terminal.Buffer.ViewportY = top;
            target.Refresh();
        }
        catch { }
    }

    private void FindNext()
    {
        if (_target is null) return;
        if (_useRegex)
        {
            if (_regexMatches.Count == 0) return;
            _regexCurrentIndex = (_regexCurrentIndex + 1 + _regexMatches.Count) % _regexMatches.Count;
            ScrollToMatch(_target, _regexMatches[_regexCurrentIndex]);
        }
        else _target.FindNext();
        UpdateCount();
    }

    private void FindPrevious()
    {
        if (_target is null) return;
        if (_useRegex)
        {
            if (_regexMatches.Count == 0) return;
            _regexCurrentIndex = (_regexCurrentIndex - 1 + _regexMatches.Count) % _regexMatches.Count;
            ScrollToMatch(_target, _regexMatches[_regexCurrentIndex]);
        }
        else _target.FindPrevious();
        UpdateCount();
    }

    private void UpdateCount()
    {
        if (_target is null)
        {
            _countLabel.Text = "0 / 0";
            return;
        }
        if (_useRegex)
        {
            var totalRegex = _regexMatches.Count;
            var count = $"{Math.Max(1, _regexCurrentIndex + 1)} / {totalRegex}";
            _countLabel.Text = _regexStatus switch
            {
                RegexSearchStatus.Invalid => Localization.Strings.T("TerminalFind.Invalid"),
                RegexSearchStatus.TimedOut => Localization.Strings.T("TerminalFind.TimedOut")
                    + (totalRegex > 0 ? $" · {count}" : ""),
                RegexSearchStatus.LimitReached => count + "+",
                _ when totalRegex == 0 => Localization.Strings.T("TerminalFind.NoMatches"),
                _ => count
            };
            return;
        }
        var total = _target.SearchHitCount;
        var current = total > 0 ? Math.Max(1, _target.SearchCurrentIndex + 1) : 0;
        var suffix = _target.SearchTruncated ? "+" : "";
        _countLabel.Text = total == 0 ? Localization.Strings.T("TerminalFind.NoMatches") : $"{current} / {total}{suffix}";
    }
}
