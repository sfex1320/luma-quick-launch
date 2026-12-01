using Luma.Host.Bridge;
namespace Luma.Host.Services;
public static class ActionGraphValidator
{
    public static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 200;
    public static List<string> Validate(ActionDefinition graph, AppState? state = null)
    {
        var errors = new List<string>();
        if (graph is null) return ["动作不能为空。"];
        if (!ValidId(graph.Id) || string.IsNullOrWhiteSpace(graph.Name) || graph.Name.Length > 60 || graph.Description is null || graph.Description.Length > 160 || !StateValidator.Colors.Contains(graph.Color)) errors.Add("动作名称、描述、颜色或编号无效。");
        if (graph.Nodes is null || graph.Edges is null || graph.Nodes.Count is < 2 or > 64 || graph.Edges.Count > 128) return ["动作最多 64 个节点、128 条连线，且至少包含开始和完成。"];
        if (graph.Viewport is { } v && (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Zoom) || v.Zoom is < 0.1 or > 4)) errors.Add("画布视口无效。");
        if(graph.CustomTargets is {} targets)
        {
            if(targets.Count>200)errors.Add("每条动作最多 200 个自定义目标。");
            var ids=new HashSet<string>();
            foreach(var t in targets)
                if(t is null || !ValidId(t.Id) || !ids.Add(t.Id) || string.IsNullOrEmpty(t.Name) || t.Name.Length>120 || t.Kind is not ("app" or "file" or "folder") || t.Path is null || t.Path.Length is <1 or >4096 || t.Path.IndexOfAny(['\r','\n','\0'])>=0 || PathRules.Validate(t.Path) is not null || !System.IO.Path.IsPathFullyQualified(t.Path) || t.Launch is not null || t.Note is not null || t.WebsiteIcon is not null)errors.Add("自定义目标无效、重复或包含不支持的字段。");
        }
        var nodes = new Dictionary<string, ActionNode>(StringComparer.Ordinal);
        foreach (var n in graph.Nodes)
        {
            if (n is null || !ValidId(n.Id) || !nodes.TryAdd(n.Id, n)) { errors.Add("节点编号无效或重复。"); continue; }
            if (!double.IsFinite(n.X) || !double.IsFinite(n.Y) || n.Label?.Length > 120 || n.FailurePolicy is not (null or "stop" or "continue")) errors.Add("节点位置、名称或失败策略无效。");
            if (n.Container is not (null or "window" or "tab") || n.Repeat is not (null or "reuse" or "new")) errors.Add("打开策略无效。");
            if(n.BeforeDelayMs is not null && (n.BeforeDelayMs<0 || n.BeforeDelayMs>600000 || n.BeforeDelayMs%100!=0 || n.Kind is "start" or "end" or "delay"))errors.Add("执行前延迟仅用于操作步骤，须为 0–600 秒、精度 0.1 秒。");
            var open = n.Kind is "openApp" or "openFolder" or "openFile";
            var files = n.Kind is "openWith" or "import";
            var app = files || n.Kind == "waitReady";
            if (!open && n.Target is not null || !app && n.App is not null || !files && (n.Files is not null || n.SourceFolder is not null || n.Extensions is not null) || n.Kind != "delay" && n.DelayMs is not null || n.Kind != "waitReady" && n.TimeoutMs is not null || n.Kind != "openFolder" && n.Container is not null || n.Kind is not ("openApp" or "openFolder") && n.Repeat is not null || n.Kind != "import" && (n.ImportMode is not null || n.DocumentNodeId is not null)) errors.Add("节点包含不适用的参数。");
            if (open) CheckTarget(n.Target, n.Kind == "openApp" ? "app" : n.Kind == "openFolder" ? "folder" : "file");
            if (app) CheckTarget(n.App, "app");
            if (files)
            {
                if ((n.Files is not null) == (n.SourceFolder is not null)) errors.Add("必须选择明确文件列表或一个来源目录。");
                if (n.Files is { } list)
                {
                    if (list.Count is < 1 or > 100 || list.Distinct().Count() != list.Count) errors.Add("文件列表需为 1–100 个不同入口。");
                    foreach (var file in list) CheckTarget(file, "file");
                    if (n.Extensions is not null) errors.Add("扩展名筛选仅用于来源目录。");
                }
                if (n.SourceFolder is not null)
                {
                    CheckTarget(n.SourceFolder, "folder");
                    if (n.Extensions is not { Count: > 0 and <= 32 } || n.Extensions.Any(e => e is null || !System.Text.RegularExpressions.Regex.IsMatch(e, @"^\.[a-zA-Z0-9]{1,16}$"))) errors.Add("目录来源需要明确扩展名筛选。");
                }
            }
            switch (n.Kind)
            {
                case "start": case "end": case "openApp": case "openFolder": case "openFile": case "openWith": break;
                case "delay": if (n.DelayMs is null or < 0 or > 600000 || n.DelayMs % 100 != 0) errors.Add("等待须为 0–600 秒，精度 0.1 秒。"); break;
                case "waitReady": if (n.TimeoutMs is null or < 5000 or > 120000) errors.Add("就绪超时须为 5–120 秒。"); break;
                case "import":
                    if (n.ImportMode is not ("psLayers" or "psSmartObject" or "aiEmbedded" or "aiLinked")) errors.Add("导入模式无效。");
                    var saved = Find(state, n.App);
                    if (saved is not null && System.IO.Path.GetExtension(saved.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        var name = System.IO.Path.GetFileNameWithoutExtension(saved.Path);
                        if (n.ImportMode?.StartsWith("ps", StringComparison.Ordinal) == true ? !name.Equals("Photoshop",StringComparison.OrdinalIgnoreCase) : !name.Equals("Illustrator",StringComparison.OrdinalIgnoreCase)) errors.Add("导入模式与软件不匹配。");
                    }
                    break;
                default: errors.Add("未知动作节点类型。"); break;
            }
        }
        var edgeIds = new HashSet<string>(); var pairs = new HashSet<(string,string)>();
        var incoming = nodes.Keys.ToDictionary(id=>id,_=>new List<string>()); var outgoing = nodes.Keys.ToDictionary(id=>id,_=>new List<string>());
        foreach (var e in graph.Edges)
        {
            if (e is null || !ValidId(e.Id) || !edgeIds.Add(e.Id) || e.Source is null || e.Target is null || !nodes.ContainsKey(e.Source) || !nodes.ContainsKey(e.Target) || e.Source == e.Target || !pairs.Add((e.Source,e.Target))) { errors.Add("连线无效、重复或目标不存在。");continue; }
            incoming[e.Target].Add(e.Source);outgoing[e.Source].Add(e.Target);
        }
        var starts=nodes.Values.Where(n=>n.Kind=="start").ToArray();
        if (starts.Length!=1 || !nodes.Values.Any(n=>n.Kind=="end")) errors.Add("必须恰好一个开始、至少一个完成节点。");
        foreach(var n in nodes.Values)
            if (n.Kind=="start" && incoming[n.Id].Count!=0 || n.Kind=="end" && outgoing[n.Id].Count!=0 || n.Kind!="end" && outgoing[n.Id].Count==0) errors.Add("开始不能有上游，完成不能有下游，所有步骤须通向完成。");
        var degree=incoming.ToDictionary(p=>p.Key,p=>p.Value.Count);var queue=new Queue<string>(degree.Where(p=>p.Value==0).Select(p=>p.Key));int visited=0;
        while(queue.TryDequeue(out var id)) { visited++;foreach(var next in outgoing[id]) if(--degree[next]==0) queue.Enqueue(next); }
        if(visited!=nodes.Count) errors.Add("动作不能包含循环。");
        bool Reaches(string from,string to) { var seen=new HashSet<string>();var pending=new Stack<string>();pending.Push(from);while(pending.TryPop(out var at)){if(at==to)return true;if(seen.Add(at))foreach(var next in outgoing[at])pending.Push(next);}return false; }
        if(starts.Length==1 && nodes.Keys.Any(id=>!Reaches(starts[0].Id,id))) errors.Add("存在无法从开始到达的节点。");
        foreach(var n in nodes.Values.Where(n=>n.DocumentNodeId is not null))
            if(!nodes.TryGetValue(n.DocumentNodeId!,out var source) || source.Kind!="openWith" || source.App!=n.App || !Reaches(source.Id,n.Id) || source.Files?.Count != 1) errors.Add("目标文档必须来自同一软件的上游单文件打开节点。");
        foreach(var n in nodes.Values.Where(n=>n.Kind=="waitReady"))
            if(!nodes.Values.Any(source=>(source.Kind=="openApp" && source.Target==n.App || source.Kind=="openWith" && source.App==n.App) && Reaches(source.Id,n.Id)))errors.Add("等待就绪必须选择上游已打开的软件。");
        return errors;

        void CheckTarget(SavedTarget? target,string kind)
        {
            if(target is null || (target.ActionId is not null ? !ValidId(target.ActionId)||!ValidId(target.TargetId)||target.ActionId!=graph.Id||target.ProjectId is not null||target.ItemId is not null : !ValidId(target.ProjectId)||!ValidId(target.ItemId)||target.TargetId is not null)) { errors.Add("节点缺少有效的保存入口或自定义目标来源错误。");return; }
            if(state is not null && Find(state,target)?.Kind!=kind) errors.Add("节点引用的保存入口不存在或类型不符。");
        }
    }
    internal static LaunchItem? Find(AppState? state,SavedTarget? target) => target is null ? null : target.ActionId is not null ? state?.Actions?.FirstOrDefault(a=>a?.Id==target.ActionId)?.CustomTargets?.FirstOrDefault(t=>t?.Id==target.TargetId) : state?.Projects?.FirstOrDefault(p=>p?.Id==target.ProjectId)?.Items?.FirstOrDefault(i=>i?.Id==target.ItemId);
}
