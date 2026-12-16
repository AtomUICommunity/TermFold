using TermFold.Desktop;

namespace TermFold.Tests;

/// <summary>The checks tests/PaletteChecks ran as a console program, as xUnit facts.</summary>
public sealed class PaletteDestinationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly PaletteDestination[] Sessions =
    [
        new("a", "Backend", "Main", "Shell", "running", "idle", 1, Now),
        new("b", "Web", "Main", "Shell", "running", "blocked", null, Now),
        new("c", "Web", "Main", "Shell", "running", "blocked", 2, Now.AddMinutes(1)),
        new("d", "Web", null, "Shell", "exited", "blocked", 1, Now),
        new("e", "Web", null, "Shell", "running", "idle", 0, null),
        new("f", "中文", null, "编译", "running", null, 2, null)
    ];

    [Theory]
    [InlineData("", "c,b,a,f")]
    [InlineData("sHeLL  web", "c,b")]
    [InlineData("backend main", "a")]
    [InlineData("中文 编译", "f")]
    [InlineData("missing", "")]
    public void Pending_filters_and_orders_sessions_needing_attention(string query, string expected)
        => Assert.Equal(expected, string.Join(',', PaletteDestination.Pending(Sessions, query).Select(s => s.Id)));
}
