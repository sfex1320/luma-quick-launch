using System.IO;
using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopCommitBoundaryTests
{
    private static DesktopScene Scene(bool auto)=>new("desktop",80,90,0,0,[new("main",0,0,800,900)],
        [new("a","a.txt","document",null,400,450),new("b","b.txt","document",null,480,450)],auto);
    private static string Data()=>Path.Combine(Path.GetTempPath(),"LumaCommitBoundary",Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false,false)] [InlineData(false,true)] [InlineData(true,false)] [InlineData(true,true)]
    public async Task RevocationDuringActualObservationPipelineAdmitsNoNativeMutation(bool flagFirst,bool shutdown)
    {
        bool alive=true;var platform=new BoundaryPlatform(Scene(flagFirst));
        using var service=new DesktopOrganizerService(Data(),()=>platform);Task? drain=null;
        platform.DuringPreparation=()=>{if(shutdown)drain=service.ShutdownAsync();else alive=false;};
        var result=await service.OrganizeAsync(flagFirst,()=>alive);
        Assert.False(result.Completed);Assert.Equal(0,platform.NativeWrites);Assert.Equal(0,platform.NativeFlags);
        Assert.Equal(flagFirst,platform.Scene.AutoArrange);Assert.Equal(400,platform.Scene.Items[0].X);
        Assert.Equal(450,platform.Scene.Items[0].Y);Assert.Equal(2,platform.PreparationReads);
        if(drain is not null)await drain;
    }

    [Theory]
    [InlineData(false,false)] [InlineData(false,true)] [InlineData(true,false)] [InlineData(true,true)]
    public async Task FirstNativeMutationLatchesCommitThroughLaterSourceLossAndShutdown(bool flagFirst,bool shutdown)
    {
        bool alive=true;var platform=new BoundaryPlatform(Scene(flagFirst));
        using var service=new DesktopOrganizerService(Data(),()=>platform);Task? drain=null;
        platform.AfterFirstNativeWrite=()=>{if(shutdown){drain=service.ShutdownAsync();Assert.False(drain.IsCompleted);}else alive=false;};
        var result=await service.OrganizeAsync(flagFirst,()=>alive);
        Assert.True(result.Completed,result.Message);Assert.Equal(2,result.VerifiedCount);
        Assert.Equal(1,platform.NativeWrites);Assert.Equal(flagFirst?1:0,platform.NativeFlags);
        Assert.False(platform.Scene.AutoArrange);Assert.True(platform.Disposed);
        if(drain is not null)await drain;
    }

    [Fact] public void NativeSubmissionSeamWrapsAuthorizationFailureAsDefinitelyUnsubmitted()
    {
        int reads=0,writes=0;
        Assert.Throws<DesktopCommitRejectedException>(()=>DesktopObservationGuard.Submit(
            ()=>DesktopObservationGuard.ReadStable(()=>{reads++;return Scene(false);}),
            ()=>throw new InvalidOperationException("lease revoked"),_=>writes++));
        Assert.Equal(2,reads);Assert.Equal(0,writes);
    }

    // Same metadata-free observation and prepare/authorize/submit helper used by WindowsDesktopPlatform.
    // Only native reads and writes are substituted; revocation occurs within the two-pass preparation.
    private sealed class BoundaryPlatform(DesktopScene scene):IDesktopPlatform
    {
        public DesktopScene Scene=scene;public int NativeWrites,NativeFlags,PreparationReads;public bool Disposed;
        public Action? DuringPreparation,AfterFirstNativeWrite;
        public DesktopScene Capture()=>Scene;
        private DesktopScene Prepare()=>DesktopObservationGuard.ReadStable(()=>
        {
            PreparationReads++;if(PreparationReads==1)DuringPreparation?.Invoke();return Scene;
        });
        private void Submitted(){if(NativeWrites+NativeFlags==1)AfterFirstNativeWrite?.Invoke();}
        public void Position(IReadOnlyList<DesktopPlacement> placements)=>Position(placements,()=>{});
        public void Position(IReadOnlyList<DesktopPlacement> placements,Action beforeCommit)=>DesktopObservationGuard.Submit(Prepare,beforeCommit,_=>
        {
            NativeWrites++;Scene=Scene with{Items=Scene.Items.Select(i=>placements.SingleOrDefault(p=>p.Id==i.Id) is {} p?i with{X=p.X,Y=p.Y}:i).ToArray()};Submitted();
        });
        public void SetAutoArrange(bool enabled)=>SetAutoArrange(enabled,()=>{});
        public void SetAutoArrange(bool enabled,Action beforeCommit)=>DesktopObservationGuard.Submit(Prepare,beforeCommit,_=>
        {NativeFlags++;Scene=Scene with{AutoArrange=enabled};Submitted();});
        public void Dispose()=>Disposed=true;
    }
}
