using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Desktop;
using Luma.Host.Services;
using Luma.Host.Windows;
using Xunit;
namespace Luma.Host.Tests;
public sealed class DesktopDockGenerationTests
{
    // Only managed session-boundary members are invoked. No Window/WebView constructor, HWND or real desktop is created.
    private static DockWindow Window()=> (DockWindow)RuntimeHelpers.GetUninitializedObject(typeof(DockWindow));
    private static void Boundary(DockWindow dock,bool recovery)
    {
        var method=typeof(DockWindow).GetMethod(recovery?"BeginRendererReload":"BeginNavigation",BindingFlags.Instance|BindingFlags.NonPublic);
        Assert.NotNull(method);method.Invoke(dock,recovery?null:new object[]{"https://luma.local/index.html?view=dock&mode=native"});
    }
    [Theory]
    [InlineData(false,false)] [InlineData(true,false)] [InlineData(false,true)] [InlineData(true,true)]
    public async Task ActualDockDocumentBoundaryCancelsUncommittedCoordinateAndCategoryWrites(bool recovery,bool save)
    {
        var dock=Window();var client=new DockResponseClient(dock);var platform=new Platform();var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));
        var state=new StateStore(dir);state.Load();using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(state,new LaunchService(state),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};router.Attach(client);
        var method=save?"desktop.saveCategories":"desktop.organize";var parameters=save?"""{"expectedRevision":0,"overrides":[{"id":"a","category":"design"}]}""":"""{"disableAutoArrange":false}""";
        var work=router.HandleMessage(client,$$"""{"protocol":1,"type":"request","id":"dock-generation","method":"{{method}}","params":{{parameters}}}""");
        Assert.True(platform.Capturing.Wait(5000));
        try{var before=client.SessionGeneration;Boundary(dock,recovery);Assert.True(client.SessionGeneration>before);}
        finally{platform.Continue.Set();await work.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Equal(0,platform.Positions);Assert.Equal(0,(await service.GetStatusAsync()).Revision);
        Assert.False(JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result").GetProperty(save?"saveAccepted":"completed").GetBoolean());
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ActualDockDocumentBoundaryAfterSubmissionKeepsCommittedVerificationAndDrain(bool recovery)
    {
        var dock=Window();var client=new DockResponseClient(dock);var platform=new Platform{BlockPosition=true};platform.Continue.Set();
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var state=new StateStore(dir);state.Load();using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(state,new LaunchService(state),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};router.Attach(client);
        var work=router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"dock-commit","method":"desktop.organize","params":{"disableAutoArrange":false}}""");
        Assert.True(platform.Positioned.Wait(5000));Task drain;
        try{var before=client.SessionGeneration;Boundary(dock,recovery);Assert.True(client.SessionGeneration>before);drain=service.ShutdownAsync();Assert.False(drain.IsCompleted);}
        finally{platform.Verify.Set();await work.WaitAsync(TimeSpan.FromSeconds(5));}
        await drain;await router.DrainDesktopResponsesAsync();var result=JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result");
        Assert.True(result.GetProperty("completed").GetBoolean(),result.ToString());Assert.Equal(1,result.GetProperty("verifiedCount").GetInt32());Assert.True(platform.Disposed);
    }
    private sealed class DockResponseClient(DockWindow dock):IHostClient
    {
        public string ClientId=>dock.ClientId;public long SessionGeneration=>((IHostClient)dock).SessionGeneration;public List<string> Sent=[];
        public void PostJson(string json)=>Sent.Add(json);public void Detach(){}
    }
    [Theory]
    [InlineData("desktop.getStatus")] [InlineData("desktop.organize")] [InlineData("desktop.restore")] [InlineData("desktop.saveCategories")]
    public async Task SlowDesktopRequestDoesNotBlockRealDockLayoutQueue(string method)
    {
        var queue=new DockMessageQueue();var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);bool synced=false;
        var desktop=queue.DispatchAsync("{\"protocol\":1,\"type\":\"request\",\"id\":\"slow\",\"method\":\""+method+"\",\"params\":{}}",_=>Task.CompletedTask,async()=>{started.SetResult(true);await release.Task;});await started.Task;
        var layout=queue.DispatchAsync("""{"protocol":1,"type":"request","id":"layout","method":"window.sync","params":{}}""",_=>Task.CompletedTask,()=>{synced=true;return Task.CompletedTask;});
        try{Assert.True(synced,"desktop IO must release the ordered layout lane before completion");}
        finally{release.TrySetResult(true);await Task.WhenAll(desktop,layout);}
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task QueuedMessageFromOldActualDockDocumentIsNotAdmittedAfterBoundary(bool recovery)
    {
        var dock=Window();var source=(IHostClient)dock;var generation=source.SessionGeneration;var queue=new DockMessageQueue();
        var preparing=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);int oldPageRoutes=0;
        var first=queue.DispatchAsync("""{"protocol":1,"type":"request","id":"first","method":"window.sync","params":{}}""",async _=>{preparing.SetResult(true);await release.Task;},()=>Task.CompletedTask);await preparing.Task;
        var old=queue.DispatchAsync("""{"protocol":1,"type":"request","id":"old","method":"app.getState","params":{}}""",_=>Task.CompletedTask,()=>{oldPageRoutes++;return Task.CompletedTask;},()=>source.SessionGeneration==generation);
        Boundary(dock,recovery);release.SetResult(true);await Task.WhenAll(first,old);Assert.Equal(0,oldPageRoutes);
    }
    private sealed class Platform:IDesktopPlatform
    {
        public readonly ManualResetEventSlim Capturing=new(),Continue=new(),Positioned=new(),Verify=new();public bool BlockPosition,Disposed;public int Positions;
        private DesktopScene scene=new("fixture",100,100,0,0,[new("a",0,0,1000,1000)],[new("a","A.exe","app",null,400,400)],false);
        public DesktopScene Capture(){Capturing.Set();Continue.Wait(5000);return scene;}
        public void Position(IReadOnlyList<DesktopPlacement> placements){Positions++;scene=scene with{Items=scene.Items.Select(i=>placements.FirstOrDefault(p=>p.Id==i.Id) is {} p?i with{X=p.X,Y=p.Y}:i).ToArray()};Positioned.Set();if(BlockPosition)Verify.Wait(5000);}
        public void SetAutoArrange(bool enabled)=>scene=scene with{AutoArrange=enabled};public void Dispose()=>Disposed=true;
    }
}
