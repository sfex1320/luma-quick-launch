using System.Text.Json;
using Luma.Host.Desktop;
namespace Luma.Host.Bridge;

public sealed partial class BridgeRouter
{
    private sealed class DesktopClientLease { public volatile bool Alive = true; }
    private readonly Dictionary<IHostClient,DesktopClientLease> _desktopClientLeases = new();
    private readonly HashSet<Task> _desktopResponses = new();
    public Task DrainDesktopResponsesAsync() { lock(_gate) return Task.WhenAll(_desktopResponses); }
    private static void DesktopFields(JsonElement value, params string[] fields)
    {
        if(value.ValueKind!=JsonValueKind.Object) throw new ArgumentException("桌面请求参数无效。");
        var names=value.EnumerateObject().Select(p=>p.Name).ToArray();
        if(names.Length!=fields.Length || names.Distinct(StringComparer.Ordinal).Count()!=names.Length || names.Any(n=>!fields.Contains(n,StringComparer.Ordinal)))
            throw new ArgumentException("桌面请求包含缺失、重复或额外字段。");
    }
    private static void DesktopEnvelope(JsonElement value)
    {
        DesktopFields(value,"protocol","type","id","method","params");
        var id=value.GetProperty("id").GetString();
        if(string.IsNullOrWhiteSpace(id) || id.Length>200) throw new ArgumentException("桌面请求标识无效。");
    }
    private async Task HandleDesktopOrganizer(IHostClient source,string id,string method,JsonElement parameters)
    {
        bool disable=false;int revision=0;int categoryCount=6;string? selectionMode=null;bool allowCrossScreen=false;var overrides=new List<DesktopCategoryOverride>();
        switch(method)
        {
            case "desktop.preview": case "desktop.getStatus": case "desktop.restore": DesktopFields(parameters);break;
            case "desktop.organize":
                DesktopFields(parameters,"disableAutoArrange");
                if(parameters.GetProperty("disableAutoArrange").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException("自动排列选择无效。");
                disable=parameters.GetProperty("disableAutoArrange").GetBoolean();break;
            case "desktop.saveCategories":
                DesktopFields(parameters,"expectedRevision","overrides");
                var rev=parameters.GetProperty("expectedRevision");var items=parameters.GetProperty("overrides");
                if(rev.ValueKind!=JsonValueKind.Number || !rev.TryGetInt32(out revision) || revision<0 || items.ValueKind!=JsonValueKind.Array || items.GetArrayLength()>4096) throw new ArgumentException("分类版本或数量无效。");
                var ids=new HashSet<string>(StringComparer.Ordinal);
                foreach(var item in items.EnumerateArray())
                {
                    DesktopFields(item,"id","category");var key=item.GetProperty("id");var category=item.GetProperty("category");
                    if(key.ValueKind!=JsonValueKind.String || category.ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()) || key.GetString()!.Length>2048 || key.GetString()!.Any(char.IsControl) || !ids.Add(key.GetString()!) || !DesktopClassifier.Categories.Contains(category.GetString()!)) throw new ArgumentException("分类项目无效。");
                    overrides.Add(new(key.GetString()!,category.GetString()!));
                }break;
            case "desktop.saveOptions":
                if(parameters.ValueKind==JsonValueKind.Object && parameters.EnumerateObject().Count()==2)
                    DesktopFields(parameters,"expectedRevision","categoryCount");
                else
                {
                    DesktopFields(parameters,"expectedRevision","categoryCount","selectionMode","allowCrossScreen");
                    var mode=parameters.GetProperty("selectionMode");var cross=parameters.GetProperty("allowCrossScreen");
                    if(mode.ValueKind!=JsonValueKind.String || mode.GetString() is not ("fixed" or "automatic") || cross.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new ArgumentException("分类模式或跨屏选择无效。");
                    selectionMode=mode.GetString();allowCrossScreen=cross.GetBoolean();
                }
                var optionsRevision=parameters.GetProperty("expectedRevision");var count=parameters.GetProperty("categoryCount");
                if(optionsRevision.ValueKind!=JsonValueKind.Number || !optionsRevision.TryGetInt32(out revision) || revision<0 ||
                    count.ValueKind!=JsonValueKind.Number || !count.TryGetInt32(out categoryCount) || categoryCount is <1 or >12)
                    throw new ArgumentException("分类版本或数量无效。");
                break;
        }
        Task<object> admitted;
        var delivery=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(_gate)
        {
            if(!_desktopClientLeases.TryGetValue(source,out var lease) || !lease.Alive) {RespondError(source,id,ProtocolErrors.Cancelled);return;}
            if(DesktopOrganizer is not { } service) {RespondError(source,id,ProtocolErrors.InternalError,"桌面整理服务不可用。");return;}
            // Callback only reads a volatile lease, avoiding inverse router/service lock acquisition.
            var generation=source.SessionGeneration;
            bool Alive()=>lease.Alive && source.SessionGeneration==generation;
            admitted=method switch {
                "desktop.preview"=>Box(service.GetStatusAsync(Alive, includePreview: true)),
                "desktop.getStatus"=>Box(service.GetStatusAsync(Alive)),
                "desktop.organize"=>Box(service.OrganizeAsync(disable,Alive)),
                "desktop.restore"=>Box(service.RestoreAsync(Alive)),
                "desktop.saveOptions"=>Box(selectionMode is null ? service.SaveOptionsAsync(revision,categoryCount,Alive) : service.SaveOptionsAsync(revision,categoryCount,selectionMode,allowCrossScreen,Alive)),
                _=>Box(service.SaveCategoriesAsync(revision,overrides,Alive))
            };
            _desktopResponses.Add(delivery.Task);
        }
        try { RespondOk(source,id,await admitted); } // Retain the final outcome even when the source detaches after admission.
        finally { delivery.TrySetResult(true); lock(_gate) _desktopResponses.Remove(delivery.Task); }
        static async Task<object> Box<T>(Task<T> task)=> (await task)!;
    }
}
