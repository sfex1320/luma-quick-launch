using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Luma.Host.Desktop;

/// <summary>Public desktop Shell COM only. All objects and PIDLs belong to the creating STA.</summary>
public sealed class WindowsDesktopPlatform : IDesktopPlatform
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly List<object> objects = [];
    private readonly Dictionary<string,nint> pidls = new(StringComparer.Ordinal);
    private IFolderView2 view = null!;
    private object folder = null!;
    private nint viewHwnd, listHwnd, rootHwnd, oldDpi;
    private uint processId;
    private long processStart;
    private DesktopScene? last;
    private bool disposed;
    /// <summary>Elapsed time of the last two-pass metadata-free observation; no hard COM timeout.</summary>
    public double LastObservationMilliseconds { get; private set; }
    public WindowsDesktopPlatform()
    {
        if(Thread.CurrentThread.GetApartmentState()!=ApartmentState.STA) throw new InvalidOperationException("桌面 Shell 必须在专用 STA 线程读取。");
        oldDpi=SetThreadDpiAwarenessContext(new nint(-4));
        try
        {
            var windows=Own(Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!);
            object location=0; object empty=null!;
            object dispatch=((dynamic)windows).FindWindowSW(ref location,ref empty,8,out int desktop,1);
            Own(dispatch);
            var sid=new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"); var browserId=typeof(IShellBrowser).GUID;
            Check(((IServiceProvider)dispatch).QueryService(ref sid,ref browserId,out var browser)); Own(browser);
            Check(((IShellBrowser)browser).QueryActiveShellView(out var shellView)); Own(shellView);
            Check(((IShellView)shellView).GetWindow(out viewHwnd)); view=(IFolderView2)shellView;
            rootHwnd=GetAncestor(viewHwnd,2); GetWindowThreadProcessId(rootHwnd,out processId);
            using var process=Process.GetProcessById((int)processId);
            if(!string.Equals(process.MainModule?.FileName,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("未识别到 Windows Explorer 桌面进程。");
            processStart=process.StartTime.ToUniversalTime().Ticks;
            listHwnd=FindWindowEx(viewHwnd,0,"SysListView32",null);
            CheckContext();
            var folderId=new Guid("000214E6-0000-0000-C000-000000000046"); Check(view.GetFolder(ref folderId,out folder)); Own(folder);
        }
        catch{Dispose();throw;}
    }
    public DesktopScene Capture()
    {
        CheckContext(); ClearPidls(); last=null;
        try
        {
            Check(view.ItemCount(2,out int count)); if(count is <0 or >4096)throw new NotSupportedException("桌面图标数量超过安全读取上限。");
            var items=new List<DesktopItem>(count);
            for(int n=0;n<count;n++)
            {
                Check(view.Item(n,out var pidl)); bool retained=false;
                try
                {
                    var shellItemId=typeof(IShellItem).GUID;
                    Check(SHCreateItemWithParent(0,folder,pidl,ref shellItemId,out var item));
                    try
                    {
                        var parsing=Name(item,0x80028000); var display=Name(item,0);
                        Check(item.GetAttributes(0x60000000,out var attributes));
                        bool system=(attributes&0x40000000)==0;
                        string id=parsing,kind="unknown"; string? target=null,targetKind=null;
                        if(!system)
                        {
                            var fileIdentity=FileIdentity(parsing);
                            if(fileIdentity is null)system=true;
                            else
                            {
                            id=parsing+"|"+fileIdentity;
                            // SFGAO_FOLDER includes ZIP namespace views. Actual filesystem attributes
                            // distinguish a real directory from a file that Shell can browse.
                            kind=(File.GetAttributes(parsing)&FileAttributes.Directory)!=0?"folder":Path.GetExtension(parsing).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?"shortcut":
                                Path.GetExtension(parsing).Equals(".url",StringComparison.OrdinalIgnoreCase)?"web":Kind(parsing);
                            if(kind=="shortcut") (target,targetKind)=ReadLink(parsing);
                            else if(LocalPath(parsing)){target=parsing; targetKind=kind;}
                            }
                        }
                        if(id.Length>2048 || id.Any(char.IsControl) || string.IsNullOrWhiteSpace(display) || display.Any(char.IsControl))throw new NotSupportedException("桌面项目身份无效。");
                        if(!pidls.TryAdd(id,pidl))throw new NotSupportedException("桌面包含重复项目身份。"); retained=true;
                        // Classification can involve local shortcut IO. Positions are read only after
                        // this phase, using two separate metadata-free observations below.
                        items.Add(new(id,display,kind,target,0,0,system,targetKind,Link:!system&&kind=="web"?DesktopInternetShortcutReader.Read(parsing):null));
                    }
                    finally{Release(item);}
                }
                finally{if(!retained)Marshal.FreeCoTaskMem(pidl);}
            }
            Check(view.ItemCount(2,out int finalCount)); if(finalCount!=count)throw new InvalidOperationException("读取期间桌面图标变化。");
            // Scope resource IO to this capture and select targets deterministically before the read budget.
            // Geometry/commit observations below never perform version-resource IO.
            var executableCache = new DesktopExecutableMetadataCache();
            foreach (var target in items.Where(i => !i.System && i.Target is not null &&
                (i.Kind == "app" || i.Kind == "shortcut" && i.TargetKind == "app"))
                .Select(i => i.Target!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ThenBy(t => t, StringComparer.Ordinal))
                executableCache.Get(target);
            items = items.Select(i => !i.System && i.Target is not null &&
                (i.Kind == "app" || i.Kind == "shortcut" && i.TargetKind == "app") ? i with { Executable = executableCache.Get(i.Target) } : i).ToList();
            last=Observe(items.ToDictionary(i=>i.Id,StringComparer.Ordinal),false); return last;
        }
        catch{ClearPidls();throw;}
    }
    public void Position(IReadOnlyList<DesktopPlacement> placements)=>Position(placements,static()=>{});
    public void Position(IReadOnlyList<DesktopPlacement> placements,Action beforeCommit)
    {
        if(placements is {Count:0}){CheckContext();return;}
        DesktopObservationGuard.Submit(()=>PreparePosition(placements),beforeCommit,
            prepared=>Check(view.SelectAndPositionItems((uint)prepared.Pointers.Length,prepared.Pointers,prepared.Points,0x80000080)));
    }
    private (nint[] Pointers,Point[] Points) PreparePosition(IReadOnlyList<DesktopPlacement> placements)
    {
        CheckContext(); var source=last??throw new InvalidOperationException("定位前必须读取桌面。");
        if(placements is null || placements.Count>4096 || placements.Select(p=>p.Id).Distinct().Count()!=placements.Count)throw new ArgumentException("定位列表无效。");
        if(source.AutoArrange)throw new InvalidOperationException("自动排列仍然开启。");
        foreach(var p in placements)
        {
            var item=source.Items.SingleOrDefault(i=>i.Id==p.Id);
            if(item is null||item.System||!source.Areas.Any(a=>DesktopSceneChecks.Contains(a,p.X,p.Y)))throw new InvalidOperationException("不能定位未知、系统或屏幕外图标。");
        }
        if(placements.Count==0)return([],[]);
        var pointers=placements.Select(p=>pidls[p.Id]).ToArray(); var points=placements.Select(p=>new Point{X=p.X,Y=p.Y}).ToArray();
        var input=InputEpoch();
        if(!DesktopSceneChecks.Same(source,Observe(source.Items.ToDictionary(i=>i.Id,StringComparer.Ordinal),true)))
            throw new InvalidOperationException("桌面已变化，未提交定位。");
        CheckWriteContext();
        if(input!=InputEpoch())throw new InvalidOperationException("最终观察后发生输入，未提交定位。");
        // SVSI_NOSTATECHANGE | SVSI_POSITIONITEM. No selection, focus, visibility, navigation or execution.
        return(pointers,points);
    }
    public void SetAutoArrange(bool enabled)=>SetAutoArrange(enabled,static()=>{});
    public void SetAutoArrange(bool enabled,Action beforeCommit)
    {
        var before=DesktopObservationGuard.Submit(PrepareAutoArrange,beforeCommit,
            _=>Check(view.SetCurrentFolderFlags(1,enabled?1u:0)));
        Check(view.GetCurrentFolderFlags(out var after));
        if((after&1)!=(enabled?1u:0)||(after&~1u)!=(before&~1u))throw new NotSupportedException("桌面不支持安全更改自动排列，未定位图标。");
    }
    private uint PrepareAutoArrange()
    {
        CheckContext(); var source=last??throw new InvalidOperationException("更改排列前必须读取桌面。");
        var input=InputEpoch();
        if(!DesktopSceneChecks.Same(source,Observe(source.Items.ToDictionary(i=>i.Id,StringComparer.Ordinal),true)))throw new InvalidOperationException("桌面已变化，未更改自动排列。");
        Check(view.GetCurrentFolderFlags(out var before)); CheckWriteContext();
        if(input!=InputEpoch())throw new InvalidOperationException("最终观察后发生输入，未更改自动排列。");
        return before;
    }
    private DesktopScene Observe(IReadOnlyDictionary<string,DesktopItem> metadata,bool committing)
    {
        var timer=Stopwatch.StartNew();
        try{return DesktopObservationGuard.ReadStable(()=>ReadGeometry(metadata),committing?InputEpoch:null);}
        finally{LastObservationMilliseconds=timer.Elapsed.TotalMilliseconds;}
    }
    private DesktopScene ReadGeometry(IReadOnlyDictionary<string,DesktopItem> metadata)
    {
        // No shortcut loading, target existence/classification, or display-name reading here.
        var header=ReadHeader(out var flags);
        Check(view.ItemCount(2,out var count));
        if(count<0||count>4096||count!=metadata.Count)throw new InvalidOperationException("桌面项目清单已变化。");
        var items=new List<DesktopItem>(count);var ids=new HashSet<string>(StringComparer.Ordinal);
        for(int n=0;n<count;n++)
        {
            Check(view.Item(n,out var pidl));
            try
            {
                var iid=typeof(IShellItem).GUID;Check(SHCreateItemWithParent(0,folder,pidl,ref iid,out var shellItem));
                try
                {
                    var parsing=Name(shellItem,0x80028000);var file=FileIdentity(parsing);
                    var id=file is null?parsing:parsing+"|"+file;
                    if(!metadata.TryGetValue(id,out var item)||!ids.Add(id))throw new InvalidOperationException("桌面项目身份已变化。");
                    Check(view.GetItemPosition(pidl,out var point));items.Add(item with{X=point.X,Y=point.Y});
                }
                finally{Release(shellItem);}
            }
            finally{Marshal.FreeCoTaskMem(pidl);}
        }
        Check(view.ItemCount(2,out var finalCount));var end=ReadHeader(out _);
        if(finalCount!=count||!DesktopSceneChecks.Same(header,end))throw new InvalidOperationException("桌面网格、状态或屏幕拓扑在读取期间变化。");
        return DesktopGridGeometry.Resolve(header with{Items=items},(flags&4)!=0);
    }
    private DesktopScene ReadHeader(out uint flags)
    {
        CheckContext();Check(view.GetCurrentFolderFlags(out flags));Check(view.GetSpacing(out var spacing));
        if(spacing.X is <=0 or >4096||spacing.Y is <=0 or >4096)throw new NotSupportedException("桌面未返回可用网格。");
        var identity=$"desktop:{rootHwnd}:{processId}:{processStart}:{viewHwnd}:{listHwnd}:flags={flags&~1u}";
        return new(identity,spacing.X,spacing.Y,0,0,Areas(),[],(flags&1)!=0);
    }
    private static uint InputEpoch()
    {
        var input=new LastInput{Size=(uint)Marshal.SizeOf<LastInput>()};
        if(!GetLastInputInfo(ref input))throw new InvalidOperationException("最终观察不能确认输入状态，未提交更改。");
        return input.Tick;
    }
    private IReadOnlyList<DesktopArea> Areas()
    {
        if(!GetClientRect(listHwnd,out var viewport))throw new NotSupportedException("桌面可见区域不可读取。");
        var result=new List<DesktopArea>(); string? failure=null;
        MonitorProc callback=(nint monitor,nint dc,ref Rect rect,nint data)=>
        {
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
            if(!GetMonitorInfo(monitor,ref info)){failure="屏幕工作区域不可读取。";return false;}
            var tl=new Point{X=info.Work.Left,Y=info.Work.Top}; var br=new Point{X=info.Work.Right,Y=info.Work.Bottom};
            if(!ScreenToClient(listHwnd,ref tl)||!ScreenToClient(listHwnd,ref br)){failure="屏幕与桌面坐标不能转换。";return false;}
            if(tl.X<viewport.Left||tl.Y<viewport.Top||br.X>viewport.Right||br.Y>viewport.Bottom){failure="屏幕工作区超出桌面视口。";return false;}
            result.Add(new(info.Device,tl.X,tl.Y,br.X,br.Y)); return result.Count<=16;
        };
        if(!EnumDisplayMonitors(0,0,callback,0)||failure is not null||result.Count==0)throw new NotSupportedException(failure??"屏幕拓扑不可读取。");
        return result;
    }
    private void CheckContext()
    {
        if(disposed||Environment.CurrentManagedThreadId!=owner)throw new InvalidOperationException("桌面 COM 生命周期或线程已失效。");
        GetWindowThreadProcessId(rootHwnd,out var pid);
        if(pid!=processId||!IsWindow(viewHwnd)||GetAncestor(viewHwnd,2)!=rootHwnd||Class(viewHwnd)!="SHELLDLL_DefView"||Class(rootHwnd) is not ("Progman" or "WorkerW")||
            Class(listHwnd)!="SysListView32"||!IsChild(viewHwnd,listHwnd)||!IsWindowVisible(viewHwnd)||!IsWindowVisible(listHwnd))
            throw new NotSupportedException("Windows 桌面视图不可用或已被替换。");
        var inputDesktop=OpenInputDesktop(0,false,1);
        if(inputDesktop==0)throw new NotSupportedException("当前输入桌面不可读取，未操作图标。");
        try
        {
            var name=new StringBuilder(256);
            if(!GetUserObjectInformation(inputDesktop,2,name,name.Capacity*2,out _)||name.ToString()!="Default")
                throw new NotSupportedException("当前不是交互式 Windows 默认桌面。");
        }
        finally{CloseDesktop(inputDesktop);}
    }
    private void CheckWriteContext()
    {
        CheckContext();
        if((GetAsyncKeyState(1)&0x8000)!=0||(GetAsyncKeyState(2)&0x8000)!=0||(GetAsyncKeyState(4)&0x8000)!=0)
            throw new InvalidOperationException("鼠标按键仍按下，未提交桌面图标更改。");
    }
    private static bool LocalPath(string path)
    {
        if(path.Length>32768||path.Length<3||path.Any(char.IsControl)||path.IndexOfAny(['"','*','?','|','<','>'])>=0||path[1]!=':'||path[2]!='\\'||!char.IsAsciiLetter(path[0]))return false;
        var drive=GetDriveType(path[..3]); return drive is 2 or 3 or 6;
    }
    private static string? FileIdentity(string path)
    {
        if(!LocalPath(path))return null;
        using var handle=CreateFile(path,0,7,0,3,0x02200000,0); // attributes only; OPEN_REPARSE_POINT | BACKUP_SEMANTICS
        if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var info))return null;
        return $"{info.VolumeSerial:X8}:{info.IndexHigh:X8}{info.IndexLow:X8}:{info.CreationHigh:X8}{info.CreationLow:X8}";
    }
    private static string Kind(string path)=>Directory.Exists(path)?"folder":Path.GetExtension(path).ToLowerInvariant() switch{".exe"=>"app",".url" or ".website" or ".appref-ms"=>"unknown",_=>"document"};
    private static (string?,string?) ReadLink(string path)
    {
        object? link=null;
        try
        {
            if(!LocalPath(path)||new FileInfo(path).Length>1024*1024)return(null,null);
            link=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!);
            ((IPersistFile)link!).Load(path,0); var buffer=new StringBuilder(32768);
            Check(((IShellLink)link).GetPath(buffer,buffer.Capacity,0,4)); var target=buffer.ToString();
            if(!LocalPath(target)||(!File.Exists(target)&&!Directory.Exists(target)))return(null,null);
            return(target,Kind(target));
        }
        catch{return(null,null);}
        finally{Release(link);}
    }
    private static string Name(IShellItem item,uint kind){Check(item.GetDisplayName(kind,out var value));try{return Marshal.PtrToStringUni(value)??"";}finally{Marshal.FreeCoTaskMem(value);}}
    private static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
    private T Own<T>(T obj) where T:class{objects.Add(obj);return obj;}
    private static void Release(object? value){if(value is not null&&Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    private void ClearPidls(){foreach(var p in pidls.Values)Marshal.FreeCoTaskMem(p);pidls.Clear();}
    public void Dispose()
    {
        if(disposed)return; if(Environment.CurrentManagedThreadId!=owner)throw new InvalidOperationException("桌面 COM 必须在创建线程释放。");
        disposed=true; ClearPidls(); for(int i=objects.Count-1;i>=0;i--)Release(objects[i]);objects.Clear();
        if(oldDpi!=0)SetThreadDpiAwarenessContext(oldDpi);
    }
    private static string Class(nint hwnd){var name=new StringBuilder(256);GetClassName(hwnd,name,name.Capacity);return name.ToString();}
    // ABI prefixes transcribed from Windows SDK 10.0.26100.0 um/ShObjIdl_core.h, native declaration order.
    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider{[PreserveSig]int QueryService(ref Guid service,ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]out object value);}
    [ComImport,Guid("000214E2-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig]int GetWindow(out nint hwnd); [PreserveSig]int ContextSensitiveHelp(bool enter);
        [PreserveSig]int InsertMenusSB(nint a,nint b); [PreserveSig]int SetMenuSB(nint a,nint b,nint c); [PreserveSig]int RemoveMenusSB(nint a);
        [PreserveSig]int SetStatusTextSB(nint a); [PreserveSig]int EnableModelessSB(bool a); [PreserveSig]int TranslateAcceleratorSB(nint a,ushort b);
        [PreserveSig]int BrowseObject(nint a,uint b); [PreserveSig]int GetViewStateStream(uint a,out nint b); [PreserveSig]int GetControlWindow(uint a,out nint b);
        [PreserveSig]int SendControlMsg(uint a,uint b,nint c,nint d,out nint e); [PreserveSig]int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)]out object view);
    }
    [ComImport,Guid("000214E3-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView{[PreserveSig]int GetWindow(out nint hwnd);[PreserveSig]int ContextSensitiveHelp(bool enter);}
    [ComImport,Guid("1af3a467-214f-4298-908e-06b03e0b39f9"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        [PreserveSig]int GetCurrentViewMode(out uint mode); [PreserveSig]int SetCurrentViewMode(uint mode);
        [PreserveSig]int GetFolder(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]out object folder);
        [PreserveSig]int Item(int index,out nint pidl); [PreserveSig]int ItemCount(uint flags,out int count);
        [PreserveSig]int Items(uint flags,ref Guid iid,out nint items); [PreserveSig]int GetSelectionMarkedItem(out int item); [PreserveSig]int GetFocusedItem(out int item);
        [PreserveSig]int GetItemPosition(nint pidl,out Point point); [PreserveSig]int GetSpacing(out Point point); [PreserveSig]int GetDefaultSpacing(out Point point);
        [PreserveSig]int GetAutoArrange(); [PreserveSig]int SelectItem(int item,uint flags);
        [PreserveSig]int SelectAndPositionItems(uint count,[MarshalAs(UnmanagedType.LPArray,SizeParamIndex=0)]nint[] pidls,[MarshalAs(UnmanagedType.LPArray,SizeParamIndex=0)]Point[] points,uint flags);
        [PreserveSig]int SetGroupBy(nint key,bool ascending); [PreserveSig]int GetGroupBy(nint key,nint ascending);
        [PreserveSig]int SetViewProperty(nint pidl,nint key,nint value); [PreserveSig]int GetViewProperty(nint pidl,nint key,nint value);
        [PreserveSig]int SetTileViewProperties(nint pidl,nint props); [PreserveSig]int SetExtendedTileViewProperties(nint pidl,nint props);
        [PreserveSig]int SetText(int type,nint text); [PreserveSig]int SetCurrentFolderFlags(uint mask,uint flags); [PreserveSig]int GetCurrentFolderFlags(out uint flags);
    }
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]int BindToHandler(nint context,ref Guid handler,ref Guid iid,out nint result);
        [PreserveSig]int GetParent(out nint parent); [PreserveSig]int GetDisplayName(uint kind,out nint name); [PreserveSig]int GetAttributes(uint mask,out uint attributes);
    }
    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink{[PreserveSig]int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder path,int length,nint findData,uint flags);}
    [StructLayout(LayoutKind.Sequential)]private struct Point{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct LastInput{public uint Size,Tick;}
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct MonitorInfo{public int Size;public Rect Monitor,Work;public uint Flags;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;}
    [StructLayout(LayoutKind.Sequential)]private struct FileInfoNative{public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,VolumeSerial,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    private delegate bool MonitorProc(nint monitor,nint dc,ref Rect rect,nint data);
    [DllImport("shell32.dll")]private static extern int SHCreateItemWithParent(nint parent,[MarshalAs(UnmanagedType.IUnknown)]object folder,nint pidl,ref Guid iid,out IShellItem item);
    [DllImport("user32.dll")]private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")]private static extern nint OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")]private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool GetUserObjectInformation(nint handle,int index,StringBuilder data,int length,out uint needed);
    [DllImport("user32.dll")]private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern nint FindWindowEx(nint parent,nint after,string cls,string? name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint hwnd,StringBuilder name,int length);
    [DllImport("user32.dll")]private static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")]private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]private static extern bool IsChild(nint parent,nint child);
    [DllImport("user32.dll")]private static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")]private static extern bool ScreenToClient(nint hwnd,ref Point point);
    [DllImport("user32.dll")]private static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorProc callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]private static extern uint GetDriveType(string root);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateFile(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32.dll")]private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
}
