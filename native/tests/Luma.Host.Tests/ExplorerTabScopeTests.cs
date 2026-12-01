using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;

public class ExplorerTabScopeTests
{
    [Fact]
    public async Task SelectedFolderTabIsReadFromActualFolderListNotHomeContentTabs()
    {
        using var fixture=new TabWindow();
        var hwnd=await fixture.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var strip=typeof(WindowsExplorerOpenPlatform).GetMethod("TabStrip",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[hwnd]);
        var method=typeof(WindowsExplorerOpenPlatform).GetMethod("SelectedFolderTab",BindingFlags.NonPublic|BindingFlags.Static);
        Assert.NotNull(method);
        var list=typeof(WindowsExplorerOpenPlatform).GetMethod("FolderList",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[strip]);
        var selected=(AutomationElement?)method.Invoke(null,[list]);
        Assert.NotNull(selected);
        Assert.Equal("Folder A",selected.Current.Name);
    }
    [Fact]
    public async Task MissingContainerSelectionCannotHideTheActualSelectedFolderTab()
    {
        using var fixture=new TabWindow(staleSelection:true);
        var hwnd=await fixture.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var platform=typeof(WindowsExplorerOpenPlatform);
        var strip=platform.GetMethod("TabStrip",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[hwnd]);
        var list=(AutomationElement)platform.GetMethod("FolderList",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[strip])!;
        fixture.SelectFolderTab(1);
        Assert.Empty(((SelectionPattern)list.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection());
        var selected=(AutomationElement)platform.GetMethod("SelectedFolderTab",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[list])!;
        Assert.Equal("Home",selected.Current.Name);
        Assert.True(((SelectionItemPattern)selected.GetCachedPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
    }
    [Fact]
    public async Task CachedFolderListKeepsSelectionLiveAndBatchesOldTabIdentities()
    {
        using var fixture=new TabWindow();
        var hwnd=await fixture.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var platform=typeof(WindowsExplorerOpenPlatform);
        var strip=platform.GetMethod("TabStrip",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[hwnd]);
        var list=(AutomationElement)platform.GetMethod("FolderList",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[strip])!;
        Assert.Equal("TabListView",list.GetCachedPropertyValue(AutomationElement.AutomationIdProperty));
        var tabs=(AutomationElement[])platform.GetMethod("ReadFolderTabs",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[list])!;
        foreach(var tab in tabs){
            Assert.Equal(tab.GetRuntimeId(),(int[])tab.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty));
        }
        fixture.SelectFolderTab(1);
        var selected=(AutomationElement)platform.GetMethod("SelectedFolderTab",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[list])!;
        Assert.Equal("Home",selected.Current.Name);
        Assert.Equal(selected.GetRuntimeId(),(int[])selected.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty));
        Assert.True(((SelectionItemPattern)selected.GetCachedPattern(SelectionItemPattern.Pattern)).Cached.IsSelected);
        Assert.True(((SelectionItemPattern)selected.GetCachedPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        fixture.SelectFolderTab(0);
        Assert.False(((SelectionItemPattern)selected.GetCachedPattern(SelectionItemPattern.Pattern)).Current.IsSelected);
        selected=(AutomationElement)platform.GetMethod("SelectedFolderTab",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[list])!;
        Assert.Equal("Folder A",selected.Current.Name);
    }
    [Fact]
    public async Task HomeContentTabsAreNotExplorerWindowTabs()
    {
        using var fixture=new TabWindow();
        var hwnd=await fixture.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var tabs=(AutomationElement[])typeof(WindowsExplorerOpenPlatform).GetMethod("Tabs",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[hwnd])!;
        Assert.Equal(new[]{"Folder A","Home"},tabs.Select(t=>t.Current.Name));
    }
    [Fact]
    public async Task InactiveOverlappingShellViewDoesNotConfirmTheSelectedTab()
    {
        using var fixture=new TabWindow(emptyRegion:false);
        var hwnd=await fixture.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var check=typeof(WindowsExplorerOpenPlatform).GetMethod("IsActiveView",BindingFlags.NonPublic|BindingFlags.Static)!;
        Assert.True(TabWindow.IsWindowVisible(fixture.InactiveView));
        Assert.True(TabWindow.IsWindowVisible(fixture.ActiveView));
        Assert.False((bool)check.Invoke(null,[hwnd,fixture.InactiveView])!);
        Assert.True((bool)check.Invoke(null,[hwnd,fixture.ActiveView])!);
    }
    [Fact]
    public async Task NewActiveBrowserHostIsIdentifiedIndependentlyOfFolderViewRegistration()
    {
        using var fixture=new TabWindow(emptyRegion:false);
        var hwnd=await fixture.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var check=typeof(WindowsExplorerOpenPlatform).GetMethod("IsActiveView",BindingFlags.NonPublic|BindingFlags.Static)!;
        var candidates=new[]{fixture.InactiveHost,fixture.ActiveHost}
            .Select(host=>(host,(bool)check.Invoke(null,[hwnd,host])!));
        Assert.Equal(fixture.ActiveHost,WindowsExplorerOpenPlatform.ResolveNewTabHost(
            new HashSet<nint>{fixture.InactiveHost},candidates,true));
    }

    // An offscreen, empty-region window exercises the real UIA query without input,
    // focus changes, Explorer mutation, or test helpers in production code.
    private sealed class TabWindow : IDisposable
    {
        public TaskCompletionSource<nint> Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public nint InactiveView,ActiveView,InactiveHost,ActiveHost;
        private Dispatcher? _dispatcher;
        private Window? _window;
        private TabControl? _folderTabs;
        private readonly Thread _thread;
        public TabWindow(bool emptyRegion=true,bool staleSelection=false)
        {
            _thread=new Thread(()=>
            {
                try
                {
                    _dispatcher=Dispatcher.CurrentDispatcher;
                    var contentTabs=new TabControl();
                    foreach(var name in new[]{"Recent files","Favorites","Shared"})contentTabs.Items.Add(new TabItem{Header=name});
                    var folderTabs=staleSelection ? new StaleSelectionTabs() : new TabControl();
                    _folderTabs=folderTabs;
                    AutomationProperties.SetAutomationId(folderTabs,"TabListView");
                    foreach(var name in new[]{"Folder A","Home"})folderTabs.Items.Add(new TabItem{Header=name});
                    var strip=new GroupBox{Content=folderTabs};AutomationProperties.SetAutomationId(strip,"TabView");
                    var content=new StackPanel();content.Children.Add(contentTabs);content.Children.Add(strip);
                    _window=new Window{Content=content,Width=600,Height=220,Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None};
                    if(emptyRegion)_window.SourceInitialized+=(_,_)=>{var h=new WindowInteropHelper(_window).Handle;SetWindowRgn(h,CreateRectRgn(0,0,0,0),true);};
                    _window.Show();var handle=new WindowInteropHelper(_window).Handle;
                    SetWindowPos(handle,0,-20000,-20000,0,0,0x15);
                    var first=CreateWindowEx(0,"STATIC","",0x50000000,0,0,200,100,handle,0,0,0);
                    InactiveHost=first;
                    InactiveView=CreateWindowEx(0,"STATIC","",0x50000000,20,20,100,60,first,0,0,0);
                    var second=CreateWindowEx(0,"STATIC","",0x50000000,0,0,200,100,handle,0,0,0);
                    ActiveHost=second;
                    ActiveView=CreateWindowEx(0,"STATIC","",0x50000000,20,20,100,60,second,0,0,0);
                    SetWindowPos(second,0,0,0,0,0,0x13); // selected tab's container comes to the front without activation
                    Ready.SetResult(handle);Dispatcher.Run();
                }
                catch(Exception ex){Ready.TrySetException(ex);}
            }){IsBackground=true};
            _thread.SetApartmentState(ApartmentState.STA);_thread.Start();
        }
        public void Dispose(){_dispatcher?.Invoke(()=>{_window?.Close();_dispatcher.InvokeShutdown();});_thread.Join(3000);}
        public void SelectFolderTab(int index)=>_dispatcher!.Invoke(()=>_folderTabs!.SelectedIndex=index);
        [DllImport("gdi32.dll")]private static extern nint CreateRectRgn(int left,int top,int right,int bottom);
        [DllImport("user32.dll")]private static extern int SetWindowRgn(nint window,nint region,bool redraw);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern nint CreateWindowEx(uint extended,string cls,string title,uint style,int x,int y,int width,int height,nint parent,nint menu,nint instance,nint param);
        [DllImport("user32.dll")]public static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")]private static extern bool SetWindowPos(nint window,nint after,int x,int y,int width,int height,uint flags);
    }
    private sealed class StaleSelectionTabs : TabControl
    {
        protected override AutomationPeer OnCreateAutomationPeer()=>new StaleSelectionPeer(this);
    }
    private sealed class StaleSelectionPeer(TabControl owner) : TabControlAutomationPeer(owner),ISelectionProvider
    {
        public override object GetPattern(PatternInterface patternInterface)=>patternInterface==PatternInterface.Selection ? this : base.GetPattern(patternInterface);
        bool ISelectionProvider.CanSelectMultiple=>false;
        bool ISelectionProvider.IsSelectionRequired=>true;
        IRawElementProviderSimple[] ISelectionProvider.GetSelection()=>[];
    }
}
