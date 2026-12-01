using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopCrossScreenTests
{
    [Fact]
    public void DefaultKeepsEachItemOnItsOriginalScreen()
    {
        var scene = Scene([new("left", -30, 0, 0, 30), new("right", 0, 0, 50, 30)],
            [Item("left", "folder", -20, 0), Item("right", "folder", 10, 0)]);
        var legacy = DesktopLayoutPlanner.Plan(scene);
        var explicitDefault = Plan(scene, false);
        Assert.Equal(legacy.Placements, explicitDefault.Placements);
        Assert.Equal(legacy.Regions, explicitDefault.Regions);
        Assert.True(legacy.Placements.Single(p => p.Id == "left").X < 0);
        Assert.True(legacy.Placements.Single(p => p.Id == "right").X >= 0);
    }

    [Fact]
    public void SpareScreenIsUsedOnlyWhenCrossScreenIsEnabled()
    {
        var scene = Scene([new("main", 0, 0, 20, 20), new("spare", 20, 0, 70, 20)], Items("f", "folder", 5));
        Assert.Throws<InvalidOperationException>(() => DesktopLayoutPlanner.Plan(scene));
        var plan = Plan(scene);
        Assert.Equal("spare", Assert.Single(plan.Regions).AreaId);
        Valid(scene, plan);
    }

    [Fact]
    public void WholePurposeGroupMovesTogetherEvenWhenOriginallyOnBothScreens()
    {
        var scene = Scene([new("a", 0, 0, 20, 20), new("b", 20, 0, 70, 30)],
            [Item("1", "folder", 0, 0), Item("2", "folder", 20, 0), Item("3", "folder", 30, 0)]);
        Assert.Single(Plan(scene).Regions);
        Valid(scene, Plan(scene));
    }

    [Fact]
    public void OversizedGroupSplitsByStableNameAndIdentityOrder()
    {
        var scene = Scene([new("a", 0, 0, 20, 20), new("b", 20, 0, 40, 20)],
            Items("f", "folder", 7).Reverse().ToArray());
        var first = Plan(scene);
        var second = Plan(scene with { Items = scene.Items.Reverse().ToArray(), Areas = scene.Areas.Reverse().ToArray() });
        Assert.Equal(2, first.Regions.Count);
        Assert.Equal(first.Placements, second.Placements);
        Assert.Equal(first.Regions, second.Regions);
        var organized = scene with { Items = scene.Items.Select(i => i with
        {
            X = first.Placements.Single(p => p.Id == i.Id).X,
            Y = first.Placements.Single(p => p.Id == i.Id).Y
        }).ToArray() };
        Assert.Equal(first.Placements, Plan(organized).Placements);
        Assert.Equal(Enumerable.Range(0, 7).Select(i => "f" + i), first.Placements.Select(p => p.Id));
        Valid(scene, first);
    }

    [Fact]
    public void ReservedSystemIconAndItsPerimeterStayFreeAcrossScreens()
    {
        var scene = Scene([new("a", 0, 0, 30, 30), new("b", 30, 0, 70, 30)],
            Items("f", "folder", 5).Append(Item("system", "unknown", 10, 10) with { System = true }).ToArray());
        var plan = Plan(scene);
        Assert.Equal("b", Assert.Single(plan.Regions).AreaId);
        Assert.DoesNotContain(plan.Placements, p => p.Id == "system");
        Valid(scene, plan);
        Assert.Equal((10, 10), (scene.Items[^1].X, scene.Items[^1].Y));
    }

    [Theory]
    [InlineData(-57, -33, -7, 47, 13, 47, 53, 107)]
    [InlineData(3, -93, 43, -13, -47, 7, 3, 107)]
    public void NegativeAndVerticalMixedWorkAreasUseShellGridCoordinates(int l1, int t1, int r1, int b1,
        int l2, int t2, int r2, int b2)
    {
        var scene = new DesktopScene("scene", 10, 20, 3, 7,
            [new("first", l1, t1, r1, b1), new("second", l2, t2, r2, b2)],
            Items("f", "folder", 7, l1, t1), false);
        var plan = Plan(scene);
        Valid(scene, plan);
        Assert.All(plan.Placements, p => { Assert.Equal(0, (p.X - 3) % 10); Assert.Equal(0, (p.Y - 7) % 20); });
    }

    [Fact]
    public void GroupsLeaveAWholeCellBetweenRegionsOnEachScreen()
    {
        var scene = Scene([new("a", 0, 0, 70, 40), new("b", 70, 0, 110, 40)],
            Items("f", "folder", 4).Concat(Items("d", "document", 4)).Concat(Items("u", "unknown", 2)).ToArray());
        Valid(scene, Plan(scene));
    }

    [Fact]
    public void SearchBacktracksScreenAssignmentsInsteadOfSplittingAFeasibleWholeGroup()
    {
        // 6 cannot share an eight-cell row with another group. 4+gap+3 fits the other row.
        // Trying the four-cell group on the ten-cell row first would strand six+three.
        var scene = Scene([new("small", 0, 0, 80, 10), new("large", 80, 0, 180, 10)],
            Items("f", "folder", 4).Concat(Items("d", "document", 6)).Concat(Items("u", "unknown", 3)).ToArray());
        var plan = Plan(scene);
        Assert.Equal(3, plan.Regions.Count);
        Valid(scene, plan);
    }

    [Fact]
    public void SearchBacktracksRectangleShapesWhenSquarePackingWouldFail()
    {
        var scene = Scene([new("a", 0, 0, 30, 40), new("b", 30, 0, 40, 10)],
            Items("f", "folder", 4).Concat(Items("d", "document", 4)).ToArray());
        var plan = Plan(scene);
        Assert.Equal(2, plan.Regions.Count);
        Assert.All(plan.Regions, r => { Assert.Equal("a", r.AreaId); Assert.Equal(1, r.Columns); Assert.Equal(4, r.Rows); });
        Valid(scene, plan);
    }

    [Fact]
    public void CommonRowCapacityCombinationsKeepEveryFeasibleGroupWhole()
    {
        // Independent bin-capacity oracle: each occupied row costs the item count
        // plus one intervening cell per additional group.
        for (var a = 1; a <= 4; a++)
        for (var b = 1; b <= 4; b++)
        for (var c = 1; c <= 4; c++)
        {
            var counts = new[] { a, b, c };
            var feasible = Enumerable.Range(0, 8).Any(mask =>
            {
                var left = counts.Where((_, n) => (mask & (1 << n)) == 0).ToArray();
                var right = counts.Where((_, n) => (mask & (1 << n)) != 0).ToArray();
                return left.Sum() + Math.Max(0, left.Length - 1) <= 7 && right.Sum() + Math.Max(0, right.Length - 1) <= 5;
            });
            if (!feasible) continue;
            var scene = Scene([new("a", 0, 0, 70, 10), new("b", 70, 0, 120, 10)],
                Items("f", "folder", a).Concat(Items("d", "document", b)).Concat(Items("u", "unknown", c)).ToArray());
            var plan = Plan(scene);
            Assert.Equal(3, plan.Regions.Count);
            Valid(scene, plan);
        }
    }

    [Fact]
    public void SplittingCanRecoverCapacityAfterWholeAssignmentFails()
    {
        // Six cannot fit on a five-cell row. Split five+one, then two+gap+one
        // can share the other screen.
        var scene = Scene([new("a", 0, 0, 50, 10), new("b", 50, 0, 100, 10)],
            Items("f", "folder", 6).Concat(Items("d", "document", 2)).ToArray());
        var plan = Plan(scene);
        Assert.Equal(8, plan.Placements.Count);
        Assert.True(plan.Regions.Count >= 3);
        Valid(scene, plan);
    }

    [Fact]
    public void LocallyFittingGroupSplitsWhenAllWholeContinuationsFail()
    {
        // A can hold four whole, but doing so strands the other two groups.
        // B has two separated two-cell rows around its fixed system icon.
        var system = Item("system", "unknown", 50, 20) with { System = true };
        var scene = Scene([new("a", 0, 0, 50, 10), new("b", 50, 0, 70, 50)],
            Items("f", "folder", 4).Concat(Items("d", "document", 3)).Append(Item("u", "unknown")).Append(system).ToArray());
        var plan = Plan(scene);
        Assert.Equal(8, plan.Placements.Count);
        Assert.Equal(new[] { new DesktopRegion("folders", "b", 5, 0, 2, 1), new DesktopRegion("folders", "b", 5, 4, 2, 1) },
            plan.Regions.Where(r => r.Category == "folders"));
        Assert.Equal(new[] { new DesktopPlacement("f0", 50, 0), new DesktopPlacement("f1", 60, 0),
                new DesktopPlacement("f2", 50, 40), new DesktopPlacement("f3", 60, 40) },
            plan.Placements.Where(p => p.Id.StartsWith('f')));
        Assert.Equal("a", Assert.Single(plan.Regions, r => r.Category == "documents").AreaId);
        Assert.Equal("a", Assert.Single(plan.Regions, r => r.Category == "other").AreaId);
        Assert.DoesNotContain(plan.Placements, p => p.Id == system.Id);
        Assert.Equal((50, 20), (scene.Items[^1].X, scene.Items[^1].Y));
        Assert.Equal(plan.Placements, Plan(scene with { Items = scene.Items.Reverse().ToArray() }).Placements);
        Valid(scene, plan);
    }

    [Fact]
    public void TotalCapacityAndGapFailuresNeverReturnPartialPlans()
    {
        var areas = new DesktopArea[] { new("a", 0, 0, 20, 20), new("b", 20, 0, 40, 20) };
        Assert.Throws<InvalidOperationException>(() => Plan(Scene(areas, Items("f", "folder", 9))));
        Assert.Throws<InvalidOperationException>(() => Plan(Scene(areas,
            [Item("f", "folder"), Item("d", "document"), Item("u", "unknown")])));
    }

    [Fact]
    public void ExhaustedWholeSearchThrowsInsteadOfTreatingBudgetAsProofForSplitting()
    {
        // Twelve singleton groups need 23 cells with gaps; twenty cells are insufficient.
        // Ordered assignments have many equivalent permutations, so this exercises the
        // shared search cutoff rather than an immediate raw item-capacity rejection.
        var scene = Scene([new("a", 0, 0, 200, 10)], Items("f", "folder", 12));
        var error = Assert.Throws<InvalidOperationException>(() => Plan(scene, categoryCount: 12));
        Assert.Contains("安全上限", error.Message);
    }

    [Fact]
    public void EmptyAndSystemOnlyScenesHaveNoMovableRegions()
    {
        var areas = new DesktopArea[] { new("a", 0, 0, 30, 30), new("b", 30, 0, 60, 30) };
        Assert.Empty(Plan(Scene(areas, [])).Placements);
        Assert.Empty(Plan(Scene(areas, [Item("s", "unknown") with { System = true }])).Regions);
    }

    [Fact]
    public void AutomaticGroupingDoesNotUseTheManualOneGroupLimit()
    {
        var scene = Scene([new("a", 0, 0, 50, 30), new("b", 50, 0, 100, 30)],
            [Item("f", "folder"), Item("d", "document")]);
        var plan = Plan(scene, categoryCount: 1, automatic: true);
        Assert.Equal(2, plan.Regions.Count);
        Valid(scene, plan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SideBySideMonitorsUseIndependentAbsoluteGridPhases(bool cross)
    {
        // 3,840 is not divisible by 112. The same local offset of 56 therefore
        // has absolute residues 56 on the first screen and 88 on the second.
        var scene = new DesktopScene("phases", 112, 112, 88, 56,
            [new("left", 0, 0, 3840, 224, GridOriginX: 56, GridOriginY: 56),
             new("right", 3840, 0, 7680, 224, GridOriginX: 88, GridOriginY: 56)],
            [Item("a", "folder", 56, 56), Item("b", "folder", 3896, 56)], false);
        var plan = Plan(scene, cross);
        Assert.Equal(new DesktopPlacement("a", 56, 56), plan.Placements.Single(p => p.Id == "a"));
        Assert.Equal(new DesktopPlacement("b", cross ? 168 : 3896, 56), plan.Placements.Single(p => p.Id == "b"));
        Assert.Equal(plan.Placements, Plan(scene with { OriginX = 3, OriginY = 17 }, cross).Placements);
        Assert.Equal(plan.Regions, Plan(scene with { OriginX = 3, OriginY = 17 }, cross).Regions);
        Valid(scene, plan);
    }

    [Fact]
    public void NegativeMonitorUsesItsOwnPhaseRatherThanThePositiveMonitorPhase()
    {
        var scene = new DesktopScene("negative-phases", 112, 96, 56, 48,
            [new("negative", -3840, 0, 0, 288, GridOriginX: 24, GridOriginY: 48),
             new("positive", 0, 0, 3840, 288, GridOriginX: 56, GridOriginY: 48)],
            [Item("a", "folder", -3784, 48), Item("b", "folder", 56, 48)], false);
        var plan = Plan(scene, false);
        Assert.Equal(new DesktopPlacement("a", -3784, 48), plan.Placements.Single(p => p.Id == "a"));
        Assert.Equal(new DesktopPlacement("b", 56, 48), plan.Placements.Single(p => p.Id == "b"));
        Valid(scene, plan);
    }

    [Fact]
    public void VerticallyStackedMonitorsUseIndependentVerticalPhases()
    {
        var scene = new DesktopScene("vertical-phases", 112, 96, 56, 48,
            [new("top", 0, -2160, 3840, 0, GridOriginX: 56, GridOriginY: 0),
             new("bottom", 0, 0, 3840, 2160, GridOriginX: 56, GridOriginY: 48)],
            [Item("a", "folder", 56, -2112), Item("b", "folder", 56, 48)], false);
        var plan = Plan(scene, false);
        Assert.Equal(new DesktopPlacement("a", 56, -2112), plan.Placements.Single(p => p.Id == "a"));
        Assert.Equal(new DesktopPlacement("b", 56, 48), plan.Placements.Single(p => p.Id == "b"));
        Valid(scene, plan);
    }

    [Fact]
    public void SystemReservationsUseTheContainingMonitorsPhase()
    {
        var scene = new DesktopScene("reserved-phases", 112, 112, 88, 56,
            [new("main", 0, 0, 560, 560, GridOriginX: 56, GridOriginY: 56)],
            [Item("system", "unknown", 280, 56) with { System = true }, Item("a", "folder", 56, 56)], false);
        var plan = Plan(scene);
        Assert.Equal(new DesktopPlacement("a", 56, 56), Assert.Single(plan.Placements));
        Assert.DoesNotContain(plan.Placements, p => p.Id == "system");
        Valid(scene, plan);
    }

    [Fact]
    public void MissingPhaseAxisFallsBackToTheLegacySceneOrigin()
    {
        var scene = new DesktopScene("partial-phases", 112, 96, 88, 7,
            [new("main", 0, 0, 560, 288, GridOriginX: 56)], [Item("a", "folder", 56, 7)], false);
        Assert.Equal(new DesktopPlacement("a", 56, 7), Assert.Single(Plan(scene, false).Placements));
    }

    [Theory]
    [InlineData(16777217, 0)]
    [InlineData(0, -16777217)]
    public void InvalidPerMonitorOriginsAreRejectedBeforeSearch(int originX, int originY)
    {
        var scene = Scene([new("main", 0, 0, 30, 30, GridOriginX: originX, GridOriginY: originY)], [Item("a", "folder")]);
        Assert.Throws<ArgumentException>(() => Plan(scene));
    }

    private static DesktopPlan Plan(DesktopScene scene, bool allowCrossScreen = true, int? categoryCount = null, bool automatic = false)
        => DesktopLayoutPlanner.Plan(scene, categoryCount: categoryCount, allowCrossScreen: allowCrossScreen, automatic: automatic);

    private static void Valid(DesktopScene scene, DesktopPlan plan)
    {
        var movable = scene.Items.Where(i => !i.System).Select(i => i.Id).OrderBy(i => i).ToArray();
        Assert.Equal(movable, plan.Placements.Select(p => p.Id).OrderBy(i => i));
        Assert.Equal(plan.Placements.Count, plan.Placements.Select(p => (p.X, p.Y)).Distinct().Count());
        foreach (var p in plan.Placements)
        {
            var area = Assert.Single(scene.Areas, a => p.X >= a.Left && p.Y >= a.Top && p.X + scene.SpacingX <= a.Right && p.Y + scene.SpacingY <= a.Bottom);
            Assert.Equal(0, ((long)p.X - (area.GridOriginX ?? scene.OriginX)) % scene.SpacingX);
            Assert.Equal(0, ((long)p.Y - (area.GridOriginY ?? scene.OriginY)) % scene.SpacingY);
            foreach (var s in scene.Items.Where(i => i.System))
                Assert.True(Math.Abs((long)p.X - s.X) >= 2L * scene.SpacingX || Math.Abs((long)p.Y - s.Y) >= 2L * scene.SpacingY);
        }
        foreach (var a in plan.Regions)
        foreach (var b in plan.Regions.Where(b => b != a && b.AreaId == a.AreaId))
            Assert.True(a.Left >= b.Left + b.Columns + 1 || b.Left >= a.Left + a.Columns + 1 ||
                a.Top >= b.Top + b.Rows + 1 || b.Top >= a.Top + a.Rows + 1);
    }

    private static DesktopItem Item(string id, string kind, int x = 0, int y = 0) => new(id, id, kind, null, x, y);
    private static DesktopItem[] Items(string prefix, string kind, int count, int x = 0, int y = 0) =>
        Enumerable.Range(0, count).Select(i => Item(prefix + i, kind, x, y)).ToArray();
    private static DesktopScene Scene(DesktopArea[] areas, DesktopItem[] items) => new("scene", 10, 10, 0, 0, areas, items, false);
}
