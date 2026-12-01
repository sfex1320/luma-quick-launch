using System.IO;
using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopOrganizerTests
{
    private static string DirectoryForTest() => Path.Combine(Path.GetTempPath(), "LumaDesktopTests", Guid.NewGuid().ToString("N"));
    private static DesktopScene Scene(bool auto = false) => new("desktop:1", 80, 90, 0, 0,
        [new("main", 0, 0, 800, 900)], [new("a", "A.txt", "document", null, 400, 450), new("b", "B.txt", "document", null, 480, 450)], auto);

    [Fact] public async Task SnapshotIsDurableBeforeFirstDesktopWriteAndCanRestoreAfterRestart()
    {
        var dir = DirectoryForTest(); var platform = new Fake(Scene());
        platform.BeforeWrite = () => Assert.True(File.Exists(Path.Combine(dir, "desktop-organizer.json")));
        using (var service = new DesktopOrganizerService(dir, () => platform))
        {
            var result = await service.OrganizeAsync(false);
            Assert.True(result.Completed, result.Message); Assert.Equal(2, result.VerifiedCount);
        }
        using var restarted = new DesktopOrganizerService(dir, () => platform);
        Assert.NotNull((await restarted.GetStatusAsync()).RestoreTime);
        Assert.True((await restarted.RestoreAsync()).Completed);
        Assert.Equal(400, platform.Scene.Items[0].X); Assert.Equal(450, platform.Scene.Items[0].Y);
    }
    [Fact] public async Task PreviewUsesCurrentPlanWithoutPositioningItemsOrReplacingUndo()
    {
        var platform = new Fake(Scene());
        using var service = new DesktopOrganizerService(DirectoryForTest(), () => platform);
        var preview = await service.GetStatusAsync(includePreview: true);
        Assert.True(preview.Available);
        Assert.NotEmpty(preview.PlannedMoves!);
        Assert.Equal(0, platform.Writes);
        Assert.Null(preview.RestoreTime);
        var result = await service.OrganizeAsync(false);
        Assert.True(result.Completed);
        Assert.Equal(preview.PlannedMoves!.Count, result.ChangedCount);
        Assert.Empty((await service.GetStatusAsync(includePreview: true)).PlannedMoves!);
    }

    [Fact] public async Task AutoArrangeRequiresExplicitConsentAndReadback()
    {
        var p = new Fake(Scene(true)); using var s = new DesktopOrganizerService(DirectoryForTest(), () => p);
        Assert.False((await s.OrganizeAsync(false)).Completed); Assert.Equal(0, p.Writes);
        p.IgnoreFlags = true;
        Assert.False((await s.OrganizeAsync(true)).Completed); Assert.Equal(0, p.Writes);
    }
    [Fact] public async Task InsufficientSpaceDoesNotWrite()
    {
        var p = new Fake(Scene() with { Areas = [new("main", 0, 0, 10, 10)], Items = [new("a", "a", "app", null, 0, 0)] });
        using var s = new DesktopOrganizerService(DirectoryForTest(), () => p);
        Assert.False((await s.OrganizeAsync(false)).Completed); Assert.Equal(0, p.Writes);
    }
    [Fact] public async Task SourceChangeDuringPreflightDoesNotWrite()
    {
        var p = new Fake(Scene()); p.OnCapture = n => { if(n == 2) p.Scene = p.Scene with { Identity = "restarted" }; };
        using var s = new DesktopOrganizerService(DirectoryForTest(), () => p);
        Assert.False((await s.OrganizeAsync(false)).Completed); Assert.Equal(0, p.Writes);
    }
    [Fact] public async Task VerificationMismatchIsNotSuccessAndUndoRemains()
    {
        var p = new Fake(Scene()) { IgnorePositions = true }; using var s = new DesktopOrganizerService(DirectoryForTest(), () => p);
        var r = await s.OrganizeAsync(false); Assert.False(r.Completed); Assert.Equal(0, r.VerifiedCount);
        var status = await s.GetStatusAsync(); Assert.NotNull(status.RestoreTime); Assert.False(status.LastResult!.Completed);
    }
    [Fact] public async Task PartialWriteRollsBackOnlyPositionsStillOwnedByOperation()
    {
        var p = new Fake(Scene()); p.Partial = true;
        using var s = new DesktopOrganizerService(DirectoryForTest(), () => p);
        Assert.False((await s.OrganizeAsync(false)).Completed);
        Assert.Equal(400, p.Scene.Items[0].X); Assert.Equal(640, p.Scene.Items[1].X);
    }
    [Fact] public async Task RestoreSkipsDeletedItemsAndRejectsNewCollision()
    {
        var p = new Fake(Scene()); using var s = new DesktopOrganizerService(DirectoryForTest(), () => p);
        Assert.True((await s.OrganizeAsync(false)).Completed);
        p.Scene = p.Scene with { Items = [p.Scene.Items[0], new("new", "new", "document", null, 400, 450)] };
        var before = p.Writes; Assert.False((await s.RestoreAsync()).Completed); Assert.Equal(before, p.Writes);
        p.Scene = p.Scene with { Items = [p.Scene.Items[0]] };
        Assert.True((await s.RestoreAsync()).Completed); Assert.Equal(400, p.Scene.Items[0].X);
    }
    [Fact] public async Task CorruptStoreIsPreservedAndPreventsWrites()
    {
        var dir=DirectoryForTest(); Directory.CreateDirectory(dir); var path=Path.Combine(dir,"desktop-organizer.json"); File.WriteAllText(path,"{corrupt");
        var p=new Fake(Scene()); using var s=new DesktopOrganizerService(dir,()=>p);
        Assert.False((await s.GetStatusAsync()).Available); Assert.False((await s.OrganizeAsync(false)).Completed);
        Assert.Equal("{corrupt",File.ReadAllText(path)); Assert.Equal(0,p.Writes);
    }
    [Fact] public async Task CategorySaveRejectsStaleRevisionUnknownIdsAndSystemItems()
    {
        var p=new Fake(Scene()); using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        var saved=await s.SaveCategoriesAsync(0,[new("a","design")]); Assert.Equal(1,saved.Revision);
        var stale=await s.SaveCategoriesAsync(0,[new("a","coding")]); Assert.Equal(1,stale.Revision);
        Assert.True(saved.SaveAccepted); Assert.False(stale.SaveAccepted);
        Assert.Equal("design",stale.Entries.Single(i=>i.Id=="a").Category);
        var bad=await s.SaveCategoriesAsync(1,[new("missing","apps")]); Assert.Equal(1,bad.Revision);
    }
    [Fact] public async Task BusyIsRejectedAndShutdownDrainsAcceptedStaOperation()
    {
        using var entered=new ManualResetEventSlim(); using var release=new ManualResetEventSlim();
        var p=new Fake(Scene()); p.BeforeWrite=()=>{Assert.Equal(ApartmentState.STA,Thread.CurrentThread.GetApartmentState());entered.Set();Assert.True(release.Wait(5000));};
        using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        var first=s.OrganizeAsync(false); Assert.True(entered.Wait(5000));
        Assert.False((await s.OrganizeAsync(false)).Completed);
        var drain=s.ShutdownAsync(); Assert.False(drain.IsCompleted);
        Assert.False((await s.OrganizeAsync(false)).Completed); release.Set();
        Assert.True((await first).Completed); await drain;
        Assert.False((await s.GetStatusAsync()).Available);
    }
    [Fact] public async Task RestoreAlsoRestoresConfirmedAutoArrangeFlag()
    {
        var p=new Fake(Scene(true));using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.True((await s.OrganizeAsync(true)).Completed);Assert.False(p.Scene.AutoArrange);
        Assert.True((await s.RestoreAsync()).Completed);Assert.True(p.Scene.AutoArrange);
    }
    [Fact] public async Task ShutdownBeforeCommitCancelsWithoutWriting()
    {
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var p=new Fake(Scene());p.OnCapture=n=>{if(n==2){entered.Set();Assert.True(release.Wait(5000));}};
        using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);var work=s.OrganizeAsync(false);
        Assert.True(entered.Wait(5000));var drain=s.ShutdownAsync();release.Set();
        Assert.False((await work).Completed);await drain;Assert.Equal(0,p.Writes);
    }
    [Fact] public async Task RepeatedNoOpOrganizeKeepsLastUsefulUndo()
    {
        var p=new Fake(Scene());using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.True((await s.OrganizeAsync(false)).Completed);var time=(await s.GetStatusAsync()).RestoreTime;
        Assert.True((await s.OrganizeAsync(false)).Completed);Assert.Equal(time,(await s.GetStatusAsync()).RestoreTime);
        Assert.True((await s.RestoreAsync()).Completed);Assert.Equal(400,p.Scene.Items[0].X);
    }
    [Fact] public async Task VerificationReadFailureRetainsAttemptCountsAndReportsIncomplete()
    {
        var p=new Fake(Scene());p.OnCapture=_=>{if(p.Writes>0)throw new IOException("lost view");};
        using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        var r=await s.OrganizeAsync(false);Assert.False(r.Completed);Assert.Contains("核验",r.Message);
    }
    [Fact] public async Task SystemCategorySaveDoesNotAdvanceRevision()
    {
        var p=new Fake(Scene() with{Items=[new("system","Recycle Bin","unknown",null,0,0,true)]});
        using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        var r=await s.SaveCategoriesAsync(0,[new("system","apps")]);Assert.Equal(0,r.Revision);Assert.Equal("system",Assert.Single(r.Entries).Category);
    }
    [Fact] public async Task RevertingCategoryDropsOverrideAndKeepsAutomaticDetection()
    {
        var p=new Fake(Scene());using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        var changed=await s.SaveCategoriesAsync(0,[new("a","design")]);Assert.True(changed.SaveAccepted);
        Assert.Equal("documents",changed.Entries[0].DetectedCategory);Assert.True(changed.Entries[0].Overridden);
        var reverted=await s.SaveCategoriesAsync(1,[new("a","documents")]);Assert.True(reverted.SaveAccepted);Assert.False(reverted.Entries[0].Overridden);
    }
    [Fact] public async Task FailedSnapshotWriteKeepsPreviousUndoAndDoesNotPosition()
    {
        var dir=DirectoryForTest();var p=new Fake(Scene());using var s=new DesktopOrganizerService(dir,()=>p);
        Assert.True((await s.OrganizeAsync(false)).Completed);var path=Path.Combine(dir,"desktop-organizer.json");var bytes=File.ReadAllBytes(path);
        p.Scene=Scene() with{Items=[new("a","A.txt","document",null,560,630),new("b","B.txt","document",null,640,630)]};var writes=p.Writes;
        using(var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            Assert.False((await s.OrganizeAsync(false)).Completed);
        Assert.Equal(writes,p.Writes);Assert.Equal(bytes,File.ReadAllBytes(path));
    }
    [Fact] public async Task RestoreRejectsTopologyChangeAndUserAutoArrangeChange()
    {
        var p=new Fake(Scene());using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.True((await s.OrganizeAsync(false)).Completed);var writes=p.Writes;
        p.Scene=p.Scene with{SpacingX=81};Assert.False((await s.RestoreAsync()).Completed);Assert.Equal(writes,p.Writes);
        p.Scene=p.Scene with{SpacingX=80,AutoArrange=true};Assert.False((await s.RestoreAsync()).Completed);Assert.True(p.Scene.AutoArrange);Assert.Equal(writes,p.Writes);
    }
    [Fact] public async Task SamePathReplacementIsNotRestoredAndItsPositionIsPreserved()
    {
        var p=new Fake(Scene());using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.True((await s.OrganizeAsync(false)).Completed);
        p.Scene=p.Scene with{Items=[p.Scene.Items[0] with{Id="a-replaced",X=720,Y=720},p.Scene.Items[1]]};
        Assert.True((await s.RestoreAsync()).Completed);Assert.Equal(720,p.Scene.Items[0].X);Assert.Equal(480,p.Scene.Items[1].X);
    }
    [Fact] public async Task CategorySaveNeverMovesIconsAndSurvivesServiceRestart()
    {
        var dir=DirectoryForTest();var p=new Fake(Scene());using(var s=new DesktopOrganizerService(dir,()=>p))Assert.True((await s.SaveCategoriesAsync(0,[new("a","coding")])).SaveAccepted);
        using var restarted=new DesktopOrganizerService(dir,()=>p);Assert.Equal("coding",(await restarted.GetStatusAsync()).Entries[0].Category);Assert.Equal(0,p.Writes);
    }
    [Fact] public void ObservationRejectsAnEarlyItemMovedWhileLaterItemsAreRead()
    {
        var live=Scene();int reads=0;
        DesktopScene ReadItems()
        {
            var items=new List<DesktopItem>();
            foreach(var item in live.Items.ToArray())
            {
                items.Add(item);
                if(reads==0&&item.Id=="b")live=live with{Items=[live.Items[0] with{X=640},live.Items[1]]};
            }
            reads++;return live with{Items=items};
        }
        Assert.Throws<InvalidOperationException>(()=>DesktopObservationGuard.ReadStable(ReadItems));
        Assert.Equal(640,live.Items[0].X);
    }
    [Fact] public void ObservationRejectsCompletedInputDuringFinalPassEvenWhenStaleSamplesMatch()
    {
        uint input=10;int reads=0;
        Assert.Throws<InvalidOperationException>(()=>DesktopObservationGuard.ReadStable(()=>{if(++reads==2)input++;return Scene();},()=>input));
    }
    [Fact] public void ObservationRejectsFlagsAndTopologyChangedDuringRead()
    {
        int n=0;Assert.Throws<InvalidOperationException>(()=>DesktopObservationGuard.ReadStable(()=>++n==1?Scene():Scene(true)));
        n=0;Assert.Throws<InvalidOperationException>(()=>DesktopObservationGuard.ReadStable(()=>++n==1?Scene():Scene() with{Areas=[new("main",0,0,900,900)]}));
    }
    [Fact] public void ObservationAcceptsTwoMatchingMetadataFreeReads()
    {
        int n=0;var scene=DesktopObservationGuard.ReadStable(()=>{n++;return Scene();});Assert.Equal(2,n);Assert.Equal(400,scene.Items[0].X);
    }
    [Theory]
    [InlineData("new")]
    [InlineData("replacement")]
    [InlineData("protected")]
    public async Task RestoreNeverEnablesGlobalAutoArrangeOverProtectedChanges(string change)
    {
        var initial=Scene(true) with{Items=[..Scene().Items,new("system","Recycle Bin","unknown",null,0,0,true)]};
        var p=new Fake(initial);using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.True((await s.OrganizeAsync(true)).Completed);
        var protectedItem=new DesktopItem("new","New.txt","document",null,720,720);
        if(change=="new")p.Scene=p.Scene with{Items=[..p.Scene.Items,protectedItem]};
        if(change=="replacement")p.Scene=p.Scene with{Items=p.Scene.Items.Select(i=>i.Id=="a"?protectedItem:i).ToArray()};
        if(change=="protected")p.Scene=p.Scene with{Items=p.Scene.Items.Select(i=>i.System?i with{X=720,Y=720}:i).ToArray()};
        var before=p.Scene;int enableCalls=0;
        p.OnSetFlags=enabled=>{if(enabled){enableCalls++;p.Scene=p.Scene with{Items=p.Scene.Items.Select(i=>i.Id=="new"||i.System?i with{X=0,Y=90}:i).ToArray()};}};
        var result=await s.RestoreAsync();Assert.False(result.Completed);Assert.Equal(0,enableCalls);Assert.False(p.Scene.AutoArrange);
        foreach(var item in before.Items.Where(i=>i.Id=="new"||i.System))Assert.Contains(item,p.Scene.Items);
        Assert.Contains("自动排列",result.Message);Assert.True(result.VerifiedCount>0);
    }
    [Fact] public async Task FinalPersistenceFailureRetainsVerifiedMutationCounts()
    {
        var dir=DirectoryForTest();var p=new Fake(Scene());using var s=new DesktopOrganizerService(dir,()=>p);
        FileStream? held=null;p.BeforeWrite=()=>held=new FileStream(Path.Combine(dir,"desktop-organizer.json"),FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            var result=await s.OrganizeAsync(false);Assert.False(result.Completed);Assert.Equal(2,result.ChangedCount);Assert.Equal(2,result.VerifiedCount);Assert.Contains("保存",result.Message);
        }
        finally{held?.Dispose();}
    }
    [Fact] public async Task RestoreFlagFailureRetainsVerifiedPositionCounts()
    {
        var p=new Fake(Scene(true));using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.True((await s.OrganizeAsync(true)).Completed);p.OnSetFlags=enabled=>{if(enabled)throw new IOException("flag unavailable");};
        var result=await s.RestoreAsync();Assert.False(result.Completed);Assert.Equal(2,result.ChangedCount);Assert.Equal(2,result.VerifiedCount);Assert.Contains("自动排列",result.Message);
    }
    [Fact] public async Task ConfirmedPrecommitRejectionNeverRollsBackAUserMoveToThePlannedCell()
    {
        var p=new Fake(Scene());int calls=0;
        p.BeforeWrite=()=>
        {
            if(++calls!=1)return;
            p.Scene=p.Scene with{Items=[p.Scene.Items[0] with{X=0,Y=0},p.Scene.Items[1]]};
            throw new DesktopCommitRejectedException("user changed during final observation");
        };
        using var s=new DesktopOrganizerService(DirectoryForTest(),()=>p);
        Assert.False((await s.OrganizeAsync(false)).Completed);Assert.Equal(0,p.Scene.Items[0].X);Assert.Equal(1,calls);Assert.Equal(0,p.Writes);
    }
    private sealed class Fake(DesktopScene scene):IDesktopPlatform
    {
        public DesktopScene Scene=scene; public int Writes; public int Captures; public bool IgnorePositions,IgnoreFlags,Partial;
        public Action? BeforeWrite; public Action<int>? OnCapture; public Action<bool>? OnSetFlags;
        public DesktopScene Capture(){OnCapture?.Invoke(++Captures); return Scene;}
        public void Position(IReadOnlyList<DesktopPlacement> placements)
        {
            BeforeWrite?.Invoke(); Writes++; if(IgnorePositions)return;
            if(Partial && Writes==1)
            {
                var first=placements[0]; Scene=Scene with { Items=Scene.Items.Select(i=>i.Id==first.Id?i with{X=first.X,Y=first.Y}:i with{X=640}).ToArray()};
                throw new IOException("partial");
            }
            Scene=Scene with {Items=Scene.Items.Select(i=>placements.FirstOrDefault(p=>p.Id==i.Id) is {} p?i with{X=p.X,Y=p.Y}:i).ToArray()};
        }
        public void SetAutoArrange(bool enabled){OnSetFlags?.Invoke(enabled);if(!IgnoreFlags)Scene=Scene with{AutoArrange=enabled};}
        public void Dispose(){}
    }
}
