namespace Luma.Host.Desktop;

/// <summary>No queue and no abandoned COM workers. Each admitted operation owns one STA and its COM scope.</summary>
public sealed class DesktopOrganizerService : IDisposable
{
    private readonly object gate = new();
    private readonly DesktopLayoutStore store;
    private readonly Func<IDesktopPlatform> factory;
    private Task active = Task.CompletedTask;
    private bool closing;
    public DesktopOrganizerService(string dataDirectory, Func<IDesktopPlatform>? factory = null)
    { store = new(dataDirectory); this.factory = factory ?? (() => new WindowsDesktopPlatform()); }

    public Task<DesktopStatus> GetStatusAsync(Func<bool>? sourceAlive = null, bool includePreview = false) => Admit(() =>
    {
        try
        {
            var state = store.Read();
            using var platform = factory();
            var scene = platform.Capture();
            if (sourceAlive?.Invoke() == false) return Unavailable("来源页面已关闭，已取消读取。");
            var status = Status(state, scene, "桌面布局已读取。");
            if (!includePreview) return status;
            try
            {
                var items = scene.Items.ToDictionary(item => item.Id, StringComparer.Ordinal);
                var moves = PlanLayout(scene, state).Placements
                    .Where(target => items[target.Id].X != target.X || items[target.Id].Y != target.Y)
                    .Select(target => items[target.Id].Name).ToArray();
                return status with { PlannedMoves = moves };
            }
            catch (Exception ex) { return status with { PreviewError = ex.Message }; }
        }
        catch(Exception e) { return Unavailable(e.Message); }
    }, Unavailable,sourceAlive);
    private static DesktopPlan PlanLayout(DesktopScene scene, DesktopStoredState state) =>
        DesktopLayoutPlanner.Plan(scene, state.Overrides, state.CategoryCount, state.AllowCrossScreen, state.SelectionMode == "automatic");

