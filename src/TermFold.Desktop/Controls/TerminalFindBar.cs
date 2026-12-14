using AtomUI;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using AtomUI.Icons.AntDesign;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Iciclecreek.Terminal;
using XTerm.Search;

namespace TermFold.Desktop.Controls;

/// <summary>
/// Floating AtomUI search bar for the active terminal buffer, backed by TerminalControl's
/// built-in XTerm BufferSearch API.
/// </summary>
internal sealed class TerminalFindBar : Border
{
    private readonly LineEdit _queryBox;
    private readonly Avalonia.Controls.TextBlock _countLabel;
    private readonly Button _caseButton;
    private readonly Button _prevButton;
    private readonly Button _nextButton;
    private readonly Button _closeButton;
    private TerminalControl? _target;
    private bool _caseSensitive;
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
        _queryBox.TextChanged += (_, _) => RunSearch();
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

        _caseButton = new Button
        {
            Content = "Aa",
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small
        };
        ToolTip.SetTip(_caseButton, Localization.Strings.T("TerminalFind.CaseSensitive"));
        _caseButton.Click += (_, _) =>
        {
            _caseSensitive = !_caseSensitive;
            _caseButton.ButtonType = _caseSensitive ? ButtonType.Primary : ButtonType.Text;
            RunSearch();
            _queryBox.Focus();
        };

        _prevButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.UpOutlined)
        };
        ToolTip.SetTip(_prevButton, Localization.Strings.T("TerminalFind.Previous"));
        _prevButton.Click += (_, _) => FindPrevious();

        _nextButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.DownOutlined)
        };
        ToolTip.SetTip(_nextButton, Localization.Strings.T("TerminalFind.Next"));
        _nextButton.Click += (_, _) => FindNext();

        _closeButton = new Button
        {
            ButtonType = ButtonType.Text,
            SizeType = CustomizableSizeType.Small,
            Icon = ThemeTokens.Icon(AntDesignIconKind.CloseOutlined)
        };
        ToolTip.SetTip(_closeButton, Localization.Strings.T("TerminalFind.Close"));
        _closeButton.Click += (_, _) => Close();

        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children = { _queryBox, _countLabel, _caseButton, _prevButton, _nextButton, _closeButton }
        };
    }

    public void RefreshLocalization()
    {
        _queryBox.PlaceholderText = Localization.Strings.T("TerminalFind.Placeholder");
        ToolTip.SetTip(_caseButton, Localization.Strings.T("TerminalFind.CaseSensitive"));
        ToolTip.SetTip(_prevButton, Localization.Strings.T("TerminalFind.Previous"));
        ToolTip.SetTip(_nextButton, Localization.Strings.T("TerminalFind.Next"));
        ToolTip.SetTip(_closeButton, Localization.Strings.T("TerminalFind.Close"));
    }

    public void Open(TerminalControl target, Action? onClosed = null)
    {
        if (!ReferenceEquals(_target, target))
            _target?.ClearSearch();

        _target = target;
        _onClosed = onClosed;
        RefreshLocalization();
        IsVisible = true;
        if (!string.IsNullOrEmpty(_queryBox.Text))
            RunSearch();
        _queryBox.Focus();
        _queryBox.SelectAll();
    }

    public void Close(bool restoreFocus = true)
    {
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

    private void RunSearch()
    {
        if (_target is null) return;
        var query = _queryBox.Text ?? "";
        if (string.IsNullOrEmpty(query))
        {
            _target.ClearSearch();
            _countLabel.Text = "0 / 0";
            return;
        }
        _target.FindInBuffer(query, new SearchOptions { CaseSensitive = _caseSensitive });
        UpdateCount();
    }

    private void FindNext()
    {
        if (_target is null) return;
        _target.FindNext();
        UpdateCount();
    }

    private void FindPrevious()
    {
        if (_target is null) return;
        _target.FindPrevious();
        UpdateCount();
    }

    private void UpdateCount()
    {
        if (_target is null)
        {
            _countLabel.Text = "0 / 0";
            return;
        }
        var total = _target.SearchHitCount;
        var current = total > 0 ? Math.Max(1, _target.SearchCurrentIndex + 1) : 0;
        var suffix = _target.SearchTruncated ? "+" : "";
        _countLabel.Text = $"{current} / {total}{suffix}";
    }
}
