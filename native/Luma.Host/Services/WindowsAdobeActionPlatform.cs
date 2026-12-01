using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Luma.Host.Services;

/// <summary>Active ROT objects only. Captured document COM identities stay retained on their owning STA.</summary>
internal sealed class WindowsAdobeActionPlatform : IAdobeActionPlatform
{
    private sealed record Captured(object App,object Document,string Executable,string ProcessIdentity);
    private readonly Dictionary<string,Captured> _documents=[];
    private readonly Queue<string> _captureOrder=new();
    public AdobeDocument Capture(string application,string executable)=>Capture(application,executable,Guid.NewGuid().ToString("N"),true);
    private AdobeDocument Capture(string application,string executable,string id,bool register)
    {
        object? app=null,document=null;
        try
        {
            (app,var process)=Connect(application,executable);
            if((int)((dynamic)app).Documents.Count==0)throw new InvalidOperationException("没有当前文档，请先选择或打开文档。");
            document=((dynamic)app).ActiveDocument;
            if(register)((dynamic)app).DoJavaScript(AdobeActionTemplates.Capture,new object[]{id});
            if((string)((dynamic)app).DoJavaScript(AdobeActionTemplates.Verify,new object[]{id})!="current")throw new InvalidOperationException("文档身份未能捕获。");
            RetainDocument(id,app,document,executable,process);app=null;document=null;
            var result=new AdobeDocument(application,process,id);
            if(!IsCurrent(result))throw new InvalidOperationException("文档在捕获期间已切换。");
            return result;
        }
        finally{Release(document);Release(app);}
    }
    // Separate retention from COM acquisition so its bound/order can be verified without running Adobe.
    internal void RetainDocument(string id,object app,object document,string executable,string process)
    {
        // Match the fixed script registry.keys.shift() FIFO, independently of Dictionary slots.
        while(_documents.Count>=128)
        {
            var oldestId=_captureOrder.Dequeue();
            var oldest=_documents[oldestId];
            Release(oldest.Document);
            Release(oldest.App);
            _documents.Remove(oldestId);
        }
        _documents.Add(id,new(app,document,executable,process));
        _captureOrder.Enqueue(id);
    }
    internal bool HasCapturedDocument(string id)=>_documents.ContainsKey(id);
    public bool IsCurrent(AdobeDocument document)
    {
        if(!_documents.TryGetValue(document.Id,out var capture) || capture.ProcessIdentity!=document.Instance || ProcessIdentity(capture.Executable)!=document.Instance)return false;
        object? active=null;
        try
        {
            if((int)((dynamic)capture.App).Documents.Count==0)return false;
            active=((dynamic)capture.App).ActiveDocument;
            var expected=Marshal.GetIUnknownForObject(capture.Document);var actual=Marshal.GetIUnknownForObject(active);
            try{return expected==actual;}finally{Marshal.Release(expected);Marshal.Release(actual);}
        }
        finally{Release(active);}
    }
    public bool IsReady(string application,string executable)
    {
        object? app=null;
        try{(app,_)=Connect(application,executable);var count=(int)((dynamic)app).Documents.Count;return count>=0;}
        catch{return false;}finally{Release(app);}
    }
    public AdobeDocument Open(string application,string executable,string file)
    {
        var id=Guid.NewGuid().ToString("N");
        object? app=null;
        try{(app,_)=Connect(application,executable);var result=(string)((dynamic)app).DoJavaScript(AdobeActionTemplates.Open,new object[]{file,id});if(result!="opened")throw new InvalidOperationException("软件未确认文档打开。");}
        finally{Release(app);}
        return Capture(application,executable,id,false);
    }
    public string Import(AdobeDocument document,string mode,string file)
    {
        if(!IsCurrent(document))throw new InvalidOperationException("目标文档已切换或关闭。");
        var capture=_documents[document.Id];
        var template=(document.Application,mode) switch
        {
            ("Photoshop","psLayers")=>AdobeActionTemplates.PhotoshopLayer,
            ("Photoshop","psSmartObject")=>AdobeActionTemplates.PhotoshopSmart,
            ("Illustrator","aiEmbedded" or "aiLinked")=>AdobeActionTemplates.IllustratorPlace,
            _=>throw new InvalidOperationException("导入模式与目标软件不匹配。")
        };
        var result=(string)((dynamic)capture.App).DoJavaScript(template,new object[]{file,mode,"Luma-"+Guid.NewGuid().ToString("N"),document.Id});
        if(string.IsNullOrWhiteSpace(result) || result is "undefined" or "null" || !IsCurrent(document))throw new InvalidOperationException("新增对象或目标文档未能核验；不会自动重试。");
        return result;
    }
    private static (object App,string Process) Connect(string application,string executable)
    {
        var identity=ProcessIdentity(executable);
        if(identity is null)throw new InvalidOperationException("指定软件未运行或存在多个无法区分的实例。");
        var progId=application switch{"Photoshop"=>"Photoshop.Application","Illustrator"=>"Illustrator.Application",_=>throw new InvalidOperationException("不支持的软件。")};
        CLSIDFromProgID(progId,out var clsid);GetActiveObject(ref clsid,0,out var app);
        try
        {
            string installed=((dynamic)app).Path.ToString();
            var install=Path.TrimEndingDirectorySeparator(Path.GetFullPath(installed));
            if(!Path.GetFullPath(executable).StartsWith(install+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("活动软件与保存的软件安装路径不一致。");
            return(app,identity);
        }
        catch{Release(app);throw;}
    }
    private static string? ProcessIdentity(string executable)
    {
        var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            if(processes.Length is 0 or > 16)return null;
            var matches=processes.Where(p=>{try{return string.Equals(p.MainModule?.FileName,executable,StringComparison.OrdinalIgnoreCase);}catch{return false;}}).ToArray();
            return matches.Length==1?matches[0].Id+":"+matches[0].StartTime.ToUniversalTime().Ticks:null;
        }
        finally{foreach(var p in processes)p.Dispose();}
    }
    private static void Release(object? value){if(value is not null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    public void Dispose(){foreach(var d in _documents.Values){Release(d.Document);Release(d.App);}_documents.Clear();_captureOrder.Clear();}
    [DllImport("ole32.dll",CharSet=CharSet.Unicode,PreserveSig=false)] private static extern void CLSIDFromProgID(string progId,out Guid clsid);
    [DllImport("oleaut32.dll",PreserveSig=false)] private static extern void GetActiveObject(ref Guid clsid,nint reserved,[MarshalAs(UnmanagedType.IUnknown)]out object value);
}
