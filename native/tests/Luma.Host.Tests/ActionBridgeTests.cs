using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class ActionBridgeTests : IDisposable
{
    private readonly string _dir=Path.Combine(Path.GetTempPath(),"luma-action-bridge",Guid.NewGuid().ToString("N"));
    private sealed class Executor:IActionExecutor
    {public int Calls;public Task<ActionOperationResult> ExecuteAsync(ActionNode n,ActionExecutionContext c,CancellationToken t){Calls++;return Task.FromResult(new ActionOperationResult(true,false,"accepted"));}}
    private static string Request(string id,string method,object args)=>JsonSerializer.Serialize(new{protocol=1,type="request",id,method,@params=args},ContractsJson.Options);
    private static JsonElement Response(FakeClient client,string id)=>JsonDocument.Parse(client.Sent.Last(s=>s.Contains("\"id\":\""+id+"\""))).RootElement.Clone();
    [Fact] public void ActionsSettingsUrlPreservesTheRequestedSection()=>Assert.EndsWith("section=actions",Luma.Host.Windows.SettingsWindow.SectionUrl("actions"));
    [Fact] public async Task BridgeSaveRunDetachCancelQueryAndOriginalMenu()
    {
        var store=new StateStore(_dir);store.Load();var state=TestStates.OneProject("p",@"C:\saved.txt");state.Projects[0].Items[0].Kind="file";state.Actions=[ActionGraphTests.Valid()];state.Actions[0].Nodes[1].DelayMs=5000;state.Projects[0].WorkflowId="a";
        var executor=new Executor();using var runner=new ActionRunner(()=>store.Current,executor);var shell=new FakeShell();var probe=new FakeProbe();probe.Existing.Add(@"C:\saved.txt");
        var router=new BridgeRouter(store,new LaunchService(store,shell,probe),new FakePicker(),new FakeWindows(),new ImmediateSync()){Actions=runner};runner.Changed+=router.BroadcastActionChanged;
        var client=new FakeClient("settings");router.Attach(client);
        await router.HandleMessage(client,Request("save","app.saveState",new{state,expectedRevision=0}));Assert.True(Response(client,"save").GetProperty("ok").GetBoolean());Assert.Empty(shell.Launched);Assert.Equal(0,executor.Calls);
        await router.HandleMessage(client,Request("open","shell.openItem",new{projectId="p",itemId="main"}));var result=Response(client,"open").GetProperty("result");var runId=result.GetProperty("run").GetProperty("runId").GetString()!;Assert.Empty(shell.Launched);
        router.Detach(client);var replacement=new FakeClient("settings2");router.Attach(replacement);Assert.Contains(replacement.Sent,s=>s.Contains("action.changed"));
        await router.HandleMessage(replacement,Request("cancel","action.cancel",new{runId}));Assert.True(Response(replacement,"cancel").GetProperty("ok").GetBoolean());await ActionRunnerTests.Finished(runner,runId);
        await router.HandleMessage(replacement,Request("query","action.getRun",new{runId}));Assert.Equal("cancelled",Response(replacement,"query").GetProperty("result").GetProperty("status").GetString());
        await router.HandleMessage(replacement,Request("original","shell.openItem",new{projectId="p",itemId="main",original=true}));Assert.True(Response(replacement,"original").GetProperty("ok").GetBoolean());Assert.Single(shell.Launched);
    }
    [Fact] public void RemovingSoftwarePreservesActionAndWorkflowShortcutButDisablesExecution()
    {
        var store=new StateStore(_dir);store.Load();var state=TestStates.OneProject("p",@"C:\app.exe");state.Projects[0].Items[0].Kind="app";
        var graph=ActionGraphTests.Valid();graph.Nodes[1]=new(){Id="d",Kind="openApp",Target=new(){ProjectId="p",ItemId="main"}};state.Actions=[graph];
        var shortcut=new ShortcutBinding{Id="w",Code="KeyW",Ctrl=true,Scope="global",Action="workflow",WorkflowId="a"};state.Preferences.Shortcuts=[shortcut];
        Assert.Equal(SaveOutcome.Saved,store.Save(state,0).Outcome);state=store.Current;state.Projects.Clear();Assert.Equal(SaveOutcome.Saved,store.Save(state,1).Outcome);
        var restored=new StateStore(_dir);restored.Load();Assert.Single(restored.Current.Actions!);Assert.Single(restored.Current.Preferences.Shortcuts!);Assert.False(ShortcutRules.HasTarget(restored.Current,shortcut));
        var executor=new Executor();using var runner=new ActionRunner(()=>restored.Current,executor);Assert.Throws<InvalidOperationException>(()=>runner.Run("a"));Assert.Equal(0,executor.Calls);
    }
    [Fact] public async Task SameBridgeRequestDoesNotReplayCompletedAction()
    {
        var store=new StateStore(_dir);store.Load();var state=TestStates.Empty();state.Actions=[ActionGraphTests.Valid()];state.Actions[0].Nodes[1].DelayMs=0;store.Save(state,0);
        using var runner=new ActionRunner(()=>store.Current,new Executor());var router=new BridgeRouter(store,new LaunchService(store,new FakeShell(),new FakeProbe()),new FakePicker(),new FakeWindows(),new ImmediateSync()){Actions=runner};var client=new FakeClient("settings");router.Attach(client);
        var request=Request("same","action.run",new{id="a"});await router.HandleMessage(client,request);var first=Response(client,"same").GetProperty("result").GetProperty("runId").GetString()!;await ActionRunnerTests.Finished(runner,first);
        await router.HandleMessage(client,request);Assert.Equal(first,Response(client,"same").GetProperty("result").GetProperty("runId").GetString());
        for(int i=0;i<20;i++)await ActionRunnerTests.Finished(runner,runner.Run("a").RunId);
        Assert.Null(runner.GetRun(first));await router.HandleMessage(client,request);Assert.False(Response(client,"same").GetProperty("ok").GetBoolean());Assert.Equal("completed",runner.Latest!.Status);
    }
    [Fact] public async Task ReattachAndStateHandshakeReplayTheActiveRunAfterRetentionCapacity()
    {
        var store=new StateStore(_dir);store.Load();var state=TestStates.Empty();state.Actions=[ActionGraphTests.Valid()];state.Actions[0].Nodes[1].DelayMs=0;store.Save(state,0);
        using var runner=new ActionRunner(()=>store.Current,new Executor());
        for(int i=0;i<22;i++)await ActionRunnerTests.Finished(runner,runner.Run("a").RunId);
        state=store.Current;state.Actions![0].Nodes[1].DelayMs=5000;Assert.Equal(SaveOutcome.Saved,store.Save(state,state.Revision).Outcome);
        var active=runner.Run("a");
        var router=new BridgeRouter(store,new LaunchService(store,new FakeShell(),new FakeProbe()),new FakePicker(),new FakeWindows(),new ImmediateSync()){Actions=runner};
        var replacement=new FakeClient("settings");router.Attach(replacement);
        var attached=JsonDocument.Parse(replacement.Sent.Last()).RootElement.GetProperty("data");
        Assert.Equal(active.RunId,attached.GetProperty("runId").GetString());Assert.Equal("running",attached.GetProperty("status").GetString());
        await router.HandleMessage(replacement,Request("state","app.getState",new{}));
        var replay=JsonDocument.Parse(replacement.Sent.Last()).RootElement.GetProperty("data");
        Assert.Equal(active.RunId,replay.GetProperty("runId").GetString());Assert.Equal("running",replay.GetProperty("status").GetString());
        runner.Cancel(active.RunId);await ActionRunnerTests.Finished(runner,active.RunId);
    }
    [Theory] [InlineData("{\"id\":\"x\",\"kind\":\"delay\",\"x\":0,\"y\":0,\"delayMs\":null}")]
    [InlineData("{\"id\":\"x\",\"kind\":\"start\",\"x\":0,\"y\":0,\"x\":1}")]
    public void NullAndDuplicateNodeFieldsAreRejected(string json)=>Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<ActionNode>(json,ContractsJson.Options));
    public void Dispose(){if(Directory.Exists(_dir))Directory.Delete(_dir,true);}
}
