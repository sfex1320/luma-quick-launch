using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class ActionRunnerTests
{
    [Fact] public async Task SummaryFollowsConnectionsEvenWhenEndWasCreatedBeforeSteps()
    {
        var graph=ActionGraphTests.Valid();
        graph.Nodes[1].DelayMs=0;
        graph.Nodes.Add(new(){Id="d2",Kind="delay",DelayMs=0,X=400,Y=100});
        graph.Edges=[new(){Id="sd",Source="s",Target="d"},new(){Id="dd2",Source="d",Target="d2"},new(){Id="d2e",Source="d2",Target="e"}];
        graph.Nodes=[graph.Nodes[2],graph.Nodes[3],graph.Nodes[0],graph.Nodes[1]];
        var state=TestStates.Empty();state.Actions=[graph];using var runner=new ActionRunner(()=>state,new Executor());
        var run=runner.Run("a");
        Assert.Equal(new[]{"s","d","d2","e"},run.Nodes.Select(n=>n.NodeId));
        graph.Nodes.Reverse();
        Assert.Equal(new[]{"s","d","d2","e"},(await Finished(runner,run.RunId)).Nodes.Select(n=>n.NodeId));
    }
    private sealed class Executor : IActionExecutor
    {
        public List<string> Calls=[];
        public Func<ActionNode,ActionExecutionContext,CancellationToken,Task<ActionOperationResult>>? Execute {get;set;}
        public Task<ActionOperationResult> ExecuteAsync(ActionNode n,ActionExecutionContext c,CancellationToken t) {lock(Calls)Calls.Add(n.Id);return Execute?.Invoke(n,c,t)??Task.FromResult(new ActionOperationResult(true,true,"ok"));}
    }
    internal static async Task<ActionRun> Finished(ActionRunner runner,string id)
    {
        for(int i=0;i<300;i++){var run=runner.GetRun(id);if(run?.Status!="running" && run is not null)return run;await Task.Delay(10);}throw new TimeoutException("run did not finish");
    }
    private static AppState Branches(int count)
    {
        var state=TestStates.OneProject("p",@"C:\file.txt");state.Projects[0].Items[0].Kind="file";var graph=ActionGraphTests.Valid();
        graph.Nodes.RemoveAt(1);graph.Edges.Clear();
        for(int i=0;i<count;i++)
        {var id="n"+i;graph.Nodes.Insert(1,new(){Id=id,Kind="openFile",Target=new(){ProjectId="p",ItemId="main"}});graph.Edges.Add(new(){Id="s"+id,Source="s",Target=id});graph.Edges.Add(new(){Id=id+"e",Source=id,Target="e"});}
        state.Actions=[graph];return state;
    }
    [Fact] public async Task FourNodeLimitAndJoinWaitForAllUpstream()
    {
        var state=Branches(6);var permits=new SemaphoreSlim(0);int running=0,maximum=0;
        var executor=new Executor{Execute=async(n,c,t)=>{var active=Interlocked.Increment(ref running);maximum=Math.Max(maximum,active);await permits.WaitAsync(t);Interlocked.Decrement(ref running);return new(true,true,"done");}};
        using var runner=new ActionRunner(()=>state,executor);var run=runner.Run("a");
        for(int i=0;i<100 && Volatile.Read(ref running)!=4;i++)await Task.Delay(10);
        Assert.Equal(4,Volatile.Read(ref running));Assert.Equal("pending",runner.GetRun(run.RunId)!.Nodes.First(n=>n.NodeId=="e").Status);
        permits.Release(6);var end=await Finished(runner,run.RunId);Assert.Equal("completed",end.Status);Assert.Equal(4,maximum);Assert.Equal(6,executor.Calls.Count);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task FailurePolicyStopsOrContinuesDownstream(bool continued)
    {
        var state=Branches(1);state.Actions![0].Nodes.First(n=>n.Id=="n0").FailurePolicy=continued?"continue":"stop";
        var executor=new Executor{Execute=(n,c,t)=>Task.FromResult(new ActionOperationResult(false,false,"failed"))};using var runner=new ActionRunner(()=>state,executor);
        var end=await Finished(runner,runner.Run("a").RunId);Assert.Equal("failed",end.Status);var finish=end.Nodes.First(n=>n.NodeId=="e");Assert.Equal(continued?"completed":"skipped",finish.Status);Assert.False(finish.Verified);
    }
    [Fact] public async Task CancellationRetainsAdmissionUntilExternalCallReturns()
    {
        var state=Branches(1);var entered=new TaskCompletionSource();var release=new TaskCompletionSource<ActionOperationResult>();
        var executor=new Executor{Execute=(n,c,t)=>{entered.SetResult();return release.Task;}};using var runner=new ActionRunner(()=>state,executor);
        var run=runner.Run("a");await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));runner.Cancel(run.RunId);
        Assert.Equal("running",runner.GetRun(run.RunId)!.Status);Assert.Equal(run.RunId,runner.Run("a").RunId);Assert.Contains(runner.GetRun(run.RunId)!.Nodes,n=>n.Message.Contains("等待当前操作结束"));
        release.SetResult(new(true,true,"effect confirmed"));Assert.Equal("cancelled",(await Finished(runner,run.RunId)).Status);Assert.Single(executor.Calls);
    }
    [Fact] public async Task OnlyTwentySummariesRetainedAndGraphIsFrozen()
    {
        var state=TestStates.Empty();state.Actions=[ActionGraphTests.Valid()];state.Actions[0].Nodes[1].DelayMs=0;using var runner=new ActionRunner(()=>state,new Executor());
        var first=runner.Run("a");state.Actions[0].Name="changed";Assert.Equal("test",(await Finished(runner,first.RunId)).Name);
        for(int i=0;i<20;i++)await Finished(runner,runner.Run("a").RunId);Assert.Null(runner.GetRun(first.RunId));
    }
    [Fact] public async Task RunRetentionIsFifoAfterTwentyTwoRuns()
    {
        var state=TestStates.Empty();state.Actions=[ActionGraphTests.Valid()];state.Actions[0].Nodes[1].DelayMs=0;
        using var runner=new ActionRunner(()=>state,new Executor());var ids=new List<string>();
        for(int i=0;i<22;i++){var run=runner.Run("a");ids.Add(run.RunId);await Finished(runner,run.RunId);}
        Assert.Null(runner.GetRun(ids[0]));Assert.Null(runner.GetRun(ids[1]));
        foreach(var id in ids.Skip(2))Assert.NotNull(runner.GetRun(id));
        Assert.Equal(ids[^1],runner.Latest!.RunId);
    }
    [Fact] public async Task RunDeduplicatesAndCancelPreventsDelayedEffects()
    {
        var graph=ActionGraphTests.Valid();graph.Nodes[1].DelayMs=2000;
        var state=TestStates.Empty();state.Actions=[graph];var executor=new Executor();using var runner=new ActionRunner(()=>state,executor);
        var first=runner.Run("a");Assert.Equal("running",first.Status);Assert.Equal(first.RunId,runner.Run("a").RunId);
        runner.Cancel(first.RunId);var end=await Finished(runner,first.RunId);Assert.Equal("cancelled",end.Status);Assert.Empty(executor.Calls);
    }
    [Fact] public async Task CompletedRunRetainsVerifiedEvidenceAndIncreasingSequence()
    {
        var state=TestStates.Empty();state.Actions=[ActionGraphTests.Valid()];using var runner=new ActionRunner(()=>state,new Executor());
        var sequences=new List<long>();runner.Changed+=r=>{lock(sequences)sequences.Add(r.Serial);};
        var end=await Finished(runner,runner.Run("a").RunId);Assert.Equal("completed",end.Status);Assert.All(end.Nodes,n=>Assert.Equal("completed",n.Status));
        lock(sequences)Assert.True(sequences.Zip(sequences.Skip(1),(a,b)=>b>a).All(x=>x));
    }
    [Fact] public async Task ReboundTargetBlocksQueuedEffectsButUnrelatedEditDoesNot()
    {
        foreach(var rebind in new[]{false,true})
        {
            var state=TestStates.OneProject("p",@"C:\original.txt");state.Projects[0].Items[0].Kind="file";
            var graph=ActionGraphTests.Valid();graph.Nodes.Insert(2,new(){Id="o",Kind="openFile",Target=new(){ProjectId="p",ItemId="main"}});
            graph.Edges=[new(){Id="sd",Source="s",Target="d"},new(){Id="do",Source="d",Target="o"},new(){Id="oe",Source="o",Target="e"}];state.Actions=[graph];
            var executor=new Executor();using var runner=new ActionRunner(()=>state,executor);var run=runner.Run("a");
            if(rebind)state.Projects[0].Items[0].Path=@"C:\replacement.txt";else state.Preferences.Theme="dark";
            var end=await Finished(runner,run.RunId);Assert.Equal(rebind?"failed":"completed",end.Status);Assert.Equal(rebind?0:1,executor.Calls.Count);
        }
    }
}
