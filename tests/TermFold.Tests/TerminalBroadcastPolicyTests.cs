using Iciclecreek.Terminal;
using TermFold.Desktop;

namespace TermFold.Tests;

public class TerminalBroadcastPolicyTests
{
    [Theory]
    [InlineData(TerminalInputKind.Key, true)]
    [InlineData(TerminalInputKind.Paste, false)]
    [InlineData(TerminalInputKind.Host, true)]
    [InlineData(TerminalInputKind.Edit, false)]
    [InlineData(TerminalInputKind.Mouse, false)]
    [InlineData(TerminalInputKind.Focus, false)]
    [InlineData(TerminalInputKind.Reply, false)]
    public void Only_what_the_user_sent_is_broadcast(TerminalInputKind kind, bool expected) =>
        Assert.Equal(expected, TerminalBroadcastPolicy.IsBroadcast(kind));
}
