using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Desktop;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public sealed class DesktopOrganizerBridgeTests
{
    [Theory]
    [InlineData("desktop.getStatus", "{\"extra\":true}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":6,\"selectionMode\":\"automatic\"}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":6,\"selectionMode\":\"wrong\",\"allowCrossScreen\":false}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":6,\"selectionMode\":\"automatic\",\"allowCrossScreen\":\"false\"}")]
    [InlineData("desktop.restore", "null")]
    [InlineData("desktop.organize", "{}")]
    [InlineData("desktop.organize", "{\"disableAutoArrange\":true,\"disableAutoArrange\":false}")]
    [InlineData("desktop.organize", "{\"disableAutoArrange\":\"true\"}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":0,\"overrides\":[{\"id\":\"a\",\"category\":\"system\"}]}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":0,\"overrides\":[{\"id\":\"a\",\"category\":\"apps\",\"extra\":1}]}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":-1,\"overrides\":[]}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":1.5,\"overrides\":[]}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":0,\"overrides\":null}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":0,\"overrides\":[{\"id\":\"a\",\"category\":\"apps\"},{\"id\":\"a\",\"category\":\"design\"}]}")]
    [InlineData("desktop.saveCategories", "{\"expectedRevision\":0,\"overrides\":[{\"id\":\"a\",\"id\":\"b\",\"category\":\"apps\"}]}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":0}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":13}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":1.5}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":\"6\"}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":-1,\"categoryCount\":6}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":6,\"extra\":true}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"categoryCount\":6,\"categoryCount\":7}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0,\"expectedRevision\":1,\"categoryCount\":6}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":0}")]
    [InlineData("desktop.saveOptions", "{\"categoryCount\":6}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":\"0\",\"categoryCount\":6}")]
    [InlineData("desktop.saveOptions", "{\"expectedRevision\":1.5,\"categoryCount\":6}")]
    [InlineData("desktop.saveOptions", "null")]
    public async Task InvalidParametersRejectBeforeDesktopAdmission(string method,string parameters)
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));
        var store=new StateStore(dir);store.Load();var client=new FakeClient("desktop");
        int captures=0;using var service=new DesktopOrganizerService(dir,()=>{captures++;return new Platform();});
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};router.Attach(client);
        await router.HandleMessage(client,$$"""{"protocol":1,"type":"request","id":"test","method":"{{method}}","params":{{parameters}}}""");
        var reply=JsonDocument.Parse(client.Sent.Last()).RootElement;
        Assert.Equal("INVALID_REQUEST",reply.GetProperty("error").GetProperty("code").GetString());
        Assert.False(File.Exists(Path.Combine(dir,"desktop-organizer.json")));
        Assert.Equal(0,captures);
    }
    [Fact]
    public async Task StatusRequiresAttachedClientAndInjectableDesktopService()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync());
        var property=typeof(BridgeRouter).GetProperty("DesktopOrganizer");Assert.NotNull(property);
        using var service=new DesktopOrganizerService(dir,()=>new Platform());property.SetValue(router,service);
        var client=new FakeClient("desktop");
        const string raw="""{"protocol":1,"type":"request","id":"status","method":"desktop.getStatus","params":{}}""";
        await router.HandleMessage(client,raw);Assert.False(JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("ok").GetBoolean());
        router.Attach(client);await router.HandleMessage(client,raw);
        var status=JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result");
        Assert.True(status.GetProperty("available").GetBoolean());Assert.False(status.GetProperty("saveAccepted").GetBoolean());
        Assert.Equal("apps",status.GetProperty("entries")[0].GetProperty("detectedCategory").GetString());
    }
    private sealed class Platform:IDesktopPlatform
    {
        public DesktopScene Capture()=>new("fixture",100,100,0,0,[new("a",0,0,1000,1000)],[new("a","A.exe","app",null,400,400)],false);
        public void Position(IReadOnlyList<DesktopPlacement> positions)=>throw new InvalidOperationException("status cannot position");
        public void SetAutoArrange(bool enabled)=>throw new InvalidOperationException();public void Dispose(){}
    }
    [Fact]
    public async Task IndustryOptionsRoundTripAndLegacySavePreservesScreenChoice()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        using var service=new DesktopOrganizerService(dir,()=>new Platform());
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};
        var client=new FakeClient("desktop");router.Attach(client);
        await router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"industry","method":"desktop.saveOptions","params":{"expectedRevision":0,"categoryCount":6,"selectionMode":"automatic","allowCrossScreen":true}}""");
        var first=JsonDocument.Parse(client.Sent.Last()).RootElement;
        Assert.True(first.GetProperty("ok").GetBoolean(),first.ToString());
        var result=first.GetProperty("result");Assert.True(result.GetProperty("saveAccepted").GetBoolean());
        Assert.Equal("automatic",result.GetProperty("selectionMode").GetString());Assert.True(result.GetProperty("allowCrossScreen").GetBoolean());
        Assert.False(result.GetProperty("populationCoverageVerified").GetBoolean());
        await router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"legacy","method":"desktop.saveOptions","params":{"expectedRevision":1,"categoryCount":3}}""");
        result=JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result");
        Assert.True(result.GetProperty("saveAccepted").GetBoolean());Assert.Equal("automatic",result.GetProperty("selectionMode").GetString());
        Assert.True(result.GetProperty("allowCrossScreen").GetBoolean());Assert.Equal(3,result.GetProperty("categoryCount").GetInt32());
    }
    [Fact]
    public async Task OptionsBridgeSavesOnlyIsolatedStateAndStaleCasReturnsCurrentGroups()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N")); var store=new StateStore(dir);store.Load();
        using var service=new DesktopOrganizerService(dir,()=>new Platform());
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};var client=new FakeClient("desktop");router.Attach(client);
        await router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"options","method":"desktop.saveOptions","params":{"expectedRevision":0,"categoryCount":12}}""");
        var saved=JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result");
        Assert.True(saved.GetProperty("saveAccepted").GetBoolean());Assert.Equal(12,saved.GetProperty("categoryCount").GetInt32());
        Assert.Equal(1,saved.GetProperty("groups").GetArrayLength());Assert.Equal(1,saved.GetProperty("revision").GetInt32());
        Assert.Equal(saved.GetProperty("groups")[0].GetProperty("id").GetString(),saved.GetProperty("entries")[0].GetProperty("groupId").GetString());
        var bytes=File.ReadAllBytes(Path.Combine(dir,"desktop-organizer.json"));
        await router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"stale","method":"desktop.saveOptions","params":{"expectedRevision":0,"categoryCount":1}}""");
        var stale=JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result");
        Assert.False(stale.GetProperty("saveAccepted").GetBoolean());Assert.Equal(12,stale.GetProperty("categoryCount").GetInt32());
        Assert.Equal(bytes,File.ReadAllBytes(Path.Combine(dir,"desktop-organizer.json")));
    }

    [Fact]
    public async Task OptionsSourceDetachmentDuringCapturePreventsStoreCommit()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        var platform=new BlockingPlatform();using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};var client=new FakeClient("desktop");router.Attach(client);
        var work=router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"options-detach","method":"desktop.saveOptions","params":{"expectedRevision":0,"categoryCount":1}}""");
        Assert.True(platform.Capturing.Wait(5000));router.Detach(client);platform.Continue.Set();await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(File.Exists(Path.Combine(dir,"desktop-organizer.json")));Assert.Equal(0,platform.Positions);
        Assert.False(JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result").GetProperty("saveAccepted").GetBoolean());
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task DetachDuringUncommittedCapturePreventsCoordinateAndCategoryWrites(bool save)
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        var platform=new BlockingPlatform();using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};
        var client=new FakeClient("desktop");router.Attach(client);
        var method=save?"desktop.saveCategories":"desktop.organize";
        var parameters=save?"""{"expectedRevision":0,"overrides":[{"id":"a","category":"design"}]}""":"""{"disableAutoArrange":false}""";
        var work=router.HandleMessage(client,$$"""{"protocol":1,"type":"request","id":"detach","method":"{{method}}","params":{{parameters}}}""");
        Assert.True(platform.Capturing.Wait(5000));router.Detach(client);platform.Continue.Set();await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0,platform.Positions);Assert.Equal(0,(await service.GetStatusAsync()).Revision);
        var reply=JsonDocument.Parse(client.Sent.Last(s=>s.Contains("\"id\":\"detach\""))).RootElement.GetProperty("result");
        Assert.False(reply.GetProperty(save?"saveAccepted":"completed").GetBoolean());
    }
    private sealed class BlockingPlatform:IDesktopPlatform
    {
        public readonly ManualResetEventSlim Capturing=new();public readonly ManualResetEventSlim Continue=new();public int Positions;
        private DesktopScene scene=new("fixture",100,100,0,0,[new("a",0,0,1000,1000)],[new("a","A.exe","app",null,400,400)],false);
        public DesktopScene Capture(){Capturing.Set();Continue.Wait(5000);return scene;}
        public void Position(IReadOnlyList<DesktopPlacement> positions){Positions++;scene=scene with{Items=scene.Items.Select(i=>positions.FirstOrDefault(t=>t.Id==i.Id) is {} p?i with{X=p.X,Y=p.Y}:i).ToArray()};}
        public void SetAutoArrange(bool enabled)=>scene=scene with{AutoArrange=enabled};public void Dispose(){}
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task DetachAfterFirstShellWriteRetainsVerificationResponseAndShutdownDrain(bool autoArrange)
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        var platform=new CommittedPlatform(autoArrange);using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};
        var client=new FakeClient("desktop");router.Attach(client);
        var work=router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"commit","method":"desktop.organize","params":{"disableAutoArrange":true}}""");
        Assert.True(platform.Committed.Wait(5000));router.Detach(client);var drain=service.ShutdownAsync();Assert.False(drain.IsCompleted);
        platform.Continue.Set();await Task.WhenAll(work,drain).WaitAsync(TimeSpan.FromSeconds(5));
        var reply=JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result");
        Assert.True(reply.GetProperty("completed").GetBoolean(),reply.ToString());Assert.Equal(1,reply.GetProperty("verifiedCount").GetInt32());Assert.True(platform.Disposed);
    }
    [Fact]
    public async Task DuplicateEnvelopeAndOversizedOverrideListNeverCapture()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();int captures=0;
        using var service=new DesktopOrganizerService(dir,()=>{captures++;return new Platform();});
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};var client=new FakeClient();router.Attach(client);
        var requests=new[]{"""{"protocol":1,"type":"request","id":"envelope","method":"desktop.organize","params":{"disableAutoArrange":false},"params":{"disableAutoArrange":true}}""",
          """{"protocol":1,"type":"request","id":"extra","method":"desktop.restore","params":{},"paths":["forged"]}""",
          """{"protocol":1,"type":"request","id":"oversized","method":"desktop.saveCategories","params":{"expectedRevision":0,"overrides":["""+string.Join(",",Enumerable.Repeat("{\"id\":\"a\",\"category\":\"apps\"}",4097))+"]}}"};
        foreach(var raw in requests){await router.HandleMessage(client,raw);Assert.Equal("INVALID_REQUEST",JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("error").GetProperty("code").GetString());}
        Assert.Equal(0,captures);
    }
    private sealed class CommittedPlatform(bool autoArrange):IDesktopPlatform
    {
        public readonly ManualResetEventSlim Committed=new();public readonly ManualResetEventSlim Continue=new();public bool Disposed;
        private DesktopScene scene=new("fixture",100,100,0,0,[new("a",0,0,1000,1000)],[new("a","A.exe","app",null,400,400)],autoArrange);
        public DesktopScene Capture()=>scene;
        public void Position(IReadOnlyList<DesktopPlacement> positions){scene=scene with{Items=scene.Items.Select(i=>positions.FirstOrDefault(t=>t.Id==i.Id) is {} p?i with{X=p.X,Y=p.Y}:i).ToArray()};if(!autoArrange){Committed.Set();Continue.Wait(5000);}}
        public void SetAutoArrange(bool enabled){scene=scene with{AutoArrange=enabled};Committed.Set();Continue.Wait(5000);}
        public void Dispose()=>Disposed=true;
    }
    [Fact]
    public async Task RendererNavigationRevokesUncommittedRequestWithoutDetachingWindow()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        var platform=new BlockingPlatform();using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};var client=new NavigatingClient();router.Attach(client);
        var work=router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"navigation","method":"desktop.organize","params":{"disableAutoArrange":false}}""");
        Assert.True(platform.Capturing.Wait(5000));client.Generation=1;platform.Continue.Set();await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0,platform.Positions);Assert.False(JsonDocument.Parse(client.Sent.Last()).RootElement.GetProperty("result").GetProperty("completed").GetBoolean());
    }
    private sealed class NavigatingClient:IHostClient
    {
        public string ClientId=>"navigation";public long Generation;public long SessionGeneration=>Interlocked.Read(ref Generation);public List<string> Sent=[];
        public void PostJson(string json)=>Sent.Add(json);public void Detach(){}
    }
    [Fact]
    public async Task ResponseDrainWaitsForFinalClientDeliveryAfterServiceWorkCompleted()
    {
        var dir=Path.Combine(Path.GetTempPath(),"luma-tests",Guid.NewGuid().ToString("N"));var store=new StateStore(dir);store.Load();
        var platform=new BlockingPlatform();using var service=new DesktopOrganizerService(dir,()=>platform);
        var router=new BridgeRouter(store,new LaunchService(store),new FakePicker(),new FakeWindows(),new ImmediateSync()){DesktopOrganizer=service};var client=new BlockingResponseClient();router.Attach(client);
        var work=router.HandleMessage(client,"""{"protocol":1,"type":"request","id":"response","method":"desktop.organize","params":{"disableAutoArrange":false}}""");
        Assert.True(platform.Capturing.Wait(5000));platform.Continue.Set();Assert.True(client.Delivering.Wait(5000));
        try{await service.ShutdownAsync();var drain=router.DrainDesktopResponsesAsync();Assert.False(drain.IsCompleted);client.Continue.Set();await drain.WaitAsync(TimeSpan.FromSeconds(5));}
        finally{client.Continue.Set();await work.WaitAsync(TimeSpan.FromSeconds(5));}
    }
    private sealed class BlockingResponseClient:IHostClient
    {
        public string ClientId=>"response";public readonly ManualResetEventSlim Delivering=new();public readonly ManualResetEventSlim Continue=new();
        public void PostJson(string json){Delivering.Set();Continue.Wait(5000);}public void Detach(){}
    }
}
