using System.Reflection;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class DockMouseLifecycleTests
{
    [Fact]
    public void TimedPointerChecksOnlyRunForAnExpandedDockWithTimedCollapse() => Sta(() =>
    {
        using var edge = new EdgeActivation(() => IntPtr.Zero, () => []);
        var timer = (System.Windows.Threading.DispatcherTimer)typeof(EdgeActivation)
            .GetField("_collapseTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(edge)!;
        edge.ApplyPreferences(new Preferences { EdgeCollapseMode = "click", CollapseOnOutsideClick = false });
        SetVisible(edge);
        edge.NotifyDockShown();
        Assert.False(timer.IsEnabled);
        edge.ApplyPreferences(new Preferences { EdgeCollapseMode = "leave", CollapseOnOutsideClick = false });
        Assert.True(timer.IsEnabled);
        edge.AutoCollapseEnabled = false;
        Assert.False(timer.IsEnabled);
        edge.AutoCollapseEnabled = true;
        Assert.True(timer.IsEnabled);
        edge.NotifyDockHidden();
        Assert.False(timer.IsEnabled);
    });

    [Fact]
    public void RefusesToReplaceExistingMouseOwnerAndDoesNotRemoveItsRegistration() => Sta(() =>
    {
        using var first = new DockMouseInput(_ => { });
        first.SetActive(true); Assert.True(first.Registered);
        using (var second = new DockMouseInput(_ => { }))
        { second.SetActive(true); Assert.False(second.Registered); }
        Assert.Equal(first.Handle,Assert.Single(DockMouseInput.Registrations(),d=>d.UsagePage==1&&d.Usage==2).Target);
        first.Dispose(); AssertNoMouse();
    });
    [Theory]
    [InlineData("pointer-leave", true)] [InlineData("outside-click", false)]
    public void OnlyOutsideClickClosingIgnoresLaunchBusy(string reason, bool reverses) => Sta(() =>
    {
        using var edge = new EdgeActivation(() => IntPtr.Zero, () => [], () => true);
        edge.ApplyPreferences(new Preferences { HoverReopensClosing = true });
        var layout = new EdgeActivation.HotspotLayout(-100000,-100000,1,1,new IntPtr(-999),new System.Windows.Rect(0,0,10,10),1);
        typeof(EdgeActivation).GetField("_active",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(edge,layout);
        SetVisible(edge); edge.NotifyDockShown();
        var shows = 0; edge.ShowDockRequested += _ => shows++;
        typeof(EdgeActivation).GetMethod("RequestHide",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(edge,[reason]);
        typeof(EdgeActivation).GetMethod("CheckCollapse",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(edge,[]);
        Assert.Equal(reverses ? 1 : 0,shows);
    });
    [Fact]
    public void OnlyConfirmedExpandedRegistersMouseAndHidePausePreferenceDisposeRemoveIt() => Sta(() =>
    {
        AssertNoMouse();
        using var edge=new EdgeActivation(()=>IntPtr.Zero,()=>[]);
        edge.NotifyDockShown(); AssertNoMouse();
        SetVisible(edge); AssertNoMouse(); // Show request alone is insufficient.
        edge.NotifyDockShown(); AssertMouse();
        edge.ApplyPreferences(new Preferences{CollapseOnOutsideClick=false}); AssertNoMouse();
        edge.ApplyPreferences(new Preferences{CollapseOnOutsideClick=true}); AssertMouse();
        edge.NotifyDockHidden(); AssertNoMouse();
        SetVisible(edge); edge.NotifyDockShown(); AssertMouse(); edge.SetPaused(true); AssertNoMouse();
        edge.NotifyDockHidden(); edge.SetPaused(false);
        SetVisible(edge); edge.NotifyDockShown(); AssertMouse(); edge.Dispose(); AssertNoMouse();
    });
    [Fact]
    public void InsideRegionsAndDragAreExemptButLaunchBusyDoesNotDefeatOutsideClick() => Sta(() =>
    {
        var inside=true; var guarded=false; var hides=0;
        using var edge=new EdgeActivation(()=>IntPtr.Zero,()=>[],()=>true,(_,_)=>inside,()=>guarded);
        edge.AutoCollapseEnabled=false;
        edge.ApplyPreferences(new Preferences{EdgeCollapseMode="click"});
        edge.HideDockRequested+=()=>hides++;
        SetVisible(edge); edge.NotifyDockShown();
        Buttons(edge,1); Assert.Equal(0,hides); // Toolbar, submenu and history all enter through physical native region callback.
        inside=false; guarded=true; Buttons(edge,4); Assert.Equal(0,hides);
        guarded=false;
        foreach(ushort flags in new ushort[]{0,2,8,0x400,0x800}) Buttons(edge,flags);
        Assert.Equal(0,hides);
        Buttons(edge,4); Assert.Equal(1,hides); AssertNoMouse();
        Buttons(edge,1); Assert.Equal(1,hides); // Closing is idempotent and no longer monitors.
    });
    [Fact]
    public void MousePacketReadsOnlyButtonFlagsFromCompleteMouseEvents()
    {
        var header = 8u + (uint)IntPtr.Size * 2;
        var length = header + 24;
        Assert.Equal(header + 4, (uint)System.Runtime.InteropServices.Marshal.OffsetOf<DockMouseInput.MousePacket>("Buttons").ToInt32());
        Assert.Equal(1024, System.Runtime.InteropServices.Marshal.SizeOf<DockMouseInput.MousePacket>());
        var packet = new DockMouseInput.MousePacket { Size = length, Buttons = 0x00780005 };
        Assert.True(packet.TryGetButtons(length, out var flags));
        Assert.Equal((ushort)5, flags);
        Assert.False(packet.TryGetButtons(length - 1, out _));
        Assert.False(packet.TryGetButtons(uint.MaxValue, out _));
        packet.Type = 1;
        Assert.False(packet.TryGetButtons(length, out _));
    }
    [Fact]
    public void InvalidRawPacketIsIgnoredAndOutsideMouseStillCloses() => Sta(() =>
    {
        Assert.False(DockMouseInput.TryReadButtons(IntPtr.Zero,out _));
        Assert.True(Luma.Host.Interop.Win32.GetCursorPos(out var cursor));
        var hides=0;
        using var edge=new EdgeActivation(()=>IntPtr.Zero,()=>[]);
        edge.HideDockRequested+=()=>hides++;
        SetVisible(edge);edge.NotifyDockShown();Buttons(edge,1); Assert.Equal(1,hides);
    });
    private static void Buttons(EdgeActivation edge,ushort flags)=>typeof(EdgeActivation).GetMethod("OnMouseButtons",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(edge,[flags]);
    private static void SetVisible(EdgeActivation edge)=>typeof(EdgeActivation).GetProperty(nameof(EdgeActivation.DockVisible))!.SetValue(edge,true);
    private static void AssertNoMouse()=>Assert.DoesNotContain(DockMouseInput.Registrations(),d=>d.UsagePage==1&&d.Usage==2);
    private static void AssertMouse()
    {
        var mouse=Assert.Single(DockMouseInput.Registrations(),d=>d.UsagePage==1&&d.Usage==2);
        Assert.Equal(0x100u,mouse.Flags);Assert.NotEqual(IntPtr.Zero,mouse.Target);
        Assert.DoesNotContain(DockMouseInput.Registrations(),d=>d.UsagePage==1&&d.Usage==6);
    }
    private static void Sta(Action action)
    {
        Exception? error=null;var worker=new Thread(()=>{try{action();}catch(Exception ex){error=ex;}});
        worker.SetApartmentState(ApartmentState.STA);worker.Start();Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}

