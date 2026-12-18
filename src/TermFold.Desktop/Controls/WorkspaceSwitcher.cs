using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TermFold.Data;

namespace TermFold.Desktop.Controls;

/// <summary>One terminal of a workspace as the switcher shows it; <paramref name="Directory"/> is its current folder.</summary>
internal sealed record SwitcherPane(string Title, string Directory, Color Status, Color Marker, bool IsActive, bool IsUnread);

/// <summary>A workspace card: its name, its pane layout drawn to scale, and a line per terminal.</summary>
internal sealed record SwitcherItem(
    string Id,
    string Title,
    PaneNode? Layout,
    IReadOnlyDictionary<string, SwitcherPane> Panes,
    IReadOnlyList<string> Order,
    bool IsCurrent,
    string? Project = null);

/// <summary>
/// The workspace switcher held open by its modifier, as Alt+Tab is: every press of the shortcut moves the selection,
/// and releasing the modifier switches once. It never takes the keyboard focus; the window routes keys to it.
/// Cards show the layout drawn to scale rather than a picture of the terminals, so a background workspace costs
/// nothing to preview.
/// </summary>
internal sealed class WorkspaceSwitcher : Border
{
    private const int MaxPaneRows = 3;
    private const int MaxDiagramDepth = 8;
    /// <summary>Columns a path line fits on a card; the last folder always shows whole (see PathDisplay).</summary>
    private const int PathColumns = 34;
    private const double CardWidth = 240;
    private const double PathIndent = 12;

    private readonly TextBlock _heading;
    private readonly WrapPanel _cards;
    private readonly TextBlock _hint;
    private readonly List<Border> _cardBorders = new();
    private IReadOnlyList<SwitcherItem> _items = [];

    /// <summary>Styles select on Border.switcher: a type selector matches the exact type only, not a subclass.</summary>
    protected override Type StyleKeyOverride => typeof(Border);

    /// <summary>A card was clicked: the window switches to it.</summary>
    public event Action<int>? ItemClicked;

