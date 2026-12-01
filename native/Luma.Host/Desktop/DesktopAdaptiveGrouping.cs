using System.IO;

namespace Luma.Host.Desktop;

public sealed record DesktopGroup(string Id, string Name, int Count);
public sealed record DesktopGrouping(IReadOnlyList<DesktopGroup> Groups, IReadOnlyDictionary<string, string> Assignments);

/// <summary>Pure global grouping; geometry is handled separately and never changes membership.</summary>
public static class DesktopAdaptiveGrouping
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["design"] = "设计创作", ["coding"] = "开发编程", ["office"] = "办公学习", ["communication"] = "沟通协作",
        ["browsers"] = "网页浏览", ["games"] = "游戏娱乐", ["media"] = "影音媒体", ["utilities"] = "实用工具",
        ["apps"] = "其他软件", ["folders"] = "文件夹", ["documents"] = "文件资料", ["other"] = "其他项目"
    };

    public static void ValidateCount(int categoryCount)
    {
        if (categoryCount is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(categoryCount), "桌面分类数量必须为 1–12。");
    }

    public static DesktopGrouping Assign(IReadOnlyList<DesktopItem> items, int categoryCount = 6,
        IReadOnlyDictionary<string, string>? overrides = null, bool automatic = false)
    {
        ValidateCount(categoryCount);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > 4096 || items.Any(i => i is null) || items.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() != items.Count)
            throw new ArgumentException("桌面项目数量或身份无效。", nameof(items));
        var movable = items.Where(i => !i.System).ToArray();
        if (automatic)
        {
            var described=movable.Select(i=>
            {
                var match=DesktopClassifier.Describe(i);
                if(overrides?.TryGetValue(i.Id,out var category)==true && Names.TryGetValue(category,out var name))
                    return (Item:i,Id:"override-"+category,Name:name);
                return (Item:i,Id:match.PurposeId,Name:match.PurposeName);
            }).GroupBy(x=>x.Id,StringComparer.Ordinal).OrderBy(g=>g.Key,StringComparer.Ordinal).ToArray();
            return new(described.Select(g=>new DesktopGroup(g.Key,g.First().Name,g.Count())).ToArray(),
                described.SelectMany(g=>g.Select(x=>(x.Item.Id,Group:g.Key))).ToDictionary(x=>x.Id,x=>x.Group,StringComparer.Ordinal));
        }
        var desired = Math.Min(categoryCount, movable.Length);
        var groups = DesktopClassifier.Categories.Select(c => new Bucket(c, Names[c],
            movable.Where(i => DesktopClassifier.Classify(i, overrides) == c).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray(), [c]))
            .Where(g => g.Items.Length != 0).ToList();
        while (groups.Count > desired)
        {
            var pair = (from a in Enumerable.Range(0, groups.Count)
                        from b in Enumerable.Range(a + 1, groups.Count - a - 1)
                        select new { A = a, B = b, Cost = MergeCost(groups[a], groups[b]), Size = groups[a].Items.Length + groups[b].Items.Length,
                            Key = groups[a].Id + "+" + groups[b].Id })
                .OrderBy(p => p.Cost).ThenBy(p => p.Size).ThenBy(p => p.Key, StringComparer.Ordinal).First();
            var first = groups[pair.A]; var second = groups[pair.B];
            var categories = first.Categories.Concat(second.Categories).OrderBy(Rank).ToArray();
            groups[pair.A] = new(string.Join("+", categories), string.Join(" / ", categories.Select(c => Names[c])),
                Order(first.Items.Concat(second.Items)), categories);
            groups.RemoveAt(pair.B);
        }
        while (groups.Count < desired)
        {
            var source = groups.Where(g => g.Items.Length > 1).OrderByDescending(g => g.Items.Length)
                .ThenBy(g => Rank(g.Categories[0])).ThenBy(g => g.Id, StringComparer.Ordinal).First();
            var halves = Split(source, overrides);
            groups.Remove(source);
            groups.Add(new(source.Id + "/1", source.Name + " · 1", halves.First, source.Categories));
            groups.Add(new(source.Id + "/2", source.Name + " · 2", halves.Second, source.Categories));
        }
        groups = groups.OrderBy(g => Rank(g.Categories[0])).ThenBy(g => g.Id, StringComparer.Ordinal).ToList();
        return new(groups.Select(g => new DesktopGroup(g.Id, desired == 1 ? "全部项目" : g.Name, g.Items.Length)).ToArray(),
            groups.SelectMany(g => g.Items.Select(i => (i.Id, Group: g.Id))).ToDictionary(p => p.Id, p => p.Group, StringComparer.Ordinal));
    }

    private static (DesktopItem[] First, DesktopItem[] Second) Split(Bucket source, IReadOnlyDictionary<string, string>? overrides)
    {
        // Keep semantic categories, then file subtypes or executable families together whenever possible.
        var parts = source.Items.GroupBy(i => DesktopClassifier.Classify(i, overrides), StringComparer.Ordinal).ToArray();
        if (parts.Length == 1) parts = source.Items.GroupBy(Subtype, StringComparer.Ordinal).ToArray();
        if (parts.Length == 1)
        {
            var sorted = Order(source.Items); var cut = (sorted.Length + 1) / 2;
            return (sorted[..cut], sorted[cut..]);
        }
        var ordered = parts.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
        var left = new List<DesktopItem>(); var right = new List<DesktopItem>();
        foreach (var part in ordered)
        {
            if (left.Count <= right.Count) left.AddRange(part); else right.AddRange(part);
        }
        return (Order(left), Order(right));
    }

    private static string Subtype(DesktopItem item)
    {
        var kind = item.Kind == "shortcut" ? item.TargetKind : item.Kind;
        if (kind == "app")
        {
            var identity = item.Executable?.OriginalFilename ?? item.Executable?.ProductName ?? (item.Target is null ? "" : Path.GetFileNameWithoutExtension(item.Target));
            if (string.IsNullOrWhiteSpace(identity) || identity.Length > 512 || identity.Any(char.IsControl)) return "app";
            return identity.Trim().ToLowerInvariant();
        }
        if (kind != "document") return kind ?? "unknown";
        return Path.GetExtension(item.Target ?? item.Name).ToLowerInvariant() switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg" or ".psd" or ".ai" => "image",
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".mp3" or ".wav" or ".flac" => "media",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "archive",
            ".doc" or ".docx" or ".pdf" or ".txt" or ".md" or ".rtf" => "text",
            ".xls" or ".xlsx" or ".csv" => "table",
            ".ppt" or ".pptx" => "presentation",
            var extension => extension
        };
    }

    private static int Rank(string category) => DesktopClassifier.Categories.ToList().IndexOf(category);
    private static int Family(string category) => category switch
    {
        "design" or "coding" => 0,
        "office" or "communication" => 1,
        "browsers" or "utilities" or "apps" => 2,
        "games" or "media" => 3,
        _ => 4
    };
    private static int MergeCost(Bucket a, Bucket b) => a.Categories.SelectMany(_ => b.Categories,
        (x, y) => Family(x) == Family(y) ? 0 : Family(x) is 0 or 1 && Family(y) is 0 or 1 ? 2 : 10).Sum();
    private static DesktopItem[] Order(IEnumerable<DesktopItem> items) => items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();
    private sealed record Bucket(string Id, string Name, DesktopItem[] Items, string[] Categories);
}
