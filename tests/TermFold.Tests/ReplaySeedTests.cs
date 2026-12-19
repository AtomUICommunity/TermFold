using System.Text;
using TermFold.SessionHost;

namespace TermFold.Tests;

/// <summary>Output kept across a restart is replayed above the new shell, not under it.</summary>
public sealed class ReplaySeedTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 14, 35, 0);
    private const string Prompt = "\u001b[33myuech\u001b[0m D:\\work > ";

    private static string Seed(string previous, int rows = 5) =>
        Encoding.UTF8.GetString(ReplaySeed.Build(Encoding.UTF8.GetBytes(previous), 1 << 20, rows, Now));

    [Fact]
    public void OldOutputIsScrolledAwayAndTheCursorGoesHome()
    {
        var seed = Seed("dir\r\nfile.txt\r\n" + Prompt, rows: 5);
        Assert.StartsWith("dir\r\nfile.txt\r\n", seed);
        Assert.Contains(ReplaySeed.RestoreMarker + " 2026-12-18 14:35", seed);
        // Scroll old output into scrollback, clear only the visible screen (keeping scrollback), then home.
        Assert.EndsWith("\u001b[9999;1H\n\n\n\n\n\u001b[2J\u001b[H", seed);
    }

    [Fact]
    public void KeyboardEncodingsAnAgentLeftOnAreTurnedOff()
    {
        // Codex asked for Kitty keys and modifyOtherKeys and was cut off by the restart before undoing them.
        var seed = Seed("\u001b[>4;2m\u001b[>5u" + Prompt);
        var reset = seed.IndexOf("\u001b[<99u", StringComparison.Ordinal);
        Assert.True(reset > seed.IndexOf("\u001b[>5u", StringComparison.Ordinal));
        Assert.Contains("\u001b[=0;1u", seed);
        Assert.Contains("\u001b[>4m", seed);
    }

    [Fact]
    public void AnIdleRestoreDoesNotStack()
    {
        // Restored at 12:14, nothing typed, restored again: the 12:14 marker and its lone prompt go.
        var first = Seed("echo hi\r\nhi\r\n" + Prompt);
        var second = Seed(first + Prompt);
        Assert.Equal(1, Occurrences(second, ReplaySeed.RestoreMarker));
        Assert.StartsWith("echo hi\r\nhi\r\n", second);
        var third = Seed(second + Prompt);
        Assert.Equal(1, Occurrences(third, ReplaySeed.RestoreMarker));
    }

    [Fact]
    public void ARestoreFollowedByWorkIsKept()
    {
        var first = Seed("old\r\n" + Prompt);
        var typed = Seed(first + Prompt + "git status\r\nOn branch main\r\n" + Prompt);
        Assert.Equal(2, Occurrences(typed, ReplaySeed.RestoreMarker));
        var ranCommand = Seed(first + Prompt + "\u001b]133;C\u0007");
        Assert.Equal(2, Occurrences(ranCommand, ReplaySeed.RestoreMarker));
    }

    [Fact]
    public void NoMarkerKeepsEverything()
    {
        var data = Encoding.UTF8.GetBytes("a\r\nb\r\n");
        Assert.Equal(data, ReplaySeed.WithoutIdleRestore(data).ToArray());
    }

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.Ordinal)) count++;
        return count;
    }
}