    public WorkspaceSwitcher()
    {
        Classes.Add("switcher");
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Focusable = false;
        IsVisible = false;

        _heading = new TextBlock { Classes = { "secondary" }, FontSize = 12, Margin = new Thickness(4, 0, 4, 8) };
        _cards = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _hint = new TextBlock
        {
            Classes = { "secondary" },
            FontSize = 11.5,
            Opacity = 0.8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 8, 4, 0)
        };
        Child = new StackPanel { Children = { _heading, _cards, _hint } };
    }

    public bool IsOpen => IsVisible;

    public int SelectedIndex { get; private set; }

    public SwitcherItem? Selected => SelectedIndex >= 0 && SelectedIndex < _items.Count ? _items[SelectedIndex] : null;

    /// <summary>Builds the cards; the switcher stays hidden until <see cref="Reveal"/>, so a quick tap never draws it.</summary>
    public void Load(string heading, string hint, IReadOnlyList<SwitcherItem> items, int selected)
    {
        _items = items;
        _heading.Text = heading;
        _hint.Text = hint;
        _cards.Children.Clear();
        _cardBorders.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var card = BuildCard(items[i]);
            card.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                ItemClicked?.Invoke(index);
            };
            _cardBorders.Add(card);
            _cards.Children.Add(card);
        }
        Select(selected);
    }

    public void Reveal()
    {
        if (_items.Count > 0)
        {
            IsVisible = true;
        }
    }

    public void Close()
    {
        IsVisible = false;
        _cards.Children.Clear();
        _cardBorders.Clear();
        _items = [];
    }

    public void Move(int delta)
    {
        if (_items.Count == 0)
        {
            return;
        }
        Select(((SelectedIndex + delta) % _items.Count + _items.Count) % _items.Count);
    }

    public void Choose(int index) => Select(index);

    private void Select(int index)
    {
        SelectedIndex = _items.Count == 0 ? -1 : Math.Clamp(index, 0, _items.Count - 1);
        for (var i = 0; i < _cardBorders.Count; i++)
        {
            _cardBorders[i].Classes.Set("selected", i == SelectedIndex);
        }
        if (SelectedIndex >= 0 && SelectedIndex < _cardBorders.Count)
        {
            _cardBorders[SelectedIndex].BringIntoView();
        }
    }

    private static Border BuildCard(SwitcherItem item)
    {
        var body = new StackPanel { Spacing = 6 };

        body.Children.Add(new Border
        {
            Classes = { "switcher-diagram" },
            Height = 86,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(5),
            Child = item.Layout is null ? new Panel() : BuildDiagram(item.Layout, item.Panes, 0)
        });

        var title = new TextBlock
        {
            Text = item.Title,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        titleRow.Children.Add(title);
        if (item.Panes.Values.Any(pane => pane.IsUnread))
        {
            var unread = Dot(Color.Parse("#F59E0B"), 7);
            unread.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(unread, 1);
            titleRow.Children.Add(unread);
        }
        else if (item.IsCurrent)
        {
            var current = new TextBlock
            {
                Text = Localization.Strings.T("Switcher.Current"),
                Classes = { "secondary" },
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(current, 1);
            titleRow.Children.Add(current);
        }
        body.Children.Add(titleRow);
        // One folder for every terminal is said once, under the title, not repeated on each row.
        var shown = item.Order.Where(item.Panes.ContainsKey).Select(id => item.Panes[id]).ToList();
        var sharedDirectory = shown.Count > 1 && shown.All(p => string.Equals(p.Directory, shown[0].Directory, StringComparison.OrdinalIgnoreCase))
            ? shown[0].Directory
            : null;
        if (sharedDirectory is not null)
        {
            body.Children.Add(PathLine(sharedDirectory, 0));
        }
        if (item.Project is { Length: > 0 } project)
        {
            body.Children.Add(new TextBlock
            {
                Text = project,
                Classes = { "secondary" },
                FontSize = 11,
                Margin = new Thickness(0, -4, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        foreach (var id in item.Order.Take(MaxPaneRows))
        {
            if (!item.Panes.TryGetValue(id, out var pane))
            {
                continue;
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
            var dot = Dot(pane.Status, 6);
            dot.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(dot);
            var name = new TextBlock
            {
                Text = pane.Title,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = pane.IsUnread ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            if (sharedDirectory is null && pane.Directory.Length > 0)
            {
                body.Children.Add(new StackPanel { Spacing = 1, Children = { row, PathLine(pane.Directory, PathIndent) } });
            }
            else
            {
                body.Children.Add(row);
            }
        }
        if (item.Order.Count > MaxPaneRows)
        {
            body.Children.Add(new TextBlock
            {
                Text = Localization.Strings.F("Switcher.MorePanes", item.Order.Count - MaxPaneRows),
                Classes = { "secondary" },
                FontSize = 11
            });
        }

        return new Border { Classes = { "switcher-card" }, Width = CardWidth, Margin = new Thickness(4), Child = body, Cursor = new Cursor(StandardCursorType.Hand) };
    }

    /// <summary>The split tree drawn to its ratios: one tinted tile per terminal in its marker colour.</summary>
    private static Control BuildDiagram(PaneNode node, IReadOnlyDictionary<string, SwitcherPane> panes, int depth)
    {
        if (node.SessionId is not null || node.First is null || node.Second is null || depth > MaxDiagramDepth)
        {
            var pane = node.SessionId is { } leafId ? panes.GetValueOrDefault(leafId) : null;
            var marker = pane?.Marker ?? Colors.Gray;
            var tile = new Border
            {
                Margin = new Thickness(1.5),
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(marker, pane?.IsActive == true ? 0.32 : 0.16),
                BorderBrush = new SolidColorBrush(marker, pane?.IsActive == true ? 0.95 : 0.45),
                BorderThickness = new Thickness(pane?.IsActive == true ? 1.5 : 1)
            };
            if (pane is not null)
            {
                var dot = Dot(pane.Status, 6);
                dot.HorizontalAlignment = HorizontalAlignment.Left;
                dot.VerticalAlignment = VerticalAlignment.Top;
                dot.Margin = new Thickness(4);
                tile.Child = dot;
            }
            return tile;
        }

        var ratio = Math.Clamp(double.IsFinite(node.Ratio) ? node.Ratio : 0.5, 0.05, 0.95);
        var grid = new Grid();
        var first = BuildDiagram(node.First, panes, depth + 1);
        var second = BuildDiagram(node.Second, panes, depth + 1);
        // "vertical" puts the panes side by side, "horizontal" one above the other.
        if (node.Orientation == "horizontal")
        {
            grid.RowDefinitions = new RowDefinitions { new(ratio, GridUnitType.Star), new(1 - ratio, GridUnitType.Star) };
            Grid.SetRow(second, 1);
        }
        else
        {
            grid.ColumnDefinitions = new ColumnDefinitions { new(ratio, GridUnitType.Star), new(1 - ratio, GridUnitType.Star) };
            Grid.SetColumn(second, 1);
        }
        grid.Children.Add(first);
        grid.Children.Add(second);
        return grid;
    }

    /// <summary>A shortened folder with the whole path on hover.</summary>
    private static TextBlock PathLine(string directory, double indent)
    {
        var line = new TextBlock
        {
            Text = PathDisplay.Compact(directory, PathColumns),
            Classes = { "secondary" },
            FontSize = 11,
            Margin = new Thickness(indent, 0, 0, 0),
            TextTrimming = TextTrimming.None
        };
        ToolTip.SetTip(line, directory);
        return line;
    }

    private static Ellipse Dot(Color color, double size) => new() { Width = size, Height = size, Fill = new SolidColorBrush(color) };
}
