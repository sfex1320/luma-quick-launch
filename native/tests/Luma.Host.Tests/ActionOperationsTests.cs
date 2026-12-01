using System.IO;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class ActionOperationsTests : IDisposable
{
    private readonly string _dir=Path.Combine(Path.GetTempPath(),"luma-actions",Guid.NewGuid().ToString("N"));
    private sealed class Platform:IActionApplicationPlatform
    {
        public List<(string App,string File)> Opens=[];public string? Executable;
        public string? Identify(string path)=>Executable;
        public bool Ready(string executable)=>true;
        public void OpenFile(string executable,string file)=>Opens.Add((executable,file));
    }
    private (AppState State,Platform Platform) Fixture(int files)
    {
        Directory.CreateDirectory(_dir);var executable=Path.Combine(_dir,"editor.exe");File.WriteAllText(executable,"inert fixture");
        var source=Path.Combine(_dir,"source");Directory.CreateDirectory(source);
        for(int i=0;i<files;i++)File.WriteAllText(Path.Combine(source,i+".txt"),"fixture");
        var state=TestStates.OneProject("p",executable);state.Projects[0].Items[0].Kind="app";state.Projects[0].Items.Add(new(){Id="folder",Name="sources",Kind="folder",Path=source});
        var graph=ActionGraphTests.Valid();graph.Nodes.Insert(2,new(){Id="o",Kind="openWith",App=new(){ProjectId="p",ItemId="main"},SourceFolder=new(){ProjectId="p",ItemId="folder"},Extensions=[".txt"]});
        graph.Edges=[new(){Id="sd",Source="s",Target="d"},new(){Id="do",Source="d",Target="o"},new(){Id="oe",Source="o",Target="e"}];state.Actions=[graph];return(state,new(){Executable=executable});
    }
    [Theory] [InlineData(0)] [InlineData(101)]
    public async Task EmptyAndOverlimitDirectorySelectionFailsBeforeAnyEffect(int files)
    {
        var(state,platform)=Fixture(files);var store=new StateStore(Path.Combine(_dir,"config"));store.Load();store.Save(state,0);
        using var operations=new ActionOperations(()=>store.Current,new LaunchService(store,new FakeShell(),new FakeProbe()),platform:platform);using var runner=new ActionRunner(()=>store.Current,operations);
        var result=await ActionRunnerTests.Finished(runner,runner.Run("a").RunId);Assert.Equal("failed",result.Status);Assert.Empty(platform.Opens);
    }
    [Fact] public async Task DirectoryNamesFreezeBeforeDelayAndDocumentRequestUsesExplicitApp()
    {
        var(state,platform)=Fixture(2);state.Actions![0].Nodes[1].DelayMs=300;var store=new StateStore(Path.Combine(_dir,"config"));store.Load();store.Save(state,0);
        var shell=new FakeShell();using var operations=new ActionOperations(()=>store.Current,new LaunchService(store,shell,new FakeProbe()),platform:platform);using var runner=new ActionRunner(()=>store.Current,operations);
        var run=runner.Run("a");for(int i=0;i<100 && runner.GetRun(run.RunId)!.Nodes.First(n=>n.NodeId=="d").Status!="running";i++)await Task.Delay(10);
        File.WriteAllText(Path.Combine(_dir,"source","late.txt"),"late");
        var result=await ActionRunnerTests.Finished(runner,run.RunId);Assert.Equal("completed",result.Status);Assert.Equal(2,platform.Opens.Count);Assert.All(platform.Opens,call=>Assert.Equal(platform.Executable,call.App));Assert.Empty(shell.Launched);Assert.False(result.Nodes.First(n=>n.NodeId=="o").Verified);Assert.False(result.Nodes.First(n=>n.NodeId=="e").Verified);
    }
    [Fact] public async Task ChangedSourceAndChangedSoftwarePreventSendingFiles()
    {
        var(state,platform)=Fixture(1);var context=new ActionTargetResolver(()=>state).Capture(state.Actions![0],state);
        var store=new StateStore(Path.Combine(_dir,"config"));store.Load();using var operations=new ActionOperations(()=>state,new LaunchService(store,new FakeShell(),new FakeProbe()),platform:platform);
        await operations.PrepareAsync(state.Actions[0],context,default);await new ActionTargetResolver(()=>state).FreezeFilesAsync(state.Actions[0],context,default);
        File.WriteAllText(Path.Combine(_dir,"source","0.txt"),"changed source content");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>operations.ExecuteAsync(state.Actions[0].Nodes[2],context,default));Assert.Empty(platform.Opens);
        File.WriteAllText(platform.Executable!,"changed executable content");Assert.False(context.Authorized());
    }
    [Fact] public async Task AppOverrideUsesSharedOpeningPolicyAndRetainsBindingAuthorization()
    {
        var(state,_)=Fixture(1);var target=new SavedTarget{ProjectId="p",ItemId="main"};var graph=ActionGraphTests.Valid();graph.Nodes[1]=new(){Id="d",Kind="openApp",Target=target,Repeat="new"};state.Actions=[graph];
        var store=new StateStore(Path.Combine(_dir,"config"));store.Load();store.Save(state,0);var shell=new PolicyShell();var probe=new FakeProbe();probe.Existing.Add(state.Projects[0].Items[0].Path);
        using var operations=new ActionOperations(()=>store.Current,new LaunchService(store,shell,probe));using var runner=new ActionRunner(()=>store.Current,operations);
        Assert.Equal("completed",(await ActionRunnerTests.Finished(runner,runner.Run("a").RunId)).Status);Assert.Equal("new",shell.Policy!.AppRepeat);Assert.Equal(1,shell.LaunchCount);
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public void ActionOpenUsesTheExistingHistoryEnableGate(bool enabled)
    {
        var(state,_)=Fixture(1);var store=new StateStore(Path.Combine(_dir,"config"));store.Load();var probe=new FakeProbe();var path=Path.Combine(_dir,"source","0.txt");probe.Existing.Add(path);
        using var history=new HistoryWatchService(Path.Combine(_dir,"history.json"));history.SetEnabled(enabled);
        var launcher=new LaunchService(store,new FakeShell(),probe);launcher.LocalItemOpened+=history.RecordOpened;
        Assert.True(launcher.OpenActionTarget(new(new(){ProjectId="p",ItemId="file"},path,"file",""),()=>true,new(),default).Accepted);
        Assert.Equal(enabled?1:0,history.List().Count);
    }
    [Fact] public void ActionOpenEmitsHistoryWithOriginalSavedIdentity()
    {
        var(state,_)=Fixture(1);var store=new StateStore(Path.Combine(_dir,"config"));store.Load();var probe=new FakeProbe();var path=Path.Combine(_dir,"source","0.txt");probe.Existing.Add(path);
        var launcher=new LaunchService(store,new FakeShell(),probe);(string Path,string Project,string Item,string Kind)? observed=null;launcher.LocalItemOpened+=(p,project,item,kind)=>observed=(p,project,item,kind);
        launcher.OpenActionTarget(new(new(){ProjectId="project",ItemId="file"},path,"file",""),()=>true,new(),default);
        Assert.Equal((path,"project","file","file"),observed);
    }
    private sealed class PolicyShell:IShellExecutor
    {
        public int LaunchCount{get;private set;}public ShellOpenPolicy? Policy;
        public string? TryLaunch(string path)=>throw new InvalidOperationException("Must use shared policy");
        public ShellOpenResult Open(string path,Func<bool>? stillAuthorized=null,ShellOpenPolicy? policy=null,CancellationToken cancellation=default){Assert.True(stillAuthorized!());Policy=policy;LaunchCount++;return ShellOpenResult.AcceptedRequest();}
    }
    public void Dispose(){if(Directory.Exists(_dir))Directory.Delete(_dir,true);}
}
