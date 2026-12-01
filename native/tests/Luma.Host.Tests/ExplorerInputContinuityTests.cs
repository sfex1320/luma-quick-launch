using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;

public class ExplorerInputContinuityTests
{
    [Fact]
    public void PointerMayLeaveTheClickedButtonDuringAnExplicitOpen()
    {
        var input=new ExplorerInputContinuity(100,(800,40));
        Assert.True(input.Allows(120,(850,90),false));
        Assert.True(input.Allows(150,(960,200),false));
        Assert.True(input.Allows(150,(960,200),false));
    }
    [Fact]
    public void NewInputWithoutPointerMovementStopsTheOpenEvenAfterAnEarlierMove()
    {
        var input=new ExplorerInputContinuity(100,(800,40));
        Assert.True(input.Allows(120,(850,90),false));
        Assert.False(input.Allows(130,(850,90),false));
        Assert.False(input.Allows(140,(960,200),false));
    }
    [Fact]
    public void PressedInputStopsTheOperationEvenWhenThePointerAlsoMoves()
    {
        var input=new ExplorerInputContinuity(100,(800,40));
        Assert.False(input.Allows(120,(850,90),true));
        Assert.False(input.Allows(130,(900,100),false));
    }
    [Fact]
    public void SamplingFailureCannotAuthorizeInputChanges()
    {
        Assert.False(new ExplorerInputContinuity(null,(0,0)).Allows(10,(1,1),false));
        Assert.False(new ExplorerInputContinuity(10,null).Allows(10,(1,1),false));
        Assert.False(new ExplorerInputContinuity(10,(0,0)).Allows(null,(1,1),false));
        Assert.False(new ExplorerInputContinuity(10,(0,0)).Allows(11,null,false));
    }
    [Fact]
    public void PointerSamplingWithTheSameTickDoesNotMaskLaterStationaryInput()
    {
        var input=new ExplorerInputContinuity(100,(800,40));
        Assert.True(input.Allows(100,(850,90),false));
        Assert.False(input.Allows(120,(850,90),false));
    }
    [Fact]
    public void InputTickWrapDoesNotTurnNormalMovementIntoCancellation()
    {
        var input=new ExplorerInputContinuity(uint.MaxValue-1,(800,40));
        Assert.True(input.Allows(1,(850,90),false));
        Assert.False(input.Allows(2,(850,90),false));
    }
    [Fact]
    public void TheHoverRuleStillRejectsNewInput()
    {
        Assert.False(HoverInputProtection.Allows(false,100,120));
    }
}
