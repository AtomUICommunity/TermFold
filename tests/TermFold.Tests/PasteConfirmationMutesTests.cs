using TermFold.Desktop;
using TermFold.Protocol;

namespace TermFold.Tests;

public class PasteConfirmationMutesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_mute_holds_for_the_same_process_only()
    {
        var mutes = new PasteConfirmationMutes();
        mutes.Mute(new RunningProcess("a", 10, Start));

        Assert.True(mutes.IsMuted(new RunningProcess("a", 10, Start)));
        Assert.False(mutes.IsMuted(new RunningProcess("b", 10, Start)));
        Assert.False(mutes.IsMuted(new RunningProcess("a", 11, Start)));
        // The system may hand the same pid to the restarted program.
        Assert.False(mutes.IsMuted(new RunningProcess("a", 10, Start.AddSeconds(1))));
    }

    [Fact]
    public void An_unknown_process_is_never_muted()
    {
        var mutes = new PasteConfirmationMutes();
        mutes.Mute(null);
        Assert.False(mutes.IsMuted(null));
        Assert.Null(PasteConfirmationMutes.ProcessOf(null));
    }
}
