using System.IO;
using System.Text.Json;

namespace Luma.Host.Desktop;

public sealed record DesktopCategoryOverride(string Id, string Category);
public sealed record DesktopEntry(string Id, string Name, string Category, bool System, string DetectedCategory, bool Overridden, string GroupId = "",
    string? SoftwareId = null, string PurposeId = "", string PurposeName = "", string? IndustryId = null, string RecognitionSource = "");
public sealed record DesktopResult(bool Completed, int ChangedCount, int VerifiedCount, string Message);
public sealed record DesktopStatus(bool Available, string Message, bool AutoArrange, int Revision,
    string? RestoreTime, IReadOnlyList<DesktopEntry> Entries, DesktopResult? LastResult, bool SaveAccepted = false,
    int CategoryCount = 6, IReadOnlyList<DesktopGroup> Groups = null!, string SelectionMode = "fixed", bool AllowCrossScreen = false,
    string CatalogVersion = "", int CatalogProductCount = 0, int CatalogBytes = 0, bool PopulationCoverageVerified = false)
{
    public IReadOnlyList<DesktopGroup> Groups { get; init; } = Groups ?? [];

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PlannedMoves { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreviewError { get; init; }
}
internal sealed record DesktopUndo(DateTimeOffset Time, DesktopScene Scene);
internal sealed record DesktopStoredState(int Version, int Revision, Dictionary<string, string> Overrides,
    DesktopUndo? Undo, DesktopResult? LastResult, int CategoryCount = 6, string SelectionMode = "fixed", bool AllowCrossScreen = false)
{
    public static DesktopStoredState Empty => new(1, 0, new(StringComparer.Ordinal), null, null);
}

/// <summary>One independent local file: undo and outcome can never race category revisions.</summary>
internal sealed class DesktopLayoutStore(string directory)
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private readonly string path = Path.Combine(Path.GetFullPath(directory), "desktop-organizer.json");
    public DesktopStoredState Read()
    {
        if (!File.Exists(path)) return DesktopStoredState.Empty;
        CheckPath();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes) throw new InvalidDataException("桌面布局存储过大，已保留原文件。");
        var state = JsonSerializer.Deserialize<DesktopStoredState>(stream) ?? throw new InvalidDataException("桌面布局存储为空。");
        Validate(state); return state;
    }
    public void Write(DesktopStoredState state)
    {
        Validate(state); var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
        if(bytes.Length > MaxBytes) throw new InvalidDataException("桌面布局存储过大。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); CheckPath();
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using(var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(bytes); stream.Flush(true); }
            CheckPath();
            if(File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        finally { if(File.Exists(temporary)) File.Delete(temporary); }
    }
    private void CheckPath()
    {
        for(var current = new DirectoryInfo(Path.GetDirectoryName(path)!); current != null; current = current.Parent)
            if(current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("桌面布局存储目录不能是重解析路径。");
        if(File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("桌面布局存储不能是重解析文件。");
    }
    private static void Validate(DesktopStoredState s)
    {
        if(s.Version != 1 || s.Revision < 0 || s.CategoryCount is < 1 or > 12 || s.SelectionMode is not ("fixed" or "automatic") || s.Overrides is null || s.Overrides.Count > 4096 ||
            s.Overrides.Any(p=>string.IsNullOrWhiteSpace(p.Key) || p.Key.Length > 2048 || p.Key.Any(char.IsControl) || !DesktopClassifier.Categories.Contains(p.Value)) ||
            s.LastResult is {} r && (r.ChangedCount < 0 || r.ChangedCount > 4096 || r.VerifiedCount < 0 || r.VerifiedCount > 4096 || r.Message is null || r.Message.Length > 4096))
            throw new InvalidDataException("桌面布局存储损坏，已保留原文件。");
        if(s.Undo is {} undo) DesktopSceneChecks.Validate(undo.Scene);
    }
}

internal static class DesktopSceneChecks
{
    public static void Validate(DesktopScene s)
    {
        if(s is null || string.IsNullOrWhiteSpace(s.Identity) || s.Identity.Length > 2048 || s.Identity.Any(char.IsControl) ||
            s.SpacingX is <=0 or >4096 || s.SpacingY is <=0 or >4096 || !Coord(s.OriginX) || !Coord(s.OriginY) ||
            s.Areas is null || s.Areas.Count is 0 or >16 || s.Items is null || s.Items.Count >4096)
            throw new InvalidDataException("桌面身份或网格无效。");
        if(s.Areas.Any(a=>a is null || !Text(a.Id,2048) || !Coord(a.Left)||!Coord(a.Right)||!Coord(a.Top)||!Coord(a.Bottom)||
            a.GridOriginX is {} gx&&!Coord(gx)||a.GridOriginY is {} gy&&!Coord(gy)||a.Left>=a.Right||a.Top>=a.Bottom) ||
            s.Areas.Select(a=>a.Id).Distinct().Count()!=s.Areas.Count)
            throw new InvalidDataException("桌面屏幕拓扑无效。");
        for(int i=0;i<s.Areas.Count;i++) for(int j=i+1;j<s.Areas.Count;j++)
            if(s.Areas[i].Left<s.Areas[j].Right && s.Areas[j].Left<s.Areas[i].Right && s.Areas[i].Top<s.Areas[j].Bottom && s.Areas[j].Top<s.Areas[i].Bottom)
                throw new InvalidDataException("桌面屏幕拓扑重叠。");
        if(s.Items.Any(i=>i is null || !Text(i.Id,2048)||!Text(i.Name,32768)||!Text(i.Kind,64)||
            i.Target is {} t && !Text(t,32768) || i.TargetKind is {} k && !Text(k,64) ||
            i.Link is {} link && (!Text(link.Scheme,32) || link.Host is null || link.Host.Length>512 || link.Host.Any(char.IsControl) || link.Path is null || link.Path.Length>2048 || link.Path.Any(char.IsControl)) ||
            !Coord(i.X)||!Coord(i.Y)||!s.Areas.Any(a=>Contains(a,i.X,i.Y))) ||
            s.Items.Select(i=>i.Id).Distinct().Count()!=s.Items.Count)
            throw new InvalidDataException("桌面图标身份或坐标无效。");
    }
    private static bool Coord(int n)=>n is >= -16777216 and <=16777216;
    private static bool Text(string? s,int max)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=max&&!s.Any(char.IsControl);
    public static bool Contains(DesktopArea a,int x,int y)=>x>=a.Left&&x<a.Right&&y>=a.Top&&y<a.Bottom;
    public static bool Topology(DesktopScene a,DesktopScene b)
    {
        if(a.Identity!=b.Identity||a.SpacingX!=b.SpacingX||a.SpacingY!=b.SpacingY||a.Areas.Count!=b.Areas.Count)return false;
        foreach(var area in a.Areas)
        {
            var other=b.Areas.SingleOrDefault(i=>i.Id==area.Id);
            if(other is null||area.Left!=other.Left||area.Top!=other.Top||area.Right!=other.Right||area.Bottom!=other.Bottom||
                !Phase(area.GridOriginX,other.GridOriginX,a.OriginX,b.OriginX,a.SpacingX,area,other,a,b,true)||
                !Phase(area.GridOriginY,other.GridOriginY,a.OriginY,b.OriginY,a.SpacingY,area,other,a,b,false))return false;
        }
        return true;
    }
    private static bool Phase(int? first,int? second,int firstLegacy,int secondLegacy,int spacing,
        DesktopArea firstArea,DesktopArea secondArea,DesktopScene firstScene,DesktopScene secondScene,bool horizontal)
    {
        // Legacy snapshots did not observe a grid phase on an empty monitor. Its bounds,
        // identity and spacing still match; do not invent that phase from another monitor.
        if(first is null&&second is not null&&!firstScene.Items.Any(i=>Contains(firstArea,i.X,i.Y)))return true;
        if(second is null&&first is not null&&!secondScene.Items.Any(i=>Contains(secondArea,i.X,i.Y)))return true;
        // Old non-aligned desktops could have different phases on occupied monitors,
        // although old Capture kept only one global dominant phase. Reconstruct the
        // occupied legacy area's phase from its saved coordinates, not another screen.
        if(first is null&&second is not null)firstLegacy=LegacyPhase(firstScene,firstArea,spacing,horizontal);
        if(second is null&&first is not null)secondLegacy=LegacyPhase(secondScene,secondArea,spacing,horizontal);
        return DesktopGridGeometry.Mod(first??firstLegacy,spacing)==DesktopGridGeometry.Mod(second??secondLegacy,spacing);
    }
    private static int LegacyPhase(DesktopScene scene,DesktopArea area,int spacing,bool horizontal)
    {
        var anchor=horizontal?area.Left:area.Top;
        var local=scene.Items.Where(i=>Contains(area,i.X,i.Y))
            .Select(i=>DesktopGridGeometry.Mod((long)(horizontal?i.X:i.Y)-anchor,spacing))
            .GroupBy(i=>i).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).Select(g=>g.Key).First();
        return DesktopGridGeometry.Mod((long)anchor+local,spacing);
    }
    public static bool Same(DesktopScene a,DesktopScene b)=>Topology(a,b)&&a.AutoArrange==b.AutoArrange&&
        a.Items.Select(IdentityFields).OrderBy(i=>i.Id).SequenceEqual(b.Items.Select(IdentityFields).OrderBy(i=>i.Id));
    // Read-only hints are not Shell identity; older undo files did not contain them.
    public static bool ItemIdentity(DesktopItem a,DesktopItem b)=>IdentityFields(a) with{X=b.X,Y=b.Y}==IdentityFields(b);
    public static bool ItemPosition(DesktopItem a,DesktopItem b)=>a.X==b.X&&a.Y==b.Y&&ItemIdentity(a,b);
    private static DesktopItem IdentityFields(DesktopItem item)
    {
        var identity=item with{Executable=null,Link=null};
        if(!HasLocalFileIdentity(item))return identity;
        // Only the two known adapter corrections are compatible with pre-upgrade undo.
        // The full path, volume/file/creation identity, name and System flag still compare.
        var extension=Path.GetExtension(item.Target!);
        if(extension.Equals(".url",StringComparison.OrdinalIgnoreCase) && item.Kind=="unknown" && item.TargetKind=="unknown")
            return identity with{Kind="web",TargetKind="web"};
        if(extension.Equals(".zip",StringComparison.OrdinalIgnoreCase) && item.Kind=="folder" && item.TargetKind=="folder")
            return identity with{Kind="document",TargetKind="document"};
        return identity;
    }
    private static bool HasLocalFileIdentity(DesktopItem item)
    {
        var target=item.Target;
        if(item.System || target is null || target.Length<3 || !char.IsAsciiLetter(target[0]) || target[1]!=':' || target[2]!='\\' ||
            target.Any(char.IsControl) || target.IndexOfAny(['"','*','?','|','<','>'])>=0 || !item.Id.StartsWith(target+"|",StringComparison.Ordinal))return false;
        var file=item.Id.AsSpan(target.Length+1);
        if(file.Length!=42 || file[8]!=':' || file[25]!=':')return false;
        for(int n=0;n<file.Length;n++)if(n!=8&&n!=25&&!char.IsAsciiHexDigit(file[n]))return false;
        return true;
    }
    public static bool Near(DesktopScene s,int x,int y,int xx,int yy)=>Math.Abs((long)x-xx)<s.SpacingX&&Math.Abs((long)y-yy)<s.SpacingY;
}
