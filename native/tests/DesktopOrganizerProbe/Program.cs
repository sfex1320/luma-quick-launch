using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Luma.Host.Desktop;

internal static class Program
{
    private static readonly JsonSerializerOptions Json = new(){WriteIndented=true};
    [STAThread] static int Main(string[] args)
    {
        var mode=args.FirstOrDefault()??"inspect";
        try
        {
            if(mode is "owned" or "owned-cross") return Owned(args.Length>1?Path.GetFullPath(args[1]):throw new ArgumentException("owned requires evidence directory"),mode=="owned-cross");
            if(mode is not ("inspect" or "analyze"))throw new ArgumentException("Supported modes: inspect, analyze, owned");
            using var platform=new WindowsDesktopPlatform(); var scene=platform.Capture();
            object plan;try{plan=DesktopLayoutPlanner.Plan(scene,categoryCount:6);}catch(Exception e){plan=new{unsupported=e.Message};}
            var adaptive = new[] { 1, 6, 12 }.Select(count =>
            {
                var grouping = DesktopAdaptiveGrouping.Assign(scene.Items, count);
                object layout;
                try { var candidate = DesktopLayoutPlanner.Plan(scene, categoryCount: count); layout = new { placements = candidate.Placements.Count, regions = candidate.Regions }; }
                catch(Exception e) { layout = new { unsupported = e.Message }; }
                return new { categoryCount = count, grouping.Groups, grouping.Assignments, layout };
            }).ToArray();
            var industry=new[]{false,true}.Select(cross=>
            {
                var grouping=DesktopAdaptiveGrouping.Assign(scene.Items,automatic:true);
                object layout;
                try {var p=DesktopLayoutPlanner.Plan(scene,categoryCount:6,allowCrossScreen:cross,automatic:true);layout=new{placements=p.Placements,regions=p.Regions};}
                catch(Exception e){layout=new{unsupported=e.Message};}
                return new{allowCrossScreen=cross,grouping.Groups,layout};
            }).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new{mode,readOnly=true,scene,plan,adaptive,industry,
                catalog=new{DesktopSoftwareCatalog.Current.Version,DesktopSoftwareCatalog.Current.ProductCount,DesktopSoftwareCatalog.Current.Bytes,populationCoverageVerified=false},
                classificationCounts=scene.Items.GroupBy(i=>DesktopClassifier.Classify(i)).Select(g=>new{category=g.Key,count=g.Count()}),
                observationMilliseconds=platform.LastObservationMilliseconds,entries=scene.Items.Select(i=>new{i.Id,i.Name,category=DesktopClassifier.Classify(i),classification=DesktopClassifier.Describe(i)})},Json));return 0;
        }
        catch(Exception e){Console.WriteLine(JsonSerializer.Serialize(new{mode,unsupported=e.Message,exception=e.ToString()},Json));return 2;}
    }
    private static int Owned(string evidence,bool allowCrossScreen=false)
    {
        Directory.CreateDirectory(evidence);
        using var platform=new WindowsDesktopPlatform();var before=platform.Capture();
        if(before.AutoArrange){Console.WriteLine(JsonSerializer.Serialize(new{mode="owned",skipped="Auto arrange is enabled; not changed."},Json));return 2;}
        var desktop=Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        RejectReparse(desktop);var nonce=Guid.NewGuid().ToString("N");
        var originals=Hashes(before);var fixtures=new List<Fixture>();DesktopScene? created=null,organized=null,restored=null,after=null;
        DesktopResult? result=null,undo=null; string? error=null,cleanupError=null;
        DesktopScene? plannedScene=null;DesktopPlan? expectedPlan=null;OwnedVerification? fixtureVerification=null;
        var observations=new List<double>();
        try
        {
            foreach(var suffix in new[]{"Design","Coding"})
            {
                var path=Path.Combine(desktop,$"Luma-R48-{nonce}-{suffix}.txt");var contents=Encoding.UTF8.GetBytes($"Luma desktop owned probe {nonce} {suffix}\r\n");
                using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){file.Write(contents);file.Flush(true);}
                fixtures.Add(new(path,Convert.ToHexString(SHA256.HashData(contents)),File.GetCreationTimeUtc(path)));
            }
            for(int attempt=0;attempt<30;attempt++)
            {
                created=ReadStable(platform); AssertOriginalPositions(before,created);
                if(fixtures.All(f=>created.Items.Any(i=>PathPart(i.Id)==f.Path)))break;
                Thread.Sleep(100);
            }
            if(created is null||!fixtures.All(f=>created.Items.Any(i=>PathPart(i.Id)==f.Path)))throw new InvalidOperationException("Fresh fixtures did not appear within the bounded observation window.");
            foreach(var fixture in fixtures)fixture.Id=created.Items.Single(i=>PathPart(i.Id)==fixture.Path).Id;
            using(var service=new DesktopOrganizerService(Path.Combine(evidence,"isolated-store-"+nonce),()=>new OwnedPlatform(before,fixtures,observations)))
            {
                var status=service.GetStatusAsync().GetAwaiter().GetResult();if(!status.Available)throw new InvalidOperationException(status.Message);
                // Save only the probe's independent temporary store. Original icons are protected by OwnedPlatform.
                var saved=service.SaveOptionsAsync(status.Revision,2,"fixed",allowCrossScreen).GetAwaiter().GetResult();
                if(!saved.SaveAccepted)throw new InvalidOperationException(saved.Message);
                if(saved.CategoryCount!=2||saved.Groups.Count!=2||saved.Groups.Any(g=>g.Count!=1))throw new InvalidOperationException("Adaptive owned two-fixture grouping was not verified.");
                using(var preview=new OwnedPlatform(before,fixtures))
                {
                    plannedScene=preview.Capture();expectedPlan=DesktopLayoutPlanner.Plan(plannedScene,categoryCount:saved.CategoryCount,allowCrossScreen:allowCrossScreen);
                    if(!allowCrossScreen && expectedPlan.Placements.Any(p=>!plannedScene.Areas.Any(a=>p.X>=a.Left&&p.X<a.Right&&p.Y>=a.Top&&p.Y<a.Bottom&&plannedScene.Items.Any(i=>i.Id==p.Id&&i.X>=a.Left&&i.X<a.Right&&i.Y>=a.Top&&i.Y<a.Bottom))))
                        throw new InvalidOperationException("No-cross fixture plan left its original screen.");
                }
                result=service.OrganizeAsync(false).GetAwaiter().GetResult();organized=platform.Capture();AssertOriginalPositions(before,organized);AssertHashes(originals);
                fixtureVerification=VerifyOwnedOrganize(plannedScene,expectedPlan,organized,result,fixtures.Select(f=>f.Id!).ToArray());
                undo=service.RestoreAsync().GetAwaiter().GetResult();restored=platform.Capture();AssertOriginalPositions(before,restored);AssertHashes(originals);
                if(!undo.Completed)throw new InvalidOperationException("Owned restore was not verified: "+undo.Message);
                foreach(var fixture in fixtures)
                {
                    var original=created.Items.Single(i=>i.Id==fixture.Id);var final=restored.Items.Single(i=>i.Id==fixture.Id);
                    if(original.X!=final.X||original.Y!=final.Y)throw new InvalidOperationException("Fixture restore coordinates differ.");
                }
                service.ShutdownAsync().GetAwaiter().GetResult();
            }
        }
        catch(Exception e){error=e.ToString();}
        finally
        {
            try
            {
                // Only our exact fresh identities; a modified/replaced fixture is preserved for review.
                var current=ReadStable(platform);AssertOriginalPositions(before,current);AssertHashes(originals);
                if(created is not null)
                {
                    var positions=new List<DesktopPlacement>();
                    foreach(var fixture in fixtures.Where(f=>f.Id is not null))
                    {
                        fixture.Validate();var old=created.Items.Single(i=>i.Id==fixture.Id);var now=current.Items.Single(i=>i.Id==fixture.Id);
                        if(old.X==now.X&&old.Y==now.Y)continue;
                        if(current.Items.Any(i=>i.Id!=now.Id&&Math.Abs((long)i.X-old.X)<current.SpacingX&&Math.Abs((long)i.Y-old.Y)<current.SpacingY))
                            throw new InvalidOperationException("Fixture cleanup destination occupied; position preserved.");
                        positions.Add(new(now.Id,old.X,old.Y));
                    }
                    if(positions.Count>0){using var owned=new OwnedPlatform(before,fixtures);owned.Capture();owned.Position(positions);var check=owned.Capture();if(positions.Any(p=>!check.Items.Any(i=>i.Id==p.Id&&i.X==p.X&&i.Y==p.Y)))throw new InvalidOperationException("Fixture cleanup restore not verified.");}
                }
                foreach(var fixture in fixtures)
                {
                    fixture.Validate();
                    if(fixture.Id is not null&&!current.Items.Any(i=>i.Id==fixture.Id))throw new InvalidOperationException("Fixture identity changed; file retained.");
                    File.Delete(fixture.Path);
                }
                for(int attempt=0;attempt<30;attempt++){after=ReadStable(platform);if(!after.Items.Any(i=>fixtures.Any(f=>PathPart(i.Id)==f.Path)))break;Thread.Sleep(100);}
                AssertOriginalPositions(before,after!);AssertHashes(originals);
                if(after!.Items.Any(i=>fixtures.Any(f=>PathPart(i.Id)==f.Path)))throw new InvalidOperationException("Deleted fixture Shell entries did not disappear.");
            }
            catch(Exception e){cleanupError=e.ToString();}
        }
        var crossCount=expectedPlan?.Placements.Count(p=>plannedScene!.Areas.Any(a=>p.X>=a.Left&&p.X<a.Right&&p.Y>=a.Top&&p.Y<a.Bottom&&!plannedScene.Items.Any(i=>i.Id==p.Id&&i.X>=a.Left&&i.X<a.Right&&i.Y>=a.Top&&i.Y<a.Bottom)))??0;
        var output=new{mode=allowCrossScreen?"owned-cross":"owned",allowCrossScreen,crossCount,nonce,scope="SaveOptions count2 in isolated temporary store; Position limited to two exact fresh fixtures; original icons and desktop flags protected",completed=error is null&&cleanupError is null,originalCount=before.Items.Count,originalFileHashes=originals,fixtures,before,created,plannedScene,expectedPlan,
            plannedFixtureCount=fixtureVerification?.PlannedFixtureCount??0,fixtureVerifiedCount=fixtureVerification?.FixtureVerifiedCount??0,expectedChangedCount=fixtureVerification?.ExpectedChangedCount??0,
            organized,restored,after,result,undo,commitObservationMilliseconds=observations,error,cleanupError};
        File.WriteAllText(Path.Combine(evidence,"desktop-owned-"+nonce+".json"),JsonSerializer.Serialize(output,Json));
        Console.WriteLine(JsonSerializer.Serialize(new{mode="owned",nonce,output.completed,output.originalCount,fileHashes=originals.Count,output.plannedFixtureCount,output.fixtureVerifiedCount,output.expectedChangedCount,result,undo,commitObservationMilliseconds=observations,error,cleanupError},Json));
        return output.completed?0:2;
    }
    private sealed record OwnedVerification(int PlannedFixtureCount,int FixtureVerifiedCount,int ExpectedChangedCount);
    private static OwnedVerification VerifyOwnedOrganize(DesktopScene before,DesktopPlan plan,DesktopScene actual,DesktopResult result,string[] fixtureIds)
    {
        if(fixtureIds.Length!=2||fixtureIds.Distinct(StringComparer.Ordinal).Count()!=2||plan.Placements.Count!=2||
            plan.Placements.Select(p=>p.Id).Distinct(StringComparer.Ordinal).Count()!=2||plan.Placements.Any(p=>!fixtureIds.Contains(p.Id,StringComparer.Ordinal)))
            throw new InvalidOperationException("Owned plan must contain exactly both fresh fixtures and no other identities.");
        var expectedChanged=plan.Placements.Count(p=>before.Items.Any(i=>i.Id==p.Id&&(i.X!=p.X||i.Y!=p.Y)));
        var verified=plan.Placements.Count(p=>actual.Items.Any(i=>i.Id==p.Id&&i.X==p.X&&i.Y==p.Y));
        // A fixture already at its planned cell is still checked, but does not count as a native write.
        // Require actual relocation of at least one fresh fixture so this remains a positioning test.
        if(expectedChanged==0||!result.Completed||result.ChangedCount!=expectedChanged||result.VerifiedCount!=expectedChanged||verified!=2)
            throw new InvalidOperationException("Owned organize plan, changed counters or both fixture coordinates were not fully verified: "+result.Message);
        return new(plan.Placements.Count,verified,expectedChanged);
    }
    private static DesktopScene ReadStable(WindowsDesktopPlatform platform)
    {
        Exception? error=null;
        for(int attempt=0;attempt<30;attempt++)
        {
            try{return platform.Capture();}
            catch(System.Runtime.InteropServices.COMException e){error=e;}
            catch(InvalidOperationException e){error=e;}
            Thread.Sleep(100);
        }
        throw new InvalidOperationException("Fixture observation did not stabilize within 30 reads.",error);
    }
    private static string PathPart(string id)=>id.Split('|')[0];
    private static Dictionary<string,string> Hashes(DesktopScene scene)
    {
        var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase); long totalBytes=0;
        foreach(var item in scene.Items.Where(i=>!i.System))
        {
            var path=PathPart(item.Id);if(!File.Exists(path))continue;RejectReparse(path);
            if(new FileInfo(path).Length>512L*1024*1024 || (totalBytes+=new FileInfo(path).Length)>1024L*1024*1024)throw new InvalidOperationException("Original file exceeds bounded probe hashing capacity.");
            hashes[path]=Hash(path);
        }
        return hashes;
    }
    private static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
    private static void AssertHashes(Dictionary<string,string> expected){foreach(var pair in expected)if(Hash(pair.Key)!=pair.Value)throw new InvalidOperationException("Original desktop file changed: "+pair.Key);}
    private static void AssertOriginalPositions(DesktopScene before,DesktopScene after)
    {
        if(before.Identity!=after.Identity||before.AutoArrange!=after.AutoArrange||before.SpacingX!=after.SpacingX||before.SpacingY!=after.SpacingY||!before.Areas.SequenceEqual(after.Areas))throw new InvalidOperationException("Desktop topology/flags changed.");
        foreach(var item in before.Items)if(!after.Items.Contains(item))throw new InvalidOperationException("Original desktop identity/position changed: "+item.Name);
    }
    private static void RejectReparse(string path)
    {
        for(var current=path;!string.IsNullOrEmpty(current);current=Path.GetDirectoryName(current))
            if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Reparse path rejected: "+current);
    }
    private sealed class Fixture(string path,string hash,DateTime creation)
    {
        public string Path {get;}=path;public string Hash {get;}=hash;public DateTime Creation {get;}=creation;public string? Id {get;set;}
        public void Validate(){RejectReparse(Path);if(File.GetCreationTimeUtc(Path)!=Creation||Program.Hash(Path)!=Hash)throw new InvalidOperationException("Fixture path/hash/identity changed; retained.");}
    }
    private sealed class OwnedPlatform(DesktopScene originals,IReadOnlyList<Fixture> fixtures,List<double>? observations=null):IDesktopPlatform
    {
        private readonly WindowsDesktopPlatform platform=new();
        public DesktopScene Capture()
        {
            foreach(var f in fixtures)f.Validate();var scene=platform.Capture();AssertOriginalPositions(originals,scene);
            if(scene.AutoArrange)throw new InvalidOperationException("Probe never changes auto arrange.");
            return scene with{Items=scene.Items.Select(i=>fixtures.Any(f=>f.Id==i.Id)?i:i with{System=true}).ToArray()};
        }
        public void Position(IReadOnlyList<DesktopPlacement> positions)=>Position(positions,static()=>{});
        public void Position(IReadOnlyList<DesktopPlacement> positions,Action beforeCommit)
        {
            Capture();foreach(var p in positions)if(!fixtures.Any(f=>f.Id==p.Id))throw new InvalidOperationException("Original desktop positioning forbidden.");
            try{platform.Position(positions,beforeCommit);}
            finally{observations?.Add(platform.LastObservationMilliseconds);}
        }
        public void SetAutoArrange(bool enabled)=>throw new InvalidOperationException("Probe never changes desktop flags.");
        public void SetAutoArrange(bool enabled,Action beforeCommit)=>throw new InvalidOperationException("Probe never changes desktop flags.");
        public void Dispose()=>platform.Dispose();
    }
}
