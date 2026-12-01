using System.Text.Json;
using Luma.Host.Bridge;
namespace Luma.Host.Services;

public sealed record ActionDropResult(string Status,string Message);
/// <summary>One bounded, source-bound reference. Pinning uses the current saved graph and CAS.</summary>
public sealed class ActionDragLease(StateStore store,Action<AppState> changed,Func<long>? clock=null)
{
 private sealed record Lease(string Token,string Id,Func<bool> SourceAlive,long Expires);
 private Lease? _lease;
 private long Now => (clock??(()=>Environment.TickCount64))();
 public ActionDropResult Result {get;private set;}=new("cancelled","拖放已取消，未添加或执行动作");
 public string? SavedName => _lease is {} l?store.Current.Actions?.FirstOrDefault(a=>a.Id==l.Id)?.Name:null;
 public bool Active => _lease is not null;
 public string Begin(string id,Func<bool> sourceAlive){if(Active)throw new InvalidOperationException("已有动作正在拖放");if(!sourceAlive()||store.Current.Actions?.Any(a=>a.Id==id)!=true)throw new InvalidOperationException("请选择仍存在的已保存动作");var token=Guid.NewGuid().ToString("N");_lease=new(token,id,sourceAlive,Now+120000);Result=new("cancelled","拖放已取消，未添加或执行动作");return token;}
 public bool Accepts(string? token)=>_lease is {} l&&l.Token==token&&Now<l.Expires&&l.SourceAlive()&&store.Current.Actions?.Any(a=>a.Id==l.Id)==true;
 public bool Drop(string? token){if(!Accepts(token))return false;var lease=_lease!;_lease=null;var current=store.Current;var saved=current.Actions?.FirstOrDefault(a=>a.Id==lease.Id);if(saved is null)return false;if(saved.Pinned){Result=new("exists","此动作已在顶部面板，未重复添加或执行");return true;}var next=JsonSerializer.Deserialize<AppState>(JsonSerializer.Serialize(current,ContractsJson.Options),ContractsJson.Options)!;next.Actions!.First(a=>a.Id==lease.Id).Pinned=true;if(!lease.SourceAlive()||Now>=lease.Expires)return false;var result=store.Save(next,current.Revision);if(result.Outcome!=SaveOutcome.Saved){Result=new("cancelled",result.Message);return false;}changed(result.State!);Result=new("added","已添加动作入口，未执行动作");return true;}
 public void End()=>_lease=null;
}
