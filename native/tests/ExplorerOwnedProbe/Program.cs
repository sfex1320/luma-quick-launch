using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Luma.Host;
using Luma.Host.Services;

internal static class Program
{
    [STAThread] static int Main(string[] args)
    {
        Window? foreground = null;
        try
        {
            if(args.Length != 5) throw new ArgumentException("owned-root, hwnd-A, hwnd-B, target-folder, evidence-file required");
            var root = Path.GetFullPath(args[0]).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if(!root.StartsWith(temp,StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)).StartsWith("luma-explorer-tabs-"))
                throw new InvalidOperationException("Only the exact temporary Explorer fixture root is allowed");
            for(var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
                if(directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException("Reparse fixture path refused");
            var handles = new HashSet<nint>{new(long.Parse(args[1])),new(long.Parse(args[2]))};
            if(handles.Count != 2 || handles.Contains(0)) throw new InvalidOperationException("Two distinct owned hosts required");
            var target = Path.GetFullPath(args[3]);
            if(!target.StartsWith(root,StringComparison.OrdinalIgnoreCase) || !Directory.Exists(target)) throw new InvalidOperationException("Target outside owned root");
            Log.Init(root);
            var platform = new OwnedPlatform(root,handles);
            // Inspection is allowed everywhere; selection/creation is restricted
            // to the two independently identified fixture HWNDs before any effect.
            platform.ValidateOwnedHosts();
            foreground = new Window{Title="Luma Explorer 验证",Width=360,Height=100,ShowInTaskbar=false,Content="正在验证独立测试窗口的标签页"};
            foreground.Show();
            var ownForeground = new WindowInteropHelper(foreground).Handle;
            foreground.Activate();
            if(GetForegroundWindow() != ownForeground) throw new InvalidOperationException("Windows denied probe foreground; no Explorer operation performed");
            var result = new ExplorerOpenService(platform).Open(target,new("tab","reuse",TabFallback:"window"),()=>true);
            var evidence = new{result,selected=(long)platform.Selected,recent=(long)platform.Recent,foreground=(long)ownForeground,
                ownedHostCount=handles.Count,platform.DistinctHostCount,platform.TotalObservedHosts,platform.CreateTabCalls,platform.CreateWindowCalls,
                productionAssembly=typeof(ShellOpenResult).Assembly.Location,onlyOwnedHostsAllowed=true,
                scope="Formal production DLL service and real Windows platform; owned-candidate filter preserves actual Z-order selection. Non-Explorer foreground probe, not a physical Luma click."};
            File.WriteAllText(Path.GetFullPath(args[4]),JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine(JsonSerializer.Serialize(evidence));
            return result.Verified && result.OpeningResult=="newTab" && handles.Contains(platform.Selected) && platform.Recent==0 && platform.CreateWindowCalls==0 ? 0 : 1;
        }
        catch(Exception error){Console.Error.WriteLine(error);return 2;}
        finally{foreground?.Close();}
    }

    private sealed class OwnedPlatform(string root,HashSet<nint> handles) : IExplorerOpenPlatform
    {
        private readonly WindowsExplorerOpenPlatform inner = new(new WindowsWindowReusePlatform(_=>throw new InvalidOperationException("Shell launch forbidden in probe")));
        public nint Selected; public nint Recent; public int DistinctHostCount,TotalObservedHosts,CreateTabCalls,CreateWindowCalls;
        private bool Owned(ExplorerLocation row)=>handles.Contains(row.Window)&&row.Path.StartsWith(root,StringComparison.OrdinalIgnoreCase);
        private IReadOnlyList<ExplorerLocation> Filter(IReadOnlyList<ExplorerLocation> rows)
        {
            TotalObservedHosts=rows.Select(r=>r.Window).Distinct().Count();
            foreach(var handle in handles)
            {
                var host=rows.Where(r=>r.Window==handle).ToArray();
                if(host.Length==0 || host.Any(r=>!Owned(r)))throw new InvalidOperationException("Owned host missing or contains an unrelated tab");
            }
            var owned=rows.Where(Owned).ToArray();DistinctHostCount=owned.Select(r=>r.Window).Distinct().Count();
            if(DistinctHostCount!=2)throw new InvalidOperationException("Two owned hosts must still exist immediately before selection");
            return owned;
        }
        public void ValidateOwnedHosts()=>Filter(inner.Inspect());
        public IReadOnlyList<ExplorerLocation> Inspect()=>Filter(inner.Inspect());
        public nint PreferredWindow(IReadOnlyList<ExplorerLocation> locations,nint recent)
        {
            Recent=recent;Selected=inner.PreferredWindow(locations,recent);
            if(Selected==0 || !handles.Contains(Selected))throw new InvalidOperationException("No allowed owned host selected");
            return Selected;
        }
        public ShellOpenResult SelectExact(ExplorerLocation location,Func<bool> authorized)=>throw new InvalidOperationException("Target is new; exact reuse forbidden in cold probe");
        public ShellOpenResult CreateTab(nint window,string path,Func<bool> authorized)
        {
            if(window==0 || !handles.Contains(window) || !path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Non-owned tab effect refused");
            // Do not reset inner's inspection/input continuity with another Inspect.
            CreateTabCalls++;return inner.CreateTab(window,path,authorized);
        }
        public ShellOpenResult CreateWindow(string path,Func<bool> authorized){CreateWindowCalls++;throw new InvalidOperationException("New-window fallback forbidden in cold tab probe");}
    }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
