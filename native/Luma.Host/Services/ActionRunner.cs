using System.Text.Json;
using Luma.Host.Bridge;
namespace Luma.Host.Services;

public sealed record ActionOperationResult(bool Success,bool Verified,string Message,AdobeDocument? Document=null);
public interface IActionExecutor
{
    Task PrepareAsync(ActionDefinition graph,ActionExecutionContext context,CancellationToken cancellation)=>Task.CompletedTask;
    Task<ActionOperationResult> ExecuteAsync(ActionNode node,ActionExecutionContext context,CancellationToken cancellation);
}
public sealed record AdobeDocument(string Application,string Instance,string Id);

/// <summary>One atomic admission; summaries survive renderer detach. No durable execution or restart replay.</summary>
public sealed class ActionRunner : IDisposable
{
    private sealed class Execution(ActionDefinition graph,ActionExecutionContext context)
    {
        public ActionDefinition Graph=graph;
        public ActionExecutionContext Context=context;
        public CancellationTokenSource Stop=new();
        public ActionRun Run=new(Guid.NewGuid().ToString("N"),graph.Id,graph.Name,"running",0,
            SummaryNodes(graph).Select(n=>new ActionNodeResult(n.Id,"pending","等待上游",false)).ToArray(),DateTimeOffset.UtcNow.ToString("O"),null);
        public bool UserCancelled;
    }
    private readonly object _gate=new();
    private readonly Func<AppState> _state;
    private readonly IActionExecutor _executor;
    private readonly ActionTargetResolver _resolver;
    private readonly Dictionary<string,Execution> _runs=[];
    private readonly Queue<string> _runOrder=new();
    private Execution? _active;
    private Execution? _latest;
    private bool _disposed;
    public event Action<ActionRun>? Changed;
    private static IEnumerable<ActionNode> SummaryNodes(ActionDefinition graph)
    {
        var remaining=graph.Nodes.ToDictionary(n=>n.Id);
        var done=new HashSet<string>();
        var ordered=new List<ActionNode>();
        while(remaining.Count>0)
        {
            var ready=remaining.Values.Where(n=>graph.Edges.Where(e=>e.Target==n.Id).All(e=>done.Contains(e.Source)))
                .OrderBy(n=>n.Y).ThenBy(n=>n.X).ThenBy(n=>n.Id,StringComparer.Ordinal).ToArray();
            if(ready.Length==0)break; // Admission has validated the graph; keep this bounded if called otherwise.
            foreach(var node in ready){ordered.Add(node);done.Add(node.Id);remaining.Remove(node.Id);}
        }
        return ordered.Concat(remaining.Values).OrderBy(n=>n.Kind=="end"?1:0);
    }
    public ActionRunner(Func<AppState> state,IActionExecutor executor) { _state=state;_executor=executor;_resolver=new(state); }
    public ActionRun Run(string id,Func<bool>? authorized=null)
    {
        lock(_gate)
        {
            if(_disposed)throw new InvalidOperationException("宿主正在退出。");
            if(authorized?.Invoke()==false)throw new InvalidOperationException("启动绑定已变更。");
            if(_active is { } active)
            {
                if(active.Run.ActionId==id)return Snapshot(active.Run);
                throw new InvalidOperationException("另一条动作正在运行，请等待或停止。");
            }
            var state=_state();
            var saved=(state.Actions??[]).FirstOrDefault(a=>a.Id==id)??throw new InvalidOperationException("动作不存在。");
            var graph=JsonSerializer.Deserialize<ActionDefinition>(JsonSerializer.Serialize(saved,ContractsJson.Options),ContractsJson.Options)!;
            var errors=ActionGraphValidator.Validate(graph,state);
            if(errors.Count>0)throw new InvalidOperationException(errors[0]);
            var execution=new Execution(graph,_resolver.Capture(graph,state,authorized));
            // Dictionary slot reuse does not preserve insertion order after eviction.
            while(_runs.Count>=20)
            {
                var oldestId=_runOrder.Dequeue();
                var oldest=_runs[oldestId];
                _runs.Remove(oldestId);
                oldest.Stop.Dispose();
            }
            _runs.Add(execution.Run.RunId,execution);
            _runOrder.Enqueue(execution.Run.RunId);
            _active=execution;
            _latest=execution;
            Log.Info($"动作开始 action={graph.Id} run={execution.Run.RunId} nodes={graph.Nodes.Count}");
            Publish(execution);
            _=Task.Run(()=>ExecuteAsync(execution));
            return Snapshot(execution.Run);
        }
    }
    public ActionRun? GetRun(string id) {lock(_gate)return _runs.TryGetValue(id,out var e)?Snapshot(e.Run):null;}
    public ActionRun? Latest {get{lock(_gate)return _latest is {} e ? Snapshot(e.Run):null;}}
    public ActionRun? Cancel(string id)
    {
        lock(_gate)
        {
            if(!_runs.TryGetValue(id,out var e))return null;
            if(e.Run.Status=="running")
            {
                e.UserCancelled=true;e.Stop.Cancel();
                e.Run=e.Run with {Nodes=e.Run.Nodes.Select(n=>n.Status=="running"?n with{Message="正在停止，等待当前操作结束"}:n).ToArray()};Publish(e);
            }
            return Snapshot(e.Run);
        }
    }
    private async Task ExecuteAsync(Execution e)
    {
        var running=new Dictionary<string,Task<ActionOperationResult>>();
        var done=new HashSet<string>();var pending=e.Graph.Nodes.ToDictionary(n=>n.Id);
        var upstream=e.Graph.Nodes.ToDictionary(n=>n.Id,n=>e.Graph.Edges.Where(edge=>edge.Target==n.Id).Select(edge=>edge.Source).ToArray());
        bool failed=false;
        try
        {
            await _executor.PrepareAsync(e.Graph,e.Context,e.Stop.Token);
            await _resolver.FreezeFilesAsync(e.Graph,e.Context,e.Stop.Token);
            while(pending.Count>0 || running.Count>0)
            {
                if(!e.Stop.IsCancellationRequested)
                {
                    foreach(var n in pending.Values.Where(n=>upstream[n.Id].All(done.Contains)).Take(4-running.Count).ToArray())
                    {
                        e.Context.Check(e.Stop.Token);pending.Remove(n.Id);SetNode(e,n.Id,"running","正在执行",false);
                        running.Add(n.Id,ExecuteNodeAsync(n,e));
                    }
                }
                if(running.Count==0)break;
                await Task.WhenAny(running.Values);
                foreach(var pair in running.Where(p=>p.Value.IsCompleted).ToArray())
                {
                    running.Remove(pair.Key);done.Add(pair.Key);var node=e.Graph.Nodes.First(n=>n.Id==pair.Key);
                    ActionOperationResult result;
                    try{result=await pair.Value;}
                    catch(OperationCanceledException){SetNode(e,pair.Key,"cancelled","已停止；已发出的外部调用可能已生效",false);continue;}
                    catch(Exception ex){result=new(false,false,ex is InvalidOperationException?ex.Message:"步骤执行失败，请检查目标、文档或软件状态。");}
                    if(result.Document is {} document)e.Context.Documents[pair.Key]=document;
                    SetNode(e,pair.Key,result.Success?"completed":"failed",result.Message,result.Verified);
                    if(!result.Success){failed=true;if(node.FailurePolicy!="continue")e.Stop.Cancel();}
                }
            }
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { failed=true;SetNode(e,e.Graph.Nodes.First(n=>n.Kind=="start").Id,"failed",ex is InvalidOperationException?ex.Message:"文件检查未完成，已停止动作。",false);e.Stop.Cancel(); }
        finally
        {
            // An external adapter retains admission until its actual call returns.
            foreach(var pair in running)
            {
                try { var result=await pair.Value;SetNode(e,pair.Key,result.Success?"completed":"failed",result.Message,result.Verified); }
                catch { SetNode(e,pair.Key,"cancelled","已停止；外部调用结果未确认",false); }
            }
            lock(_gate)
            {
                e.Run=e.Run with {Status=e.UserCancelled?"cancelled":failed?"failed":e.Stop.IsCancellationRequested?"cancelled":"completed",
                    FinishedAt=DateTimeOffset.UtcNow.ToString("O"),Nodes=e.Run.Nodes.Select(n=>n.Status is "pending" or "running"?n with {Status=e.UserCancelled?"cancelled":"skipped",Message="未执行"}:n).ToArray()};
                Log.Info($"动作结束 action={e.Graph.Id} run={e.Run.RunId} status={e.Run.Status}");
                _active=null;Publish(e);
            }
        }
    }
    private async Task<ActionOperationResult> ExecuteNodeAsync(ActionNode node,Execution e)
    {
        e.Context.Check(e.Stop.Token);
        if(node.BeforeDelayMs is >0)
        {
            SetNode(e,node.Id,"running",$"执行前等待 {node.BeforeDelayMs.Value/1000.0:0.#} 秒",false);
            await Task.Delay(node.BeforeDelayMs.Value,e.Stop.Token);
            e.Context.Check(e.Stop.Token);SetNode(e,node.Id,"running","正在执行",false);
        }
        if(node.Kind=="delay"){await Task.Delay(node.DelayMs!.Value,e.Stop.Token);return new(true,true,"等待已完成");}
        if(node.Kind=="start")return new(true,true,"动作已开始");
        if(node.Kind=="end")
        {
            lock(_gate)
            {
                var evidence=e.Run.Nodes.Where(n=>n.NodeId!=node.Id && n.Status!="pending" && n.Status!="running").ToArray();
                var verified=evidence.All(n=>n.Status=="completed" && n.Verified);
                return new(true,verified,verified?"所有已执行步骤均已验证":"部分步骤仅请求已接受或执行失败，请查看各步骤结果");
            }
        }
        return await _executor.ExecuteAsync(node,e.Context,e.Stop.Token);
    }
    private void SetNode(Execution e,string id,string status,string message,bool verified)
    {lock(_gate){e.Run=e.Run with{Nodes=e.Run.Nodes.Select(n=>n.NodeId==id?new ActionNodeResult(id,status,message,verified):n).ToArray()};Publish(e);}}
    private void Publish(Execution e)
    {
        e.Run=e.Run with{Serial=e.Run.Serial+1};
        // Ordered callbacks under the gate. Subscribers must only enqueue/post data, never execute actions.
        try{Changed?.Invoke(Snapshot(e.Run));}catch(Exception ex){Log.Warn("动作事件发送失败："+ex.GetType().Name);}
    }
    private static ActionRun Snapshot(ActionRun run)=>run with{Nodes=run.Nodes.ToArray()};
    public void Dispose(){lock(_gate){_disposed=true;if(_active is {} e){e.UserCancelled=true;e.Stop.Cancel();}}}
}
