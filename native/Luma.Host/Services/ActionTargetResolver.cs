using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
namespace Luma.Host.Services;

public sealed record FrozenActionTarget(SavedTarget Reference, string Path, string Kind, string Fingerprint);
public sealed record FrozenActionFile(string Path, long Length, DateTime LastWriteUtc);
public sealed class ActionExecutionContext
{
    private readonly Func<AppState> _state;
    private readonly Func<bool> _admission;
    internal ActionExecutionContext(Func<AppState> state, Func<bool> admission) { _state=state;_admission=admission; }
    public Dictionary<SavedTarget,FrozenActionTarget> Targets { get; } = [];
    public Dictionary<string,IReadOnlyList<FrozenActionFile>> Files { get; } = [];
    public Dictionary<SavedTarget,string> Software { get; } = [];
    public Dictionary<string,FrozenActionFile> SoftwareFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public System.Collections.Concurrent.ConcurrentDictionary<string,AdobeDocument> Documents { get; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<string,IReadOnlyList<AdobeFileOutcome>> FileOutcomes { get; } = new();
    public bool Authorized()
    {
        if(!_admission())return false;
        var current=_state();
        if(!Targets.Values.All(t=>ActionTargetResolver.Fingerprint(ActionGraphValidator.Find(current,t.Reference))==t.Fingerprint))return false;
        try{foreach(var file in SoftwareFiles.Values)ActionTargetResolver.Revalidate(file);return true;}catch{return false;}
    }
    public void Check(CancellationToken token) { token.ThrowIfCancellationRequested();if(!Authorized())throw new InvalidOperationException("入口、按钮或快捷键绑定已变更，已停止后续操作。");foreach(var file in SoftwareFiles.Values)ActionTargetResolver.Revalidate(file);token.ThrowIfCancellationRequested(); }
}

public sealed class ActionTargetResolver(Func<AppState> state)
{
    // Fixed IO admission also covers slow network enumeration. Timeout never releases an occupied slot.
    private static readonly SemaphoreSlim IoSlots = new(2,2);
    internal static string Fingerprint(LaunchItem? item) => item is null ? "" : JsonSerializer.Serialize(new {item.Path,item.Kind,item.Launch},ContractsJson.Options);
    public ActionExecutionContext Capture(ActionDefinition graph,AppState snapshot,Func<bool>? admission = null)
    {
        var context=new ActionExecutionContext(state,admission??(()=>true));
        foreach(var n in graph.Nodes)
            foreach(var reference in new[]{n.Target,n.App,n.SourceFolder}.Where(r=>r is not null).Cast<SavedTarget>().Concat(n.Files??[]))
            {
                var saved=ActionGraphValidator.Find(snapshot,reference)??throw new InvalidOperationException("保存入口已失效。");
                context.Targets[reference]=new(reference,saved.Path,saved.Kind,Fingerprint(saved));
            }
        return context;
    }
    public async Task FreezeFilesAsync(ActionDefinition graph,ActionExecutionContext context,CancellationToken cancellation)
    {
        if(!graph.Nodes.Any(n=>n.Kind is "openWith" or "import"))return;
        if(!await IoSlots.WaitAsync(0,cancellation))throw new InvalidOperationException("文件检查正忙，请稍后重试。");
        var operation=Task.Run(()=>
        {
            try
            {
                foreach(var node in graph.Nodes.Where(n=>n.Kind is "openWith" or "import"))
                {
                    context.Check(cancellation);
                    IEnumerable<string> paths;
                    if(node.Files is { } files)paths=files.Select(f=>context.Targets[f].Path);
                    else
                    {
                        var root=context.Targets[node.SourceFolder!].Path;ValidatePath(root,true);
                        var extensions=node.Extensions!.ToHashSet(StringComparer.OrdinalIgnoreCase);
                        paths=Directory.EnumerateFiles(root,"*",SearchOption.TopDirectoryOnly).Where(p=>extensions.Contains(Path.GetExtension(p)));
                    }
                    var selected=new List<FrozenActionFile>();
                    foreach(var path in paths)
                    {
                        context.Check(cancellation);
                        if(selected.Count==100)throw new InvalidOperationException("文件选择超过 100 个，未执行任何文件操作。");
                        ValidatePath(path,false);var info=new FileInfo(path);selected.Add(new(path,info.Length,info.LastWriteTimeUtc));
                    }
                    if(selected.Count==0)throw new InvalidOperationException("文件选择为空。");
                    context.Files[node.Id]=selected.OrderBy(f=>f.Path,StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
            finally {IoSlots.Release();}
        },CancellationToken.None);
        // The operation retains its fixed IO slot even if a network filesystem stalls.
        await operation.WaitAsync(TimeSpan.FromSeconds(5),cancellation);
    }
    public static void ValidatePath(string path,bool directory)
    {
        if(PathRules.Validate(path) is not null || !Path.IsPathFullyQualified(path) || (directory ? !Directory.Exists(path) : !File.Exists(path)))throw new InvalidOperationException("目标已移动或无法访问。");
        for(var at=Path.GetFullPath(path);!string.IsNullOrEmpty(at);at=Path.GetDirectoryName(at))
            if((File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("动作不接受重解析路径。");
    }
    public static void Revalidate(FrozenActionFile file)
    {
        ValidatePath(file.Path,false);var current=new FileInfo(file.Path);
        if(current.Length!=file.Length || current.LastWriteTimeUtc!=file.LastWriteUtc)throw new InvalidOperationException("源文件在运行期间已变更，请重新运行动作。");
    }
}
