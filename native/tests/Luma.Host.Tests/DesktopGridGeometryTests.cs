using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopGridGeometryTests
{
    private static DesktopItem Item(string id,int x,int y)=>new(id,id,"document",null,x,y);
    private static DesktopScene Scene(params DesktopItem[] items)=>new("desktop",112,169,0,0,
        [new("left",0,0,3840,2088),new("right",3840,0,7680,2088)],items,false);

    [Fact] public void ActualNativeSnapOffsetsAreIndependentPerMonitor()
    {
        var resolved=DesktopGridGeometry.Resolve(Scene(Item("left",11,2),Item("right",3851,171)),true);
        Assert.Equal(11,resolved.Areas[0].GridOriginX);Assert.Equal(43,resolved.Areas[1].GridOriginX);
        Assert.All(resolved.Areas,a=>Assert.Equal(2,a.GridOriginY));
    }
    [Fact] public void EmptyMonitorUsesUnambiguousLocalOffsetRatherThanOtherAbsolutePhase()
    {
        var resolved=DesktopGridGeometry.Resolve(Scene(Item("right",3851,2)),true);
        Assert.Equal(11,resolved.Areas[0].GridOriginX);Assert.Equal(43,resolved.Areas[1].GridOriginX);
    }
    [Fact] public void MovingPopulationDoesNotChangeEffectiveTopology()
    {
        var before=DesktopGridGeometry.Resolve(Scene(Item("a",3851,2),Item("b",3963,2)),true);
        var after=DesktopGridGeometry.Resolve(Scene(Item("a",11,2),Item("b",235,2)),true);
        Assert.True(DesktopSceneChecks.Topology(before,after));
    }
    [Fact] public void InconsistentSnapOffsetsOnOneMonitorRemainRejected()
        =>Assert.Throws<NotSupportedException>(()=>DesktopGridGeometry.Resolve(Scene(Item("a",3851,2),Item("b",3852,171)),true));
    [Fact] public void DifferentOccupiedLocalOffsetsCannotGuessAnEmptyMonitor()
    {
        var scene=Scene(Item("a",11,2),Item("b",3852,2)) with {Areas=[new("left",0,0,3840,2088),new("right",3840,0,7680,2088),new("empty",7680,0,11520,2088)]};
        Assert.Throws<NotSupportedException>(()=>DesktopGridGeometry.Resolve(scene,true));
    }
    [Fact] public void NonAlignedOffsetsUseDeterministicPerMonitorDominance()
    {
        var resolved=DesktopGridGeometry.Resolve(Scene(Item("a",3851,2),Item("b",3963,2),Item("c",3852,3)),false);
        Assert.Equal(43,resolved.Areas[1].GridOriginX);Assert.Equal(11,resolved.Areas[0].GridOriginX);
    }
    [Fact] public void NegativeAndVerticalAreasUseLocalModulo()
    {
        var scene=Scene(Item("a",-3829,-2158),Item("b",11,2)) with {Areas=[new("negative",-3840,-2160,0,-72),new("positive",0,0,3840,2088)]};
        var resolved=DesktopGridGeometry.Resolve(scene,true);
        Assert.Equal(91,resolved.Areas[0].GridOriginX);Assert.Equal(39,resolved.Areas[0].GridOriginY);
    }
    [Fact] public void LegacyEmptyAreaDoesNotBlockOldSnapshotRestore()
    {
        var old=Scene(Item("a",3851,2)) with {OriginX=43,OriginY=2};
        var current=old with {Areas=[old.Areas[0] with {GridOriginX=11,GridOriginY=2},old.Areas[1] with {GridOriginX=43,GridOriginY=2}]};
        Assert.True(DesktopSceneChecks.Topology(old,current));Assert.True(DesktopSceneChecks.Same(old,current));
    }
    [Fact] public void LegacyOccupiedAreaStillRequiresMatchingPhase()
    {
        var old=Scene(Item("a",3851,2)) with {OriginX=43,OriginY=2};
        var wrong=old with {Areas=[old.Areas[0] with {GridOriginX=11,GridOriginY=2},old.Areas[1] with {GridOriginX=44,GridOriginY=2}]};
        Assert.False(DesktopSceneChecks.Topology(old,wrong));
    }
    [Theory]
    [InlineData(11,43,true)]
    [InlineData(12,43,false)]
    [InlineData(11,44,false)]
    public void LegacyNonSnapOccupiedAreasUseTheirSavedCoordinatePhases(int leftPhase,int rightPhase,bool expected)
    {
        // Old non-snap Capture accepted different absolute residues and retained only
        // the global dominant residue: two right-screen icons make that scalar 43.
        var old=Scene(Item("a",11,2),Item("b",3851,2),Item("c",3963,2)) with {OriginX=43,OriginY=2};
        var current=old with {Areas=[old.Areas[0] with {GridOriginX=leftPhase,GridOriginY=2},
            old.Areas[1] with {GridOriginX=rightPhase,GridOriginY=2}]};
        Assert.Equal(expected,DesktopSceneChecks.Topology(old,current));
        Assert.Equal(expected,DesktopSceneChecks.Topology(current,old));
        Assert.Equal(expected,DesktopSceneChecks.Same(old,current));
    }
    [Fact]
    public void LegacyNonSnapTiedOffsetsUseTheSameLocalTieBreakAsCapture()
    {
        // Right screen local residues 20/80 map to absolute residues 52/0.
        // Ties must choose local 20 in both capture and legacy reconstruction.
        var old=Scene(Item("a",11,2),Item("b",3860,2),Item("c",3920,2)) with {OriginX=11,OriginY=2};
        var current=DesktopGridGeometry.Resolve(old,false);
        Assert.Equal(52,current.Areas[1].GridOriginX);
        Assert.True(DesktopSceneChecks.Topology(old,current));
        Assert.True(DesktopSceneChecks.Topology(current,old));
        Assert.True(DesktopSceneChecks.Same(old,current));
    }
    [Theory][InlineData(16777217,0)][InlineData(0,-16777217)]
    public void PersistedAreaPhaseBoundsAreValidated(int x,int y)
    {
        var scene=Scene(Item("a",3851,2));scene=scene with {Areas=[scene.Areas[0] with {GridOriginX=x,GridOriginY=y},scene.Areas[1]]};
        Assert.Throws<System.IO.InvalidDataException>(()=>DesktopSceneChecks.Validate(scene));
    }
}
