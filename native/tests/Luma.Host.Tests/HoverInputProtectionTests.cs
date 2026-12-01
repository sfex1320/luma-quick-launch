using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;

public class HoverInputProtectionTests
{
    [Theory]
    [InlineData(0x41)] // ordinary A
    [InlineData(0x20)] // Space
    [InlineData(0xE5)] // IME PROCESSKEY
    public void OrdinaryTypingBlocksDwellWithoutChangingCollapseKeys(int key)
    {
        short State(int value) => value == key ? unchecked((short)0x8000) : (short)0;
        Assert.True(HoverInputProtection.HasPressedKeys(State));
        Assert.False(EdgeActivation.HasPressedInput(State));
    }
    [Fact]
    public void InputAfterMouseCannotRevealLaterWithoutNewMove()
    {
        var dwell = new HoverDwellIntent();
        dwell.Observe(800, 0, 100);
        Assert.False(HoverInputProtection.Allows(false, 100, 120));
        dwell.Reset();
        Assert.False(dwell.IsReadyAt(800, 0, 800));
        Assert.True(HoverInputProtection.Allows(false, 900, 900));
        Assert.False(HoverInputProtection.Allows(true, 900, 900));
    }
    [Fact]
    public void WraparoundStillRejectsNewerInput()
    {
        Assert.False(HoverInputProtection.Allows(false, uint.MaxValue - 10, 5));
        Assert.True(HoverInputProtection.Allows(false, 5, uint.MaxValue - 10));
    }
    [Fact]
    public void EnlargedRegionCannotReverseAtStaticPointer()
    {
        Assert.False(CloseReentryIntent.Allows(800, 0, 800, 0, true));
        Assert.True(CloseReentryIntent.Allows(800, 50, 800, 0, true));
        Assert.False(CloseReentryIntent.Allows(800, 50, 800, 0, false));
    }
    [Fact]
    public void DwellAgeTracksAnchorRatherThanLatestSmallJitterMessage()
    {
        var dwell = new HoverDwellIntent(); dwell.Observe(800, 0, 100);
        dwell.Observe(802, 2, 420);
        Assert.Equal(350, dwell.AgeAt(450));
        dwell.Observe(804, 0, 460);
        Assert.Equal(40, dwell.AgeAt(500));
        dwell.Reset(); Assert.Null(dwell.AgeAt(900));
    }
    [Theory]
    [InlineData(false, false, 100u, 100u, "sampling-unavailable")]
    [InlineData(true, true, 100u, 100u, "pressed-input")]
    [InlineData(true, false, 100u, 120u, "newer-input")]
    [InlineData(true, false, 100u, 100u, null)]
    public void InputRejectionReasonDistinguishesSamplingKeysAndTime(bool sampled, bool pressed, uint mouse, uint input, string? reason) =>
        Assert.Equal(reason, HoverInputProtection.RejectionReason(sampled, pressed, mouse, input));
}
