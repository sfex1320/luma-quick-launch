namespace Luma.Host.Desktop;

public static class DesktopLayoutPlanner
{
    private const int MaxAreas = 16;
    private const int MaxItems = 4096;
    private const int MaxCells = 65536;
    private const int MaxSearchCandidates = 2_000_000;
    private const int MaxCoordinate = 16_777_216;

    public static DesktopPlan Plan(DesktopScene scene, IReadOnlyDictionary<string, string>? overrides = null, int? categoryCount = null,
        bool allowCrossScreen = false, bool automatic = false)
    {
        if (categoryCount.HasValue) DesktopAdaptiveGrouping.ValidateCount(categoryCount.Value);
        Validate(scene);
        var grouping = categoryCount.HasValue || automatic
            ? DesktopAdaptiveGrouping.Assign(scene.Items, categoryCount ?? 6, overrides, automatic) : null;
        var groupIds = grouping?.Groups.Select(g => g.Id).ToArray() ?? DesktopClassifier.Categories.ToArray();
        var areas = scene.Areas.OrderBy(a => a.Top).ThenBy(a => a.Left).ThenBy(a => a.Id, StringComparer.Ordinal).ToArray();
        var grids = areas.Select(a => GridFor(scene, a)).ToArray();
        if (grids.Any(g => g.Columns > MaxCells || g.Rows > MaxCells) ||
            grids.Sum(g => (long)g.Columns * g.Rows) > MaxCells)
            throw new ArgumentException("桌面网格范围过大，请重新读取桌面。", nameof(scene));
        var placements = new List<DesktopPlacement>();
        var regions = new List<DesktopRegion>();
        var remainingSearch = new SearchBudget(automatic || allowCrossScreen);

        if (allowCrossScreen)
        {
            var groups = groupIds.Select(c => new Group(c, Ordered(scene.Items.Where(i => !i.System &&
                (grouping is null ? DesktopClassifier.Classify(i, overrides) : grouping.Assignments[i.Id]) == c))))
                .Where(g => g.Items.Length != 0).OrderByDescending(g => g.Items.Length)
                .ThenBy(g => Array.IndexOf(groupIds, g.Category)).ToArray();
            var reserved = grids.Select(g => ReservedPrefix(scene, g)).ToArray();
            var free = grids.Select((g, i) => (long)g.Columns * g.Rows - CountReserved(reserved[i], 0, 0, g.Columns, g.Rows)).ToArray();
            if (groups.Sum(g => g.Items.Length) > free.Sum()) throw CapacityError("全部");
            // Exhaust the whole-group search before allowing fragments. A budget exception
            // propagates: it is not evidence that no complete allocation exists.
            var chosen = SearchAcross(grids, groups, reserved, remainingSearch, false)
                ?? SearchAcross(grids, groups, reserved, remainingSearch, true)
                ?? throw CapacityError("全部");
            foreach (var part in chosen.OrderBy(p => Array.IndexOf(groupIds, groups[p.GroupIndex].Category)).ThenBy(p => p.Offset))
                Append(scene, grids[part.GridIndex], groups[part.GroupIndex], part.Rect, part.Offset, part.Count, placements, regions);
            return new(placements.AsReadOnly(), regions.AsReadOnly());
        }

        foreach (var grid in grids)
        {
            var items = scene.Items.Where(i => Contains(grid.Area, i.X, i.Y)).ToArray();
            var groups = groupIds.Select(c => new Group(c, items
                .Where(i => !i.System && (grouping is null ? DesktopClassifier.Classify(i, overrides) : grouping.Assignments[i.Id]) == c)
                .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Name, StringComparer.Ordinal)
                .ThenBy(i => i.Id, StringComparer.Ordinal).ToArray())).Where(g => g.Items.Length != 0).ToArray();
            if (groups.Length == 0) continue;
            var reserved = ReservedPrefix(scene, grid);
            var free = (long)grid.Columns * grid.Rows - CountReserved(reserved, 0, 0, grid.Columns, grid.Rows);
            if (groups.Sum(g => g.Items.Length) > free) throw CapacityError(grid.Area.Id);
            var chosen = new Rectangle[groups.Length];
            if (!Search(grid, groups, reserved, chosen, remainingSearch)) throw CapacityError(grid.Area.Id);
            for (var n = 0; n < groups.Length; n++)
            {
                var rect = chosen[n];
                var left = grid.Left + rect.Left;
                var top = grid.Top + rect.Top;
                regions.Add(new(groups[n].Category, grid.Area.Id, left, top, rect.Columns, rect.Rows));
                for (var i = 0; i < groups[n].Items.Length; i++)
                    placements.Add(new(groups[n].Items[i].Id,
                        checked((int)(grid.OriginX + (long)(left + i % rect.Columns) * scene.SpacingX)),
                        checked((int)(grid.OriginY + (long)(top + i / rect.Columns) * scene.SpacingY))));
            }
        }
        return new(placements.AsReadOnly(), regions.AsReadOnly());
    }

    private static DesktopItem[] Ordered(IEnumerable<DesktopItem> items) => items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();

    private static void Append(DesktopScene scene, Grid grid, Group group, Rectangle rect, int offset, int count,
        List<DesktopPlacement> placements, List<DesktopRegion> regions)
    {
        var left = grid.Left + rect.Left;
        var top = grid.Top + rect.Top;
        regions.Add(new(group.Category, grid.Area.Id, left, top, rect.Columns, rect.Rows));
        for (var i = 0; i < count; i++)
            placements.Add(new(group.Items[offset + i].Id,
                checked((int)(grid.OriginX + (long)(left + i % rect.Columns) * scene.SpacingX)),
                checked((int)(grid.OriginY + (long)(top + i / rect.Columns) * scene.SpacingY))));
    }

    private static bool Search(Grid grid, Group[] groups, int[,] reserved, Rectangle[] chosen, SearchBudget budget)
    {
        // Automatic grouping may contain thousands of groups; explicit frames avoid
        // making the CLR stack depth depend on the number of desktop items.
        var frames = new Stack<IEnumerator<Rectangle>>();
        frames.Push(Candidates(grid, groups[0].Items.Length, reserved, chosen, 0, budget).GetEnumerator());
        try
        {
            while (frames.Count != 0)
            {
                var index = frames.Count - 1;
                var frame = frames.Peek();
                if (!frame.MoveNext()) { frame.Dispose(); frames.Pop(); continue; }
                chosen[index] = frame.Current;
                if (index + 1 == groups.Length) return true;
                frames.Push(Candidates(grid, groups[index + 1].Items.Length, reserved, chosen, index + 1, budget).GetEnumerator());
            }
            return false;
        }
        finally { foreach (var frame in frames) frame.Dispose(); }
    }

    private static IEnumerable<Rectangle> Candidates(Grid grid, int count, int[,] reserved, Rectangle[] chosen, int index, SearchBudget budget)
    {
        foreach (var next in Rectangles(grid, count, reserved, budget))
        {
            var conflict = false;
            for (var i = 0; i < index; i++)
            {
                budget.Compare();
                if (!Separated(next, chosen[i])) { conflict = true; break; }
            }
            if (!conflict) yield return next;
        }
    }

    private static IEnumerable<Rectangle> Rectangles(Grid grid, int count, int[,] reserved, SearchBudget budget)
    {
        if (count > (long)grid.Columns * grid.Rows) yield break;
        // Every admissible minimal-height width is tried; larger empty rectangles cannot create a solution.
        var shapes = Enumerable.Range(1, Math.Min(grid.Columns, count))
            .Select(w => (Columns: w, Rows: (count + w - 1) / w)).Where(s => s.Rows <= grid.Rows)
            .OrderBy(s => s.Columns * s.Rows - count).ThenBy(s => Math.Abs(s.Columns - s.Rows))
            .ThenByDescending(s => s.Columns).ToArray();
        for (var y = 0; y < grid.Rows; y++)
        for (var x = 0; x < grid.Columns; x++)
        foreach (var shape in shapes)
        {
            budget.Spend();
            if (x + shape.Columns > grid.Columns || y + shape.Rows > grid.Rows) continue;
            if (CountReserved(reserved, x, y, shape.Columns, shape.Rows) != 0) continue;
            yield return new Rectangle(x, y, shape.Columns, shape.Rows);
        }
    }

    private static Fragment[]? SearchAcross(Grid[] grids, Group[] groups, int[][,] reserved, SearchBudget budget, bool allowSplits)
    {
        if (groups.Length == 0) return [];
        var chosen = new List<Fragment>();
        var frames = new Stack<IEnumerator<Fragment>>();
        frames.Push(Fragments(grids, groups, reserved, chosen, 0, 0, budget, allowSplits).GetEnumerator());
        try
        {
            while (frames.Count != 0)
            {
                var frame = frames.Peek();
                if (!frame.MoveNext())
                {
                    frame.Dispose(); frames.Pop();
                    if (chosen.Count != 0) chosen.RemoveAt(chosen.Count - 1);
                    continue;
                }
                var next = frame.Current;
                chosen.Add(next);
                var offset = next.Offset + next.Count;
                var index = next.GroupIndex;
                if (offset == groups[index].Items.Length) { index++; offset = 0; }
                if (index == groups.Length) return chosen.ToArray();
                frames.Push(Fragments(grids, groups, reserved, chosen, index, offset, budget, allowSplits).GetEnumerator());
            }
            return null;
        }
        finally { foreach (var frame in frames) frame.Dispose(); }
    }

    private static IEnumerable<Fragment> Fragments(Grid[] grids, Group[] groups, int[][,] reserved, List<Fragment> chosen,
        int index, int offset, SearchBudget budget, bool allowSplits)
    {
        var remaining = groups[index].Items.Length - offset;
        foreach (var part in FragmentCandidates(grids, reserved, chosen, index, offset, remaining, budget))
            yield return part;
        // In the fallback pass, resuming here means every whole-placement
        // continuation failed. A local fit cannot rule out a globally needed split.
        // The initial whole-only pass still prevents splitting any whole-feasible plan.
        if (!allowSplits) yield break;
        var largest = grids.Max(g => (long)g.Columns * g.Rows);
        for (var count = (int)Math.Min(remaining - 1, largest); count > 0; count--)
        foreach (var part in FragmentCandidates(grids, reserved, chosen, index, offset, count, budget))
            yield return part;
    }

    private static IEnumerable<Fragment> FragmentCandidates(Grid[] grids, int[][,] reserved, List<Fragment> chosen,
        int index, int offset, int count, SearchBudget budget)
    {
        for (var n = 0; n < grids.Length; n++)
        foreach (var rect in Rectangles(grids[n], count, reserved[n], budget))
        {
            var conflict = false;
            foreach (var previous in chosen)
            {
                budget.Compare();
                if (previous.GridIndex == n && !Separated(rect, previous.Rect)) { conflict = true; break; }
            }
            if (!conflict) yield return new(index, offset, count, n, rect);
        }
    }

    private static bool Separated(Rectangle a, Rectangle b) =>
        a.Left >= b.Left + b.Columns + 1 || b.Left >= a.Left + a.Columns + 1 ||
        a.Top >= b.Top + b.Rows + 1 || b.Top >= a.Top + a.Rows + 1;

    private static int[,] ReservedPrefix(DesktopScene scene, Grid grid)
    {
        var prefix = new int[grid.Rows + 1, grid.Columns + 1];
        foreach (var item in scene.Items.Where(i => i.System))
        {
            var x = Floor((long)item.X - grid.OriginX, scene.SpacingX) - grid.Left;
            var y = Floor((long)item.Y - grid.OriginY, scene.SpacingY) - grid.Top;
            // Keep the system icon's containing cell and its one-cell perimeter free.
            for (var row = Math.Max(0, y - 1); row <= Math.Min(grid.Rows - 1, y + 1); row++)
            for (var col = Math.Max(0, x - 1); col <= Math.Min(grid.Columns - 1, x + 1); col++)
                prefix[row + 1, col + 1] = 1;
        }
        for (var y = 1; y <= grid.Rows; y++)
        for (var x = 1; x <= grid.Columns; x++)
            prefix[y, x] += prefix[y - 1, x] + prefix[y, x - 1] - prefix[y - 1, x - 1];
        return prefix;
    }

    private static int CountReserved(int[,] prefix, int x, int y, int columns, int rows) =>
        prefix[y + rows, x + columns] - prefix[y, x + columns] - prefix[y + rows, x] + prefix[y, x];

    private static Grid GridFor(DesktopScene scene, DesktopArea area)
    {
        var originX = area.GridOriginX ?? scene.OriginX;
        var originY = area.GridOriginY ?? scene.OriginY;
        var left = Ceiling((long)area.Left - originX, scene.SpacingX);
        var top = Ceiling((long)area.Top - originY, scene.SpacingY);
        var right = Floor((long)area.Right - originX, scene.SpacingX);
        var bottom = Floor((long)area.Bottom - originY, scene.SpacingY);
        return new(area, left, top, Math.Max(0, right - left), Math.Max(0, bottom - top), originX, originY);
    }

    private static int Floor(long value, int spacing) => checked((int)(value >= 0 ? value / spacing : -((-value + spacing - 1) / spacing)));
    private static int Ceiling(long value, int spacing) => -Floor(-value, spacing);
    private static bool Contains(DesktopArea area, int x, int y) => x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom;
    private static InvalidOperationException CapacityError(string areaId) => new($"屏幕 {areaId} 的桌面空间不足，无法保留分类分区及一格间隔。");

    private static void Validate(DesktopScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (!ValidText(scene.Identity, 2048) || scene.SpacingX is <= 0 or > 4096 || scene.SpacingY is <= 0 or > 4096 ||
            !ValidCoordinate(scene.OriginX) || !ValidCoordinate(scene.OriginY) ||
            scene.Areas is null || scene.Areas.Count is 0 or > MaxAreas || scene.Items is null || scene.Items.Count > MaxItems)
            throw new ArgumentException("桌面身份、网格或项目数量无效，请重新读取桌面。", nameof(scene));
        var areaIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in scene.Areas)
        {
            if (a is null || !ValidText(a.Id, 2048) || !areaIds.Add(a.Id) ||
                !ValidCoordinate(a.Left) || !ValidCoordinate(a.Top) || !ValidCoordinate(a.Right) || !ValidCoordinate(a.Bottom) ||
                (a.GridOriginX.HasValue && !ValidCoordinate(a.GridOriginX.Value)) ||
                (a.GridOriginY.HasValue && !ValidCoordinate(a.GridOriginY.Value)) ||
                a.Right <= a.Left || a.Bottom <= a.Top)
                throw new ArgumentException("屏幕工作区域无效，请重新读取桌面。", nameof(scene));
        }
        for (var i = 0; i < scene.Areas.Count; i++)
        for (var j = i + 1; j < scene.Areas.Count; j++)
        {
            var a = scene.Areas[i]; var b = scene.Areas[j];
            if (a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom)
                throw new ArgumentException("屏幕坐标关系不明确，请重新读取桌面。", nameof(scene));
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in scene.Items)
            if (i is null || !ValidText(i.Id, 2048) || !ids.Add(i.Id) || !ValidText(i.Name, 32768) ||
                !ValidText(i.Kind, 64) || (i.Target is not null && !ValidText(i.Target, 32768)) ||
                (i.TargetKind is not null && !ValidText(i.TargetKind, 64)) ||
                !ValidCoordinate(i.X) || !ValidCoordinate(i.Y) || !scene.Areas.Any(a => Contains(a, i.X, i.Y)))
                throw new ArgumentException("桌面图标身份或坐标无效，请重新读取桌面。", nameof(scene));
    }

    private static bool ValidText(string? value, int maxLength) => !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength && !value.Any(char.IsControl);
    private static bool ValidCoordinate(int value) => value is >= -MaxCoordinate and <= MaxCoordinate;
    private sealed record Group(string Category, DesktopItem[] Items);
    private sealed record Grid(DesktopArea Area, int Left, int Top, int Columns, int Rows, int OriginX, int OriginY);
    private readonly record struct Fragment(int GroupIndex, int Offset, int Count, int GridIndex, Rectangle Rect);
    private readonly record struct Rectangle(int Left, int Top, int Columns, int Rows);
    private sealed class SearchBudget(bool chargeComparisons)
    {
        private int remaining = MaxSearchCandidates;
        public void Compare() { if (chargeComparisons) Spend(); }
        public void Spend()
        {
            if (--remaining < 0)
                throw new InvalidOperationException("桌面布局计算达到安全上限，未生成定位计划。请减少分类分区后重试。");
        }
    }
}
