using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Luma.Host.Bridge;
namespace Luma.Host.Services;

public interface IActionApplicationPlatform
{
    string? Identify(string path);
    bool Ready(string executable);
    void OpenFile(string executable,string file);
}
internal sealed class WindowsActionApplicationPlatform : IActionApplicationPlatform
{
    public string? Identify(string path)=>new WindowsWindowReusePlatform(_=>"禁止从身份检查启动").Identify(path).Executable;
    public bool Ready(string executable)=>new WindowsWindowReusePlatform(_=>"禁止从就绪检查启动").Find(new("exe:"+executable,Executable:executable))!=0;
    public void OpenFile(string executable,string file)
    {
        var start=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)!};start.ArgumentList.Add(file);
        using var process=Process.Start(start);
    }
}

/// <summary>Fixed STA for identity, document arguments and bounded window inspection; no command/script inputs.</summary>
internal sealed class ActionNativeWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue=new(16);
    internal ActionNativeWorker()
    {
        var thread=new Thread(()=>{foreach(var action in _queue.GetConsumingEnumerable())action();}){IsBackground=true,Name="Luma action targets"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
    }
    internal Task<T> Run<T>(Func<T> operation,CancellationToken cancellation)
    {
        var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try{if(!_queue.TryAdd(()=>{try{cancellation.ThrowIfCancellationRequested();result.TrySetResult(operation());}catch(Exception ex){result.TrySetException(ex);}}))result.TrySetException(new InvalidOperationException("动作目标检查队列已满。"));}
        catch(InvalidOperationException){result.TrySetException(new InvalidOperationException("动作服务已停止。"));}
        return result.Task;
    }
    public void Dispose()=>_queue.CompleteAdding();
}

