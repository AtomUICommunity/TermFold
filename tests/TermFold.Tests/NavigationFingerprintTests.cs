using Avalonia.Controls;
using TermFold.Desktop;

namespace TermFold.Tests;

/// <summary>
/// The sidebar keeps a row on screen when a rebuilt one has the same key and fingerprint, so its context
/// menu survives an agent's title updates. The fingerprint must change with everything the row shows.
/// </summary>
public sealed class NavigationFingerprintTests
{
    private static Border Row(string text, string tip = "tip", bool active = false, string? badge = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = new TextBlock { Text = text };
        ToolTip.SetTip(label, tip);
        grid.Children.Add(label);
        if (badge is not null)
        {
            var dot = new Border { Width = 6, Height = 6, Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse(badge)) };
            Grid.SetColumn(dot, 1);
            grid.Children.Add(dot);
        }
        var row = new Border { Classes = { "nav-row" }, Child = grid };
        if (active) row.Classes.Add("active");
        return row;
    }

    [Fact]
    public void Identical_rows_have_the_same_fingerprint()
        => Assert.Equal(MainWindow.NavFingerprint(Row("● claude", badge: "#F59E0B")), MainWindow.NavFingerprint(Row("● claude", badge: "#F59E0B")));

    [Fact]
    public void Text_change_is_detected() => Assert.NotEqual(MainWindow.NavFingerprint(Row("● a")), MainWindow.NavFingerprint(Row("○ a")));

    [Fact]
    public void Selection_change_is_detected() => Assert.NotEqual(MainWindow.NavFingerprint(Row("a")), MainWindow.NavFingerprint(Row("a", active: true)));

    [Fact]
    public void Tooltip_change_is_detected() => Assert.NotEqual(MainWindow.NavFingerprint(Row("a", "running")), MainWindow.NavFingerprint(Row("a", "exited")));

    [Fact]
    public void Badge_appearing_or_changing_colour_is_detected()
    {
        Assert.NotEqual(MainWindow.NavFingerprint(Row("a")), MainWindow.NavFingerprint(Row("a", badge: "#3B82F6")));
        Assert.NotEqual(MainWindow.NavFingerprint(Row("a", badge: "#3B82F6")), MainWindow.NavFingerprint(Row("a", badge: "#F59E0B")));
    }

    [Fact]
    public void Icon_kind_is_detected()
    {
        static Border WithIcon(object kind) => new() { Child = new PathIcon { Tag = kind } };
        Assert.NotEqual(MainWindow.NavFingerprint(WithIcon(AtomUI.Icons.AntDesign.AntDesignIconKind.StarFilled)),
            MainWindow.NavFingerprint(WithIcon(AtomUI.Icons.AntDesign.AntDesignIconKind.WarningOutlined)));
    }
}
