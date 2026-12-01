using System.Collections.Concurrent;
namespace Luma.Host.Services;

public sealed record AdobeFileOutcome(int Index,bool Success,bool Verified,string Message,string? ObjectId=null);
public sealed record AdobeBatchOutcome(bool Success,AdobeDocument? Document,IReadOnlyList<AdobeFileOutcome> Files,string Message);
public interface IAdobeActionPlatform : IDisposable
{
    AdobeDocument Capture(string application,string executable);
    bool IsCurrent(AdobeDocument document);
    bool IsReady(string application,string executable);
    AdobeDocument Open(string application,string executable,string file);
    string Import(AdobeDocument document,string mode,string file);
}

/// <summary>Exactly one bounded STA per Adobe app; cancellation never frees a blocked COM worker.</summary>
public sealed class AdobeActionAdapter : IDisposable
{
    private sealed class Worker : IDisposable
    {
        private readonly BlockingCollection<Action<IAdobeActionPlatform>> _queue=new(8);
        public Worker(Func<IAdobeActionPlatform> factory,string name)
        {
            var thread=new Thread(()=>{using var platform=factory();foreach(var work in _queue.GetConsumingEnumerable())work(platform);}){IsBackground=true,Name="Luma Adobe "+name};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();
        }
        public Task<T> Run<T>(Func<IAdobeActionPlatform,T> work)
        {
            var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try{if(!_queue.TryAdd(p=>{try{result.TrySetResult(work(p));}catch(Exception ex){result.TrySetException(ex);}}))result.TrySetException(new InvalidOperationException("Adobe 操作队列已满。"));}
            catch(InvalidOperationException){result.TrySetException(new InvalidOperationException("Adobe 适配器正在退出。"));}
            return result.Task;
        }
        public void Dispose()=>_queue.CompleteAdding();
    }
    private readonly Lazy<Worker> _photoshop;
    private readonly Lazy<Worker> _illustrator;
    private readonly object _gate=new();
    private bool _disposed;
    public AdobeActionAdapter(Func<IAdobeActionPlatform>? factory=null)
    {factory??=()=>new WindowsAdobeActionPlatform();_photoshop=new(()=>new(factory,"Photoshop"));_illustrator=new(()=>new(factory,"Illustrator"));}
    private Worker For(string app)
    {lock(_gate){if(_disposed)throw new ObjectDisposedException(nameof(AdobeActionAdapter));return app switch{"Photoshop"=>_photoshop.Value,"Illustrator"=>_illustrator.Value,_=>throw new InvalidOperationException("没有此软件的 Adobe 适配器。")};}}
    public Task<bool> ReadyAsync(string app,string executable,Func<bool> authorized,CancellationToken token)=>For(app).Run(p=>{token.ThrowIfCancellationRequested();return authorized() && p.IsReady(app,executable);});
    public Task<AdobeBatchOutcome> ExecuteAsync(string app,string executable,string? mode,IReadOnlyList<FrozenActionFile> files,AdobeDocument? target,Func<bool> authorized,CancellationToken token)
        =>For(app).Run(p=>Execute(p,app,executable,mode,files,target,authorized,token));
    private static AdobeBatchOutcome Execute(IAdobeActionPlatform platform,string app,string executable,string? mode,IReadOnlyList<FrozenActionFile> files,AdobeDocument? target,Func<bool> authorized,CancellationToken token)
    {
        var results=new List<AdobeFileOutcome>();
        void Check(){token.ThrowIfCancellationRequested();if(!authorized())throw new InvalidOperationException("动作入口已变更。");}
        try
        {
            Check();
            if(mode is not null)target??=platform.Capture(app,executable);
            for(var index=0;index<files.Count;index++)
            {
                Check();var file=files[index];ActionTargetResolver.Revalidate(file);Check();
                if(!platform.IsReady(app,executable))throw new InvalidOperationException("软件忙碌或自动化接口未就绪。");
                Check();
                if(mode is null){target=platform.Open(app,executable,file.Path);results.Add(new(index,true,true,"文档已核验"));}
                else
                {
                    if(target!.Application!=app || !platform.IsCurrent(target))throw new InvalidOperationException("目标文档已切换或关闭，未导入到其他文档。");
                    Check();var identity=platform.Import(target,mode,file.Path);results.Add(new(index,true,true,"已验证新增对象",identity));
                }
            }
            return new(true,target,results,$"已验证文件 1–{results.Count} 的实际结果；未保存或关闭目标文档。");
        }
        catch(OperationCanceledException){return new(false,target,results,$"已停止；已完成 {results.Count}/{files.Count} 个文件，不会自动重试。");}
        catch(Exception ex)
        {
            results.Add(new(results.Count,false,false,ex is InvalidOperationException?ex.Message:"Adobe 拒绝操作或忙碌，当前文件结果未确认。"));
            return new(false,target,results,$"部分结果：前 {results.Count(r=>r.Success)}/{files.Count} 个文件已确认，第 {results.Count} 个失败或未确认。{results[^1].Message}");
        }
    }
    public void Dispose(){lock(_gate){if(_disposed)return;_disposed=true;if(_photoshop.IsValueCreated)_photoshop.Value.Dispose();if(_illustrator.IsValueCreated)_illustrator.Value.Dispose();}}
}
