using System.IO;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;
public class AdobeActionAdapterTests : IDisposable
{
    private readonly string _dir=Path.Combine(Path.GetTempPath(),"luma-adobe-tests",Guid.NewGuid().ToString("N"));
    private sealed class Platform : IAdobeActionPlatform
    {
        public int Imports; public int Captures;public bool NoDocument;public bool Busy;public bool Drift;public int FailAt=int.MaxValue;public Action? AfterImport;
        public AdobeDocument Capture(string a,string e){Captures++;return NoDocument?throw new InvalidOperationException("没有文档"):new(a,"instance","doc");}
        public bool IsCurrent(AdobeDocument d)=>!Drift;
        public bool IsReady(string a,string e)=>!Busy;
        public AdobeDocument Open(string a,string e,string f)=>new(a,"instance","opened");
        public string Import(AdobeDocument d,string m,string f){if(Imports==FailAt)throw new InvalidOperationException("失败");Imports++;AfterImport?.Invoke();return Imports.ToString();}
        public void Dispose(){}
    }
    private FrozenActionFile[] Files(){Directory.CreateDirectory(_dir);return Enumerable.Range(0,3).Select(i=>{var path=Path.Combine(_dir,i+".png");File.WriteAllText(path,"fixture");var f=new FileInfo(path);return new FrozenActionFile(path,f.Length,f.LastWriteTimeUtc);}).ToArray();}
    [Fact] public void NativeCaptureRetentionMatchesTheScriptRegistryFifoAfterTheCap()
    {
        using var platform=new WindowsAdobeActionPlatform();
        for(int i=1;i<=130;i++)platform.RetainDocument(i.ToString(),new object(),new object(),"inert.exe","instance");
        Assert.False(platform.HasCapturedDocument("1"));Assert.False(platform.HasCapturedDocument("2"));
        for(int i=3;i<=130;i++)Assert.True(platform.HasCapturedDocument(i.ToString()),"Missing capture "+i);
    }
    [Theory] [InlineData("missing")] [InlineData("busy")] [InlineData("drift")]
    public async Task NoDocumentBusyAndDocumentDriftDoNotImport(string fault)
    {
        var p=new Platform{NoDocument=fault=="missing",Busy=fault=="busy",Drift=fault=="drift"};using var adapter=new AdobeActionAdapter(()=>p);
        var result=await adapter.ExecuteAsync("Photoshop","saved.exe","psLayers",Files(),null,()=>true,default);Assert.False(result.Success);Assert.Equal(0,p.Imports);
    }
    [Fact] public async Task PartialFailureKeepsPerFileResultsAndNeverRetries()
    {
        var p=new Platform{FailAt=1};using var adapter=new AdobeActionAdapter(()=>p);
        var result=await adapter.ExecuteAsync("Illustrator","saved.exe","aiLinked",Files(),null,()=>true,default);Assert.False(result.Success);Assert.Equal(1,p.Imports);Assert.Equal(2,result.Files.Count);Assert.True(result.Files[0].Verified);Assert.False(result.Files[1].Success);
    }
    [Fact] public async Task CancelDuringExternalCallRetainsCompletedFileAndStopsRemaining()
    {
        using var stop=new CancellationTokenSource();var p=new Platform{AfterImport=()=>stop.Cancel()};using var adapter=new AdobeActionAdapter(()=>p);
        var result=await adapter.ExecuteAsync("Photoshop","saved.exe","psSmartObject",Files(),null,()=>true,stop.Token);Assert.False(result.Success);Assert.Equal(1,p.Imports);Assert.Single(result.Files);Assert.True(result.Files[0].Verified);
    }
    [Fact] public async Task CurrentDocumentCapturedOnceAndDriftAfterOneFileStopsBatch()
    {
        var p=new Platform();p.AfterImport=()=>p.Drift=true;using var adapter=new AdobeActionAdapter(()=>p);
        var result=await adapter.ExecuteAsync("Photoshop","saved.exe","psLayers",Files(),null,()=>true,default);Assert.False(result.Success);Assert.Equal(1,p.Captures);Assert.Equal(1,p.Imports);Assert.True(result.Files[0].Verified);
    }
    [Fact] public async Task UpstreamDocumentIsPreservedAndNeverRecaptured()
    {
        var p=new Platform();using var adapter=new AdobeActionAdapter(()=>p);var target=new AdobeDocument("Illustrator","instance","from-open");
        var result=await adapter.ExecuteAsync("Illustrator","saved.exe","aiEmbedded",Files(),target,()=>true,default);Assert.True(result.Success);Assert.Equal(target,result.Document);Assert.Equal(0,p.Captures);Assert.Equal(3,p.Imports);
    }
    public void Dispose(){if(Directory.Exists(_dir))Directory.Delete(_dir,true);}
}
