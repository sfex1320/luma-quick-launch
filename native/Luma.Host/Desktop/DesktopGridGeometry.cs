namespace Luma.Host.Desktop;

internal static class DesktopGridGeometry
{
    internal static DesktopScene Resolve(DesktopScene scene, bool snap)
    {
        DesktopSceneChecks.Validate(scene);
        var rows=scene.Areas.Select(area=>new
        {
            Area=area,Items=scene.Items.Where(i=>DesktopSceneChecks.Contains(area,i.X,i.Y)).ToArray()
        }).ToArray();
        // Observe phases relative to each monitor's work rectangle. A monitor width
        // need not be divisible by GetSpacing. Never combine absolute residues across screens.
        var observed=rows.Where(r=>r.Items.Length!=0).Select(r=>new
        {
            r.Area,Count=r.Items.Length,
            X=Dominant(r.Items.Select(i=>Mod((long)i.X-r.Area.Left,scene.SpacingX)),snap),
            Y=Dominant(r.Items.Select(i=>Mod((long)i.Y-r.Area.Top,scene.SpacingY)),snap)
        }).ToArray();
        bool empty=rows.Any(r=>r.Items.Length==0);
        if(snap&&empty&&(observed.Select(r=>r.X).Distinct().Count()>1||observed.Select(r=>r.Y).Distinct().Count()>1))
            throw new NotSupportedException("空屏幕的网格偏移无法从当前屏幕一致确定，未计算布局。");
        int Local(bool x)=>observed.GroupBy(r=>x?r.X:r.Y).OrderByDescending(g=>g.Sum(r=>r.Count)).ThenBy(g=>g.Key).Select(g=>g.Key).FirstOrDefault();
        var areas=rows.Select(r=>
        {
            var known=observed.SingleOrDefault(o=>o.Area.Id==r.Area.Id);
            return r.Area with
            {
                GridOriginX=Mod((long)r.Area.Left+(known?.X??Local(true)),scene.SpacingX),
                GridOriginY=Mod((long)r.Area.Top+(known?.Y??Local(false)),scene.SpacingY)
            };
        }).ToArray();
        // Keep legacy scalar fields for old serialized snapshots. New comparisons and plans
        // use the explicit per-monitor phases, so moving a population cannot change topology.
        return scene with {Areas=areas,OriginX=Dominant(scene.Items.Select(i=>Mod(i.X,scene.SpacingX)),false),
            OriginY=Dominant(scene.Items.Select(i=>Mod(i.Y,scene.SpacingY)),false)};
    }
    private static int Dominant(IEnumerable<int> values,bool snap)
    {
        var groups=values.GroupBy(x=>x).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key).ToArray();
        if(snap&&groups.Length>1)throw new NotSupportedException("同一屏幕的桌面网格偏移不一致，未计算布局。");
        return groups.Length==0?0:groups[0].Key;
    }
    internal static int Mod(long value,int spacing)=>(int)((value%spacing+spacing)%spacing);
}
