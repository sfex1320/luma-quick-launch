using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class DockCollapsePolicyTests
{
    [Theory]
    [InlineData(true,true,true,true)] [InlineData(true,false,true,false)]
    [InlineData(false,true,false,true)] [InlineData(false,false,false,false)]
    public void SwitchesAreIndependent(bool timed, bool clicks, bool timedExpected, bool clickExpected)
    {
        Assert.Equal(timedExpected,DockCollapsePolicy.TimedEnabled(timed,"leave"));
        Assert.Equal(clickExpected,DockCollapsePolicy.OutsideClick(clicks,true,false,false,1));
        Assert.False(DockCollapsePolicy.TimedEnabled(timed,"click"));
    }
    [Theory]
    [InlineData(1,true)] [InlineData(4,true)] [InlineData(0,false)] [InlineData(2,false)]
    [InlineData(8,false)] [InlineData(0x400,false)] [InlineData(0x800,false)]
    public void OnlyLeftOrRightDownCanCollapse(ushort flags,bool expected) => Assert.Equal(expected,DockCollapsePolicy.OutsideClick(true,true,false,false,flags));
    [Theory]
    [InlineData(false,true,false,false)] [InlineData(true,false,false,false)]
    [InlineData(true,true,true,false)] [InlineData(true,true,false,true)]
    public void DisabledHiddenInsideAndDragAreExempt(bool enabled,bool visible,bool inside,bool guarded) => Assert.False(DockCollapsePolicy.OutsideClick(enabled,visible,inside,guarded,1));
    [Theory]
    [InlineData(150)] [InlineData(750)] [InlineData(10000)]
    public void UsesElapsedTimeAndReturningOrPreferencesResetTheTimer(int delay)
    {
        var policy=new DockCollapsePolicy();
        Assert.False(policy.ObserveLeave(100,delay,true));
        Assert.False(policy.ObserveLeave(100+delay-1,delay,true));
        Assert.True(policy.ObserveLeave(100+delay,delay,true));
        Assert.False(policy.ObserveLeave(100+delay+1,delay,false));
        Assert.False(policy.ObserveLeave(100+delay+2,delay,true));
        policy.Reset();
        Assert.False(policy.ObserveLeave(100+delay*3,delay,true));
    }
}
