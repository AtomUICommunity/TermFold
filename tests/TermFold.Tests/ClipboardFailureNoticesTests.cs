using Iciclecreek.Terminal;
using TermFold.Desktop;

namespace TermFold.Tests;

public class ClipboardFailureNoticesTests
{
    private sealed class FakeTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    [Fact]
    public void Every_explicit_failure_is_shown()
    {
        var notices = new ClipboardFailureNotices(new FakeTime());
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: false));
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: false));
        Assert.True(notices.ShouldShow(ClipboardOperation.Paste, automatic: false));
    }

    [Fact]
    public void Automatic_copies_are_limited()
    {
        var time = new FakeTime();
        var notices = new ClipboardFailureNotices(time);
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: true));
        time.Advance(ClipboardFailureNotices.AutomaticInterval - TimeSpan.FromSeconds(1));
        Assert.False(notices.ShouldShow(ClipboardOperation.Copy, automatic: true));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(notices.ShouldShow(ClipboardOperation.Copy, automatic: true));
    }

    [Theory]
    [InlineData(ClipboardOperation.ProgramRead)]
    [InlineData(ClipboardOperation.ProgramWrite)]
    public void Program_requests_stay_quiet(ClipboardOperation operation) =>
        Assert.False(new ClipboardFailureNotices(new FakeTime()).ShouldShow(operation, automatic: false));
}