public sealed class ActionOperations : IActionExecutor,IDisposable
{
    private readonly Func<AppState> _state;
    private readonly LaunchService _launcher;
    private readonly AdobeActionAdapter _adobe;
    private readonly IActionApplicationPlatform _platform;
    private readonly ActionNativeWorker _native=new();
    public ActionOperations(Func<AppState> state,LaunchService launcher,AdobeActionAdapter? adobe=null,IActionApplicationPlatform? platform=null){_state=state;_launcher=launcher;_adobe=adobe??new();_platform=platform??new WindowsActionApplicationPlatform();}
    public Task PrepareAsync(ActionDefinition graph,ActionExecutionContext context,CancellationToken cancellation)=>_native.Run(()=>
    {
        foreach(var reference in graph.Nodes.Where(n=>n.App is not null).Select(n=>n.App!).Distinct())
        {
            context.Check(cancellation);var saved=context.Targets[reference];ActionTargetResolver.ValidatePath(saved.Path,false);
            var executable=_platform.Identify(saved.Path)??throw new InvalidOperationException("指定软件必须为可验证、无额外参数的 EXE 或快捷方式。");
            ActionTargetResolver.ValidatePath(executable,false);context.Software[reference]=executable;
            foreach(var path in new[]{saved.Path,executable}){var info=new FileInfo(path);context.SoftwareFiles[path]=new(path,info.Length,info.LastWriteTimeUtc);}
            foreach(var node in graph.Nodes.Where(n=>n.App==reference && n.Kind=="import"))
                if(AdobeApplication(executable)!=(node.ImportMode!.StartsWith("ps",StringComparison.Ordinal)?"Photoshop":"Illustrator"))throw new InvalidOperationException("导入模式与指定软件不匹配。");
        }
        return true;
    },cancellation);
    public async Task<ActionOperationResult> ExecuteAsync(ActionNode node,ActionExecutionContext context,CancellationToken cancellation)
    {
        context.Check(cancellation);
        if(node.Kind is "openApp" or "openFolder" or "openFile")
        {
            var target=context.Targets[node.Target!];var prefs=_state().Preferences;var policy=ShellOpenPolicy.From(prefs);
            policy=policy with{Container=node.Container??policy.Container,Repeat=node.Kind=="openFolder"?node.Repeat??policy.Repeat:policy.Repeat,AppRepeat=node.Kind=="openApp"?node.Repeat??policy.AppRepeat:policy.AppRepeat};
            var result=await _native.Run(()=>_launcher.OpenActionTarget(target,context.Authorized,policy,cancellation),cancellation);
            return new(result.Accepted,result.Verified,result.Accepted?(result.Verified?"已验证："+result.OpeningResult:"打开请求已接受，目标状态未核验"):result.Message??"打开失败");
        }
        var executable=context.Software[node.App!];
        var application=AdobeApplication(executable);
        if(node.Kind=="waitReady")
        {
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(cancellation);budget.CancelAfter(node.TimeoutMs!.Value);
            try
            {
                while(true)
                {
                    context.Check(budget.Token);
                    var ready=application is not null?await _adobe.ReadyAsync(application,executable,context.Authorized,budget.Token):await _native.Run(()=>
                    {
                        context.Check(budget.Token);return _platform.Ready(executable);
                    },budget.Token);
                    context.Check(budget.Token);if(ready)return new(true,true,"指定软件接口或窗口已就绪");
                    await Task.Delay(200,budget.Token);
                }
            }
            catch(OperationCanceledException) when(!cancellation.IsCancellationRequested){return new(false,false,"等待软件就绪超时。");}
        }
        var files=context.Files[node.Id];
        if(application is not null)
        {
            if(node.Kind=="openWith" && !await _adobe.ReadyAsync(application,executable,context.Authorized,cancellation))
            {
                var saved=context.Targets[node.App!];
                var opened=await _native.Run(()=>_launcher.OpenActionTarget(saved,context.Authorized,ShellOpenPolicy.From(_state().Preferences) with {AppRepeat="reuse"},cancellation),cancellation);
                if(!opened.Accepted)return new(false,false,opened.Message??"指定软件启动失败。");
                using var budget=CancellationTokenSource.CreateLinkedTokenSource(cancellation);budget.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    while(!await _adobe.ReadyAsync(application,executable,context.Authorized,budget.Token)){context.Check(budget.Token);await Task.Delay(200,budget.Token);}
                }
                catch(OperationCanceledException) when(!cancellation.IsCancellationRequested){return new(false,false,"软件启动请求已接受，但自动化接口未在 30 秒内就绪；文件尚未发送。");}
            }
            AdobeDocument? document=null;
            if(node.DocumentNodeId is not null && !context.Documents.TryGetValue(node.DocumentNodeId,out document))return new(false,false,"上游文档未取得可验证身份。");
            var batch=await _adobe.ExecuteAsync(application,executable,node.Kind=="import"?node.ImportMode:null,files,document,context.Authorized,cancellation);
            context.FileOutcomes[node.Id]=batch.Files;
            return new(batch.Success,batch.Success && batch.Files.All(f=>f.Verified),batch.Message,batch.Document);
        }
        if(node.Kind=="import")return new(false,false,"该软件没有所选导入模式的适配器。");
        int accepted=0;
        foreach(var file in files)
        {
            await _native.Run(()=>
            {
                context.Check(cancellation);ActionTargetResolver.Revalidate(file);
                // ArgumentList quotes each selected filename. No shell, template expansion, or app activation shortcut.
                context.Check(cancellation);_platform.OpenFile(executable,file.Path);return true;
            },cancellation);accepted++;
        }
        return new(true,false,$"指定软件已接受 {accepted} 个文件请求；文档状态未核验。");
    }
    internal static string? AdobeApplication(string executable)=>Path.GetFileNameWithoutExtension(executable).ToLowerInvariant() switch{"photoshop"=>"Photoshop","illustrator"=>"Illustrator",_=>null};
    public Task<object> CapabilitiesAsync()=>_native.Run<object>(()=>
    {
        var apps=new List<object>();
        var state=_state();
        var targets=state.Projects.SelectMany(p=>p.Items.Select(i=>(Reference:new SavedTarget{ProjectId=p.Id,ItemId=i.Id},Item:i)))
            .Concat((state.Actions??[]).SelectMany(a=>(a.CustomTargets??[]).Select(i=>(Reference:new SavedTarget{ActionId=a.Id,TargetId=i.Id},Item:i))));
        foreach(var target in targets.Where(t=>t.Item.Kind=="app").Take(200))
            {
                var item=target.Item;
                var executable=File.Exists(item.Path)?_platform.Identify(item.Path):null;
                var app=executable is null?null:AdobeApplication(executable);
                var modes=app=="Photoshop"?new[]{"psLayers","psSmartObject"}:app=="Illustrator"?new[]{"aiEmbedded","aiLinked"}:Array.Empty<string>();
                var capability=new Dictionary<string,object>{{"openWith",executable is not null},{"importModes",modes},{"message",app is null?"文件参数请求；文档状态未核验":"内置适配器可用；实际版本、活动实例和文档将在运行时核验，未进行实时探测。"}};
                if(target.Reference.ActionId is {} actionId){capability["actionId"]=actionId;capability["targetId"]=target.Reference.TargetId!;}
                else{capability["projectId"]=target.Reference.ProjectId!;capability["itemId"]=target.Reference.ItemId!;}
                apps.Add(capability);
            }
        return new{apps,tabs=false,note="标签能力需在实际 Explorer 操作中核验；能力列表不启动或连接 Adobe。"};
    },default);
    public void Dispose(){_native.Dispose();_adobe.Dispose();}
}
