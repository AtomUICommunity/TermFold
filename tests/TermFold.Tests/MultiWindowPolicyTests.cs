using TermFold.Desktop;

namespace TermFold.Tests;

public sealed class MultiWindowPolicyTests
{
    [Fact]
    public void Session_claim_claim_transfer_release_and_reentrancy()
    {
        SessionWindowClaimTable.ClearForTests();
        try
        {
            var primary = new object();
            var secondary = new object();
            Assert.True(SessionWindowClaimTable.TryClaim("s1", primary));
            // Re-claiming by the same window is idempotent.
            Assert.True(SessionWindowClaimTable.TryClaim("s1", primary));
            // A second window cannot take a claimed session directly.
            Assert.False(SessionWindowClaimTable.TryClaim("s1", secondary));
            Assert.Same(primary, SessionWindowClaimTable.OwnerOf("s1"));
            Assert.True(SessionWindowClaimTable.IsClaimedByOther("s1", secondary));
            Assert.False(SessionWindowClaimTable.IsClaimedByOther("s1", primary));

            // Transfer requires the current owner and moves the claim atomically.
            Assert.False(SessionWindowClaimTable.Transfer("s1", secondary, primary));
            Assert.True(SessionWindowClaimTable.Transfer("s1", primary, secondary));
            Assert.Same(secondary, SessionWindowClaimTable.OwnerOf("s1"));
            Assert.Equal(["s1"], SessionWindowClaimTable.ClaimsOf(secondary));

            // A non-owner cannot release it.
            SessionWindowClaimTable.Release("s1", primary);
            Assert.Same(secondary, SessionWindowClaimTable.OwnerOf("s1"));
            SessionWindowClaimTable.Release("s1", secondary);
            Assert.Null(SessionWindowClaimTable.OwnerOf("s1"));

            // Released sessions can be claimed again, and ReleaseAll only drops that owner's claims.
            Assert.True(SessionWindowClaimTable.TryClaim("s1", primary));
            Assert.True(SessionWindowClaimTable.TryClaim("s2", primary));
            Assert.True(SessionWindowClaimTable.TryClaim("s3", secondary));
            SessionWindowClaimTable.ReleaseAll(primary);
            Assert.Null(SessionWindowClaimTable.OwnerOf("s1"));
            Assert.Null(SessionWindowClaimTable.OwnerOf("s2"));
            Assert.Same(secondary, SessionWindowClaimTable.OwnerOf("s3"));
        }
        finally { SessionWindowClaimTable.ClearForTests(); }
    }

    [Fact]
    public void Secondary_window_close_does_not_stop_host_or_own_primary_concerns()
    {
        Assert.False(MultiWindowPolicy.ShouldStopHostOnClose(isPrimaryWindow: false));
        Assert.True(MultiWindowPolicy.ShouldStopHostOnClose(isPrimaryWindow: true));
        Assert.False(MultiWindowPolicy.ShouldPersistLayout(isPrimaryWindow: false));
        Assert.True(MultiWindowPolicy.ShouldPersistLayout(isPrimaryWindow: true));
        Assert.False(MultiWindowPolicy.ShouldOwnTray(isPrimaryWindow: false));
        Assert.True(MultiWindowPolicy.ShouldOwnTray(isPrimaryWindow: true));
        Assert.False(MultiWindowPolicy.ShouldRunUpdateChecks(isPrimaryWindow: false));
        Assert.True(MultiWindowPolicy.ShouldRunUpdateChecks(isPrimaryWindow: true));
        Assert.False(MultiWindowPolicy.ShouldRunHostEventSubscription(isPrimaryWindow: false));
        Assert.True(MultiWindowPolicy.ShouldRunHostEventSubscription(isPrimaryWindow: true));
    }
}
