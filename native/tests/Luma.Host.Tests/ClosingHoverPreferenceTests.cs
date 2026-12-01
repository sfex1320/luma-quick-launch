using System.Reflection;
using System.Windows;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Luma.Host.Windows;
using Xunit;

namespace Luma.Host.Tests;
public class ClosingHoverPreferenceTests
{
    [Theory]
    [InlineData("hover", null, false)]
    [InlineData("hover", false, false)]
    [InlineData("hover", true, true)]
    [InlineData("click", true, false)]
    [InlineData("shortcut", true, false)]
    public void PassiveReentryOnlyReversesAnOptedInHoverExit(string mode,bool? allow,bool expected)
    {
        // No HWND, GUI, pointer control or message pump. Native reads are read-only;
        // the deliberately fictitious monitor cannot equal a fullscreen monitor.
        var layout=new EdgeActivation.HotspotLayout(0,0,640,4,new IntPtr(-999),new Rect(0,0,1000,1000),1);
        using var edge=new EdgeActivation(()=>IntPtr.Zero,()=>new[]{layout});
        edge.ApplyPreferences(new Preferences {EdgeActivationMode=mode,HoverReopensClosing=allow});
        var state=new DockVisibilityState();
        edge.ShowDockRequested+=_=>{state.RequestShow();state.Acknowledge(true,state.VisibilityId);};
        edge.HideDockRequested+=()=>state.RequestHide();
        edge.TriggerFromTray();
        typeof(EdgeActivation).GetMethod("RequestHide",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(edge,new object[]{"host"});
        var exitId=state.VisibilityId;
        edge.CancelClose("physical-region");
        Assert.Equal(expected?DockVisibilityPhase.Visible:DockVisibilityPhase.Closing,state.Phase);
        Assert.Equal(!expected,state.AcceptsSync(exitId));
    }
}