    public Task<DesktopResult> OrganizeAsync(bool disableAutoArrange, Func<bool>? sourceAlive = null) => Admit(()=>Operate(false,disableAutoArrange,sourceAlive),Failure,sourceAlive);
    public Task<DesktopResult> RestoreAsync(Func<bool>? sourceAlive = null) => Admit(()=>Operate(true,false,sourceAlive),Failure,sourceAlive);
    public Task<DesktopStatus> SaveOptionsAsync(int expectedRevision, int categoryCount, Func<bool>? sourceAlive = null)
        => SaveOptionsCoreAsync(expectedRevision,categoryCount,null,null,sourceAlive);
    public Task<DesktopStatus> SaveOptionsAsync(int expectedRevision, int categoryCount, string selectionMode, bool allowCrossScreen, Func<bool>? sourceAlive = null)
        => selectionMode is not ("fixed" or "automatic") ? Task.FromResult(Unavailable("分类模式无效。")) :
            SaveOptionsCoreAsync(expectedRevision,categoryCount,selectionMode,allowCrossScreen,sourceAlive);
    private Task<DesktopStatus> SaveOptionsCoreAsync(int expectedRevision, int categoryCount, string? selectionMode, bool? allowCrossScreen, Func<bool>? sourceAlive)
    {
        // Reject before admission, file IO or creation of the Shell adapter.
        if (expectedRevision < 0 || categoryCount is < 1 or > 12) return Task.FromResult(Unavailable("分类版本或数量无效。"));
        return Admit(() =>
        {
            try
            {
                var state = store.Read(); using var p = factory(); var scene = p.Capture(); DesktopSceneChecks.Validate(scene);
                if (expectedRevision != state.Revision) return Status(state, scene, "整理选项已变化，请刷新后重试。");
                var next = state with { Revision = checked(state.Revision + 1), CategoryCount = categoryCount,
                    SelectionMode = selectionMode ?? state.SelectionMode, AllowCrossScreen = allowCrossScreen ?? state.AllowCrossScreen };
                lock (gate) if (closing || sourceAlive?.Invoke() == false) return Unavailable("来源页面已关闭或程序正在退出，未保存整理选项。");
                store.Write(next);
                return Status(next, scene, "桌面整理选项已保存。") with { SaveAccepted = true };
            }
            catch (Exception e) { return Unavailable(e.Message); }
        }, Unavailable, sourceAlive);
    }
    public Task<DesktopStatus> SaveCategoriesAsync(int expectedRevision,IReadOnlyList<DesktopCategoryOverride> overrides, Func<bool>? sourceAlive = null)
    {
        // Freeze caller-owned input before crossing the admission boundary; bounded before copying.
        if(overrides is null || overrides.Count>4096) return Task.FromResult(Unavailable("桌面分类数量无效。"));
        var copy=overrides.ToArray();
        return Admit(()=>
        {
            try
            {
                var state=store.Read(); using var p=factory(); var scene=p.Capture(); DesktopSceneChecks.Validate(scene);
                if(expectedRevision!=state.Revision) return Status(state,scene,"分类已变化，请刷新后重试。");
                var ids=scene.Items.Where(i=>!i.System).Select(i=>i.Id).ToHashSet(StringComparer.Ordinal);
                if(copy.Any(o=>o is null || !ids.Contains(o.Id) || !DesktopClassifier.Categories.Contains(o.Category)) || copy.Select(o=>o.Id).Distinct().Count()!=copy.Length)
                    return Status(state,scene,"分类项目无效或包含系统图标。");
                state=state with{Revision=checked(state.Revision+1),Overrides=copy.Where(o=>o.Category!=DesktopClassifier.Classify(scene.Items.Single(i=>i.Id==o.Id))).ToDictionary(o=>o.Id,o=>o.Category,StringComparer.Ordinal)};
                lock(gate) if(closing || sourceAlive?.Invoke()==false) return Unavailable("来源页面已关闭或程序正在退出，未保存分类。");
                store.Write(state); return Status(state,scene,"桌面分类已保存。") with{SaveAccepted=true};
            }
            catch(Exception e){return Unavailable(e.Message);}
        },Unavailable,sourceAlive);
    }
    public Task ShutdownAsync(){lock(gate){closing=true;return active;}}
    public void Dispose(){lock(gate)closing=true;}
    private Task<T> Admit<T>(Func<T> operation,Func<string,T> rejection,Func<bool>? sourceAlive=null)
    {
        lock(gate)
        {
            if(closing || !active.IsCompleted) return Task.FromResult(rejection(closing?"桌面服务正在退出。":"桌面操作正在进行，请稍后重试。"));
            var completion=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            active=completion.Task;
            var thread=new Thread(()=>
            {
                T result;
                try { result=sourceAlive?.Invoke()==false?rejection("来源页面已关闭，已取消尚未提交的操作。"):operation(); } catch(Exception e) { result=rejection(e.Message); }
                // The operation's using/finally cleanup is complete before publishing completion.
                completion.TrySetResult(result);
            }) { IsBackground=true,Name="Luma desktop operation" };
            thread.SetApartmentState(ApartmentState.STA);
            try{thread.Start();}catch(Exception e){completion.TrySetResult(rejection(e.Message));}
            return completion.Task;
        }
    }
    private DesktopResult Operate(bool restore,bool disableAutoArrange,Func<bool>? sourceAlive)
    {
        DesktopStoredState? state=null;
        DesktopResult? observed=null;
        bool committed=false;
        void BeforeNativeCommit()
        {
            lock(gate)
            {
                if(committed)return;
                if(closing || sourceAlive?.Invoke()==false)
                    throw new DesktopCommitRejectedException("来源页面已关闭或程序正在退出，已取消尚未提交的桌面更改。");
                // This is invoked by the actual adapter after its final potentially slow reads.
                // Once the first native write is attempted, source loss cannot abandon cleanup.
                committed=true;
            }
        }
        try
        {
            state=store.Read(); using var p=factory(); var before=p.Capture(); DesktopSceneChecks.Validate(before);
            if(before.AutoArrange && (!disableAutoArrange || restore)) return SaveResult(state,Failure("桌面自动排列已开启，请选择关闭自动排列并整理。"));
            IReadOnlyList<DesktopPlacement> targets;
            bool restoreFlagSafe=true;
            if(restore)
            {
                if(state.Undo is null) return SaveResult(state,Failure("没有可恢复的桌面布局。"));
                if(!DesktopSceneChecks.Topology(state.Undo.Scene,before)) return SaveResult(state,Failure("桌面视图或屏幕布局已变化，未恢复图标。"));
                targets=state.Undo.Scene.Items.Where(i=>!i.System && before.Items.Any(c=>DesktopSceneChecks.ItemIdentity(i,c))).Select(i=>new DesktopPlacement(i.Id,i.X,i.Y)).ToArray();
                ValidateTargets(before,targets);
                var saved=state.Undo.Scene;
                // Enabling auto-arrange is a global write. Added/replaced/deleted identities or
                // moved protected icons must never be exposed to an unplanned Shell reflow.
                restoreFlagSafe=saved.Items.Count==before.Items.Count &&
                    saved.Items.All(i=>before.Items.Any(c=>DesktopSceneChecks.ItemIdentity(i,c))) &&
                    saved.Items.Where(i=>i.System).All(i=>before.Items.Any(c=>DesktopSceneChecks.ItemPosition(i,c)));
            }
            else targets=PlanLayout(before, state).Placements;
            var changes=targets.Where(t=>before.Items.Any(i=>i.Id==t.Id&&(i.X!=t.X||i.Y!=t.Y))).ToArray();
            if(!DesktopSceneChecks.Same(before,p.Capture())) return SaveResult(state,Failure("桌面在准备期间发生变化，请重新整理。"));
            lock(gate) if(closing || sourceAlive?.Invoke()==false) return SaveResult(state,Failure("来源页面已关闭或程序正在退出，已取消尚未提交的桌面整理。"));
            if(changes.Length==0 && !before.AutoArrange && !(restore && state.Undo!.Scene.AutoArrange))
                return SaveResult(state,new(true,0,0,"桌面布局已核验，无需移动图标。"));
            if(!restore)
            {
                var replacement=state with{Undo=new(DateTimeOffset.UtcNow,before)};
                store.Write(replacement); // Durable undo before any Shell mutation, retaining old undo if replacement fails.
                state=replacement;
            }
            // Snapshot IO can take time: repeat source validation immediately before commit.
            if(!DesktopSceneChecks.Same(before,p.Capture())) return SaveResult(state,Failure("桌面在保存快照期间发生变化，未写入坐标。"));
            lock(gate) if(closing || sourceAlive?.Invoke()==false) return SaveResult(state,Failure("来源页面已关闭或程序正在退出，已取消尚未提交的桌面整理。"));
            if(before.AutoArrange)
            {
                p.SetAutoArrange(false,BeforeNativeCommit); var afterFlags=p.Capture();
                if(afterFlags.AutoArrange || !DesktopSceneChecks.Same(before with{AutoArrange=false},afterFlags))
                    return SaveResult(state,Failure("自动排列状态或桌面位置发生变化，已停止定位；可再次读取桌面。"));
                before=afterFlags;
            }
            string? error=null;
            try{if(changes.Length!=0)p.Position(changes,BeforeNativeCommit);}
            catch(DesktopCommitRejectedException e){return SaveResult(state,Failure($"未提交图标定位，已保留当前图标位置：{e.Message}"));}
            catch(Exception e){error=e.Message;}
            DesktopScene actual;
            try { actual=p.Capture(); DesktopSceneChecks.Validate(actual); }
            catch(Exception e){return SaveResult(state,new(false,0,0,$"定位请求已提交，实际坐标无法核验；保留恢复快照。{e.Message}"));}
            var verified=changes.Count(t=>actual.Items.Any(i=>i.Id==t.Id&&i.X==t.X&&i.Y==t.Y));
            var changed=changes.Count(t=>actual.Items.Any(i=>i.Id==t.Id&&before.Items.Any(b=>b.Id==i.Id&&(b.X!=i.X||b.Y!=i.Y))));
            observed=new(false,changed,verified,"桌面位置已读取并核验。");
            var completed=error is null && DesktopSceneChecks.Topology(before,actual)&&!actual.AutoArrange&&verified==changes.Length &&
                before.Items.Count==actual.Items.Count && before.Items.All(i=>actual.Items.Any(a=>DesktopSceneChecks.ItemIdentity(i,a))) &&
                before.Items.Where(i=>!changes.Any(t=>t.Id==i.Id)).All(i=>actual.Items.Any(a=>DesktopSceneChecks.ItemPosition(i,a)));
            if(completed && restore && state.Undo!.Scene.AutoArrange)
            {
                if(!restoreFlagSafe || !DesktopSceneChecks.Same(state.Undo.Scene with{AutoArrange=false},actual))
                    return SaveResult(state,observed with{Message="可恢复图标的位置已核验；新增、替换或受保护图标发生变化，无法安全恢复全局自动排列，已保持关闭。"});
                try{p.SetAutoArrange(true,BeforeNativeCommit);}
                catch(Exception e){return SaveResult(state,observed with{Message=$"图标恢复位置已核验；自动排列恢复失败：{e.Message}"});}
                DesktopScene final;
                try{final=p.Capture();}
                catch(Exception e){return SaveResult(state,observed with{Message=$"图标恢复位置已核验；自动排列最终状态无法核验：{e.Message}"});}
                if(!DesktopSceneChecks.Same(actual with{AutoArrange=true},final))
                    return SaveResult(state,new(false,changes.Length,verified,"已请求恢复自动排列，但最终坐标或状态未完整通过核验。"));
            }
            if(completed) return SaveResult(state,new(true,changes.Length,verified,restore?"桌面布局已恢复并核验。":"桌面整理完成，已核验图标位置。"));
            var rollback=Rollback(p,before,actual,changes,BeforeNativeCommit);
            return SaveResult(state,new(false,changed,verified,$"桌面定位未完整通过核验。{rollback}{(error is null?"":" "+error)}"));
        }
        catch(Exception e)
        {
            var failed=observed is null?Failure(e.Message):observed with{Completed=false,Message=$"已保留观测到的图标位置计数；后续收尾失败：{e.Message}"};
            if(state is not null) { try{return SaveResult(state,failed);}catch(Exception save){return failed with{Message=$"{e.Message}；结果保存失败：{save.Message}"};} }
            return failed;
        }
    }
    private static string Rollback(IDesktopPlatform p,DesktopScene before,DesktopScene actual,IReadOnlyList<DesktopPlacement> targets,Action beforeCommit)
    {
        if(!DesktopSceneChecks.Topology(before,actual)||actual.AutoArrange)return "视图变化，未自动回退。";
        var owned=targets.Where(t=>actual.Items.Any(i=>i.Id==t.Id&&i.X==t.X&&i.Y==t.Y && before.Items.Any(b=>DesktopSceneChecks.ItemIdentity(b,i))))
            .Select(t=>before.Items.Single(i=>i.Id==t.Id)).ToArray();
        // Destinations must be free of every icon that is not part of this rollback.
        var safe=owned.Where(b=>!actual.Items.Any(i=>i.Id!=b.Id&&!owned.Any(o=>o.Id==i.Id)&&DesktopSceneChecks.Near(before,b.X,b.Y,i.X,i.Y))).ToArray();
        // If one exclusion creates another collision, conservatively omit the entire rollback.
        if(safe.Length!=owned.Length)return "检测到新位置冲突，保留恢复快照。";
        if(safe.Length==0)return "保留恢复快照。";
        if(!DesktopSceneChecks.Same(actual,p.Capture()))return "图标再次变化，未自动回退。";
        try
        {
            p.Position(safe.Select(i=>new DesktopPlacement(i.Id,i.X,i.Y)).ToArray(),beforeCommit);
            var final=p.Capture(); var count=safe.Count(b=>final.Items.Any(i=>DesktopSceneChecks.ItemPosition(b,i)));
            return $"已核验回退 {count}/{safe.Length} 个图标，保留恢复快照。";
        }
        catch{return "回退未完整核验，保留恢复快照。";}
    }
    private static void ValidateTargets(DesktopScene scene,IReadOnlyList<DesktopPlacement> targets)
    {
        foreach(var target in targets)
        {
            if(!scene.Areas.Any(a=>DesktopSceneChecks.Contains(a,target.X,target.Y)))throw new InvalidOperationException("恢复坐标超出屏幕。");
            if(scene.Items.Any(i=>i.Id!=target.Id&&!targets.Any(t=>t.Id==i.Id)&&DesktopSceneChecks.Near(scene,target.X,target.Y,i.X,i.Y)) ||
                targets.Any(t=>t.Id!=target.Id&&DesktopSceneChecks.Near(scene,target.X,target.Y,t.X,t.Y)))
                throw new InvalidOperationException("恢复位置与现有图标冲突，未写入坐标。");
        }
    }
    private DesktopResult SaveResult(DesktopStoredState state,DesktopResult result)
    {
        if(result.Message.Length>3000)result=result with{Message=result.Message[..3000]};
        try{store.Write(state with{LastResult=result});return result;}
        catch(Exception e){return result with{Completed=false,Message=$"{result.Message}；结果保存失败，恢复快照仍保留：{e.Message}"};}
    }
    private static DesktopResult Failure(string message)=>new(false,0,0,message.Length>3000?message[..3000]:message);
    private static DesktopStatus Unavailable(string message)=>new(false,message,false,0,null,[],null);
    private static DesktopStatus Status(DesktopStoredState state,DesktopScene scene,string message)
    {
        DesktopSceneChecks.Validate(scene);
        var grouping = DesktopAdaptiveGrouping.Assign(scene.Items, state.CategoryCount, state.Overrides,state.SelectionMode=="automatic");
        var entries=scene.Items.Select(i=>
        {
            var match=DesktopClassifier.Describe(i);
            return new DesktopEntry(i.Id,i.Name,DesktopClassifier.Classify(i,state.Overrides),i.System,DesktopClassifier.Classify(i),!i.System&&state.Overrides.ContainsKey(i.Id),i.System?"":grouping.Assignments[i.Id],
                match.SoftwareId,match.PurposeId,match.PurposeName,match.IndustryId,match.RecognitionSource);
        }).ToArray();
        var catalog=DesktopSoftwareCatalog.Current;
        return new(true,message,scene.AutoArrange,state.Revision,state.Undo?.Time.ToString("O"),entries,state.LastResult,CategoryCount:state.CategoryCount,Groups:grouping.Groups,
            SelectionMode:state.SelectionMode,AllowCrossScreen:state.AllowCrossScreen,CatalogVersion:catalog.Version,CatalogProductCount:catalog.ProductCount,CatalogBytes:catalog.Bytes);
    }
}
