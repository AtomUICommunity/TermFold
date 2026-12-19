using TermFold.Data;
using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class PaneLayoutTests
{
    private static PaneNode Tree() => new()
    {
        Id = "root",
        Orientation = "vertical",
        Ratio = 0.3,
        First = PaneLayout.Single("a"),
        Second = new PaneNode
        {
            Id = "inner",
            Orientation = "horizontal",
            Ratio = 0.7,
            First = PaneLayout.Single("b"),
            Second = PaneLayout.Single("c")
        }
    };

    [Fact]
    public void RotateSplit_flips_orientation_by_id_and_by_pane()
    {
        var byId = PaneLayout.RotateSplit(Tree(), "inner");
        Assert.Equal("vertical", byId.Second!.Orientation);
        Assert.Equal("vertical", byId.Orientation);

        var byPane = PaneLayout.RotateSplit(Tree(), "b");
        Assert.Equal("vertical", byPane.Second!.Orientation);
        Assert.Equal("vertical", byPane.Orientation);

        var rootPane = PaneLayout.RotateSplit(Tree(), "a");
        Assert.Equal("horizontal", rootPane.Orientation);
        // The inner split is the deepest split containing "b".
        Assert.Equal("horizontal", rootPane.Second!.Orientation);
    }

    [Fact]
    public void RotateSplit_rejects_unknown_target()
        => Assert.Throws<ArgumentException>(() => PaneLayout.RotateSplit(Tree(), "missing"));

    [Fact]
    public void EqualizeRatios_resets_every_split_to_half()
    {
        var tree = PaneLayout.EqualizeRatios(Tree());
        Assert.Equal(0.5, tree.Ratio);
        Assert.Equal(0.5, tree.Second!.Ratio);
        Assert.Equal(["a", "b", "c"], PaneLayout.SessionIds(tree));
    }

    [Fact]
    public void SwapAdjacent_moves_pane_to_visual_neighbour()
    {
        var swapped = PaneLayout.SwapAdjacent(Tree(), "b", "left");
        Assert.Equal(["b", "a", "c"], PaneLayout.SessionIds(swapped));
        var back = PaneLayout.SwapAdjacent(swapped, "b", "right");
        Assert.Equal(["a", "b", "c"], PaneLayout.SessionIds(back));
        var unchanged = PaneLayout.SwapAdjacent(Tree(), "a", "left");
        Assert.Equal(["a", "b", "c"], PaneLayout.SessionIds(unchanged));
        Assert.Throws<ArgumentException>(() => PaneLayout.SwapAdjacent(Tree(), "missing", "right"));
        Assert.Throws<ArgumentException>(() => PaneLayout.SwapAdjacent(Tree(), "b", "diagonal"));
    }

    [Theory]
    [InlineData("error", false, false, 3)]
    [InlineData("error", true, false, 2)]
    [InlineData("foo", false, true, 1)]
    [InlineData("[", false, false, 0)]
    public void Regex_search_helper_finds_matches_with_flags(string pattern, bool caseSensitive, bool wholeWord, int expected)
    {
        string[] lines = ["Error: error happened", "foo foobar", "error again"];
        Assert.Equal(expected, TerminalSearchPattern.FindRegex(lines, pattern, caseSensitive, wholeWord).Count);
    }

    [Fact]
    public void Terminal_search_pattern_validates_regex()
    {
        Assert.True(TerminalSearchPattern.IsValidPattern("^git\\s+push", false, false));
        Assert.False(TerminalSearchPattern.IsValidPattern("[unclosed", false, false));
    }

    [Fact]
    public void Clear_screen_shortcut_is_registered()
    {
        Assert.Contains(ShortcutMap.Commands, c => c.Id == "terminal.clear-screen");
        Assert.Contains(ShortcutMap.ExtraPaletteCommands, c => c.Id == "terminal.clear-screen");
    }
}
