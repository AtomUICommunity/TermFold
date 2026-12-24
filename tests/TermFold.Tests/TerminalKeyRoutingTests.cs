using Avalonia.Input;
using Iciclecreek.Terminal;

namespace TermFold.Tests;

public class TerminalKeyRoutingTests
{
    // Expected is the name because the enum is internal and a public test method cannot take it.
    [Theory]
    [InlineData(false, false, true, false, "PassThrough")]
    [InlineData(true, false, false, false, "PassThrough")]
    [InlineData(true, false, true, true, "ClearOnly")]
    [InlineData(true, false, true, false, "CopyAndClear")]
    [InlineData(false, true, false, false, "Swallow")]
    [InlineData(false, true, true, true, "CopyAndKeep")]
    [InlineData(false, true, true, false, "CopyAndKeep")]
    [InlineData(true, true, false, false, "PassThrough")]
    [InlineData(true, true, true, false, "CopyAndClear")]
    public void Copy_keys(bool interrupt, bool copy, bool selected, bool blank, string expected) =>
        Assert.Equal(expected, CopyKeyRouting.Decide(interrupt, copy, selected, blank).ToString());

    [Fact]
    public void A_held_key_is_released_once()
    {
        var held = new HeldKeySet();
        Assert.True(held.Add(PhysicalKey.C, Key.C));
        Assert.False(held.Add(PhysicalKey.C, Key.C));
        Assert.True(held.Contains(PhysicalKey.C, Key.C));
        Assert.True(held.Remove(PhysicalKey.C, Key.C));
        Assert.False(held.Remove(PhysicalKey.C, Key.C));
    }

    [Fact]
    public void A_physical_key_matches_when_its_logical_key_changed()
    {
        var held = new HeldKeySet();
        held.Add(PhysicalKey.NumPad7, Key.Home);
        Assert.True(held.Remove(PhysicalKey.NumPad7, Key.NumPad7));
    }

    [Fact]
    public void Keys_without_a_physical_key_are_told_apart_by_logical_key()
    {
        var held = new HeldKeySet();
        held.Add(PhysicalKey.None, Key.C);
        Assert.False(held.Contains(PhysicalKey.None, Key.V));
        held.Clear();
        Assert.False(held.Contains(PhysicalKey.None, Key.C));
    }
}
