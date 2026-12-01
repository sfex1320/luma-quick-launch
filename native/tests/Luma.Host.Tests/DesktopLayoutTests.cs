using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopLayoutTests
{
    [Theory]
    [InlineData("shortcut", "Unrelated", @"C:\Apps\Photoshop.exe", "app", "design")]
    [InlineData("shortcut", "Unrelated", @"C:\Apps\Code.exe", "app", "coding")]
    [InlineData("shortcut", "Unrelated", @"C:\Apps\idea64.exe", "app", "coding")]
    [InlineData("shortcut", "Unrelated", @"C:\Apps\acad.exe", "app", "design")]
    [InlineData("shortcut", "VS Code notes", @"C:\Docs\notes.txt", "document", "documents")]
    [InlineData("shortcut", "Photoshop", @"C:\Folders\Photoshop", "folder", "folders")]
    [InlineData("app", "Visual Studio Code", null, null, "coding")]
    [InlineData("app", "MOMO 智能画布", null, null, "design")]
    [InlineData("document", "VS Code", null, null, "documents")]
    [InlineData("folder", "Photoshop", null, null, "folders")]
    [InlineData("app", "decode helper", null, null, "apps")]
    [InlineData("shortcut", "Visual Studio Code", null, null, "other")]
    [InlineData("shortcut", "Photoshop", "not a path", "app", "other")]
    [InlineData("shortcut", "VS Code", @"C:\Apps\unknown.exe", null, "other")]
    [InlineData("shortcut", "VS Code", "https://example.com", "app", "other")]
    [InlineData("shortcut", "VS Code", @"C:\Apps\code-helper.exe", "app", "apps")]
    [InlineData("shortcut", "decode helper", @"C:\Apps\code-helper.exe", "app", "apps")]
    [InlineData("unknown", "Photoshop", null, null, "other")]
    public void ClassifiesOnlyReliableKindAndExactAliases(string kind, string name, string? target, string? targetKind, string category)
    {
        Assert.Equal(category, DesktopClassifier.Classify(new("id", name, kind, target, 0, 0, TargetKind: targetKind)));
    }

    [Fact]
    public void ExplicitOverridesWinExceptForSystemItems()
    {
        var overrides = new Dictionary<string, string> { ["id"] = "coding" };
        Assert.Equal("coding", DesktopClassifier.Classify(Item("id", "folder"), overrides));
        Assert.Equal("system", DesktopClassifier.Classify(Item("id", "folder") with { System = true }, overrides));
        Assert.Throws<ArgumentException>(() => DesktopClassifier.Classify(Item("id", "folder"), new Dictionary<string, string> { ["id"] = "system" }));
    }

    [Fact]
    public void StableNamesAndIdsProduceSameLayoutRegardlessOfEnumerationAndExistingPositions()
    {
        var items = new[] { Item("b", "app", "Zulu"), Item("c", "app", "alpha"), Item("a", "app", "Alpha") };
        var first = DesktopLayoutPlanner.Plan(Scene(5, 5, items));
        var second = DesktopLayoutPlanner.Plan(Scene(5, 5, items.Reverse().Select(i => i with { X = 20, Y = 30 }).ToArray()));
        Assert.Equal(first.Placements, second.Placements);
        Assert.Equal(first.Regions, second.Regions);
        Assert.Equal(new[] { "a", "c", "b" }, first.Placements.Select(p => p.Id));
        var again = DesktopLayoutPlanner.Plan(Scene(5, 5, items.Select(i => i with
        {
            X = first.Placements.Single(p => p.Id == i.Id).X,
            Y = first.Placements.Single(p => p.Id == i.Id).Y
        }).ToArray()));
        Assert.Equal(first.Placements, again.Placements);
    }

    [Fact]
    public void RegionsRespectBothHorizontalAndVerticalCellGaps()
    {
        var items = Enumerable.Range(0, 4).Select(i => Item("d" + i, "app", "Photoshop"))
            .Concat(Enumerable.Range(0, 4).Select(i => Item("c" + i, "app", "Code")))
            .Concat(new[] { Item("a", "app"), Item("f", "folder"), Item("doc", "document") }).ToArray();
        var plan = DesktopLayoutPlanner.Plan(Scene(8, 6, items));
        var design = plan.Regions.Single(r => r.Category == "design");
        Assert.All(plan.Regions.Where(r => r.Category != "design"), r => Assert.True(Separated(design, r)));
        foreach (var a in plan.Regions)
            foreach (var b in plan.Regions.Where(r => r != a))
                Assert.True(Separated(a, b));
        Assert.Contains(plan.Regions, r => r.Top > 0);
        Assert.Equal(items.Length, plan.Placements.Select(p => (p.X, p.Y)).Distinct().Count());
        Assert.All(plan.Placements, p => Assert.True(p.X >= 0 && p.X < 80 && p.Y >= 0 && p.Y < 60));
    }

    [Fact]
    public void BacktracksWidthsInsteadOfRejectingLegalPacking()
    {
        // Two groups of four need 1x4 columns here; greedy 2x2 rectangles cannot fit.
        var items = Enumerable.Range(0, 4).Select(i => Item("d" + i, "app", "Photoshop"))
            .Concat(Enumerable.Range(0, 4).Select(i => Item("c" + i, "app", "Code"))).ToArray();
        var plan = DesktopLayoutPlanner.Plan(Scene(3, 4, items));
        Assert.Equal(8, plan.Placements.Count);
        Assert.All(plan.Regions, r => { Assert.Equal(1, r.Columns); Assert.Equal(4, r.Rows); });
        Assert.True(Separated(plan.Regions[0], plan.Regions[1]));
    }

    [Fact]
    public void ReservedSystemCellsAndTheirBufferAreNeverMovedOrOverwritten()
    {
        var scene = Scene(5, 5, [Item("system", "unknown") with { X = 20, Y = 20, System = true }, Item("a", "app")]);
        var plan = DesktopLayoutPlanner.Plan(scene);
        Assert.Single(plan.Placements);
        Assert.Equal("a", plan.Placements[0].Id);
        Assert.DoesNotContain(plan.Placements, p => p.X is >= 10 and <= 30 && p.Y is >= 10 and <= 30);
    }

    [Fact]
    public void NegativeCoordinatesNonzeroOriginAndMonitorRetentionUseViewGrid()
    {
        var scene = new DesktopScene("scene", 10, 20, 5, 7,
            [new("left", -45, -33, -5, 47), new("right", 5, 7, 45, 87)],
            [Item("l", "folder") with { X = -35, Y = -13 }, Item("r", "folder") with { X = 15, Y = 27 }], false);
        var plan = DesktopLayoutPlanner.Plan(scene);
        Assert.Equal(new DesktopPlacement("l", -45, -33), plan.Placements.Single(p => p.Id == "l"));
        Assert.Equal(new DesktopPlacement("r", 5, 7), plan.Placements.Single(p => p.Id == "r"));
        Assert.Equal(-5, plan.Regions.Single(r => r.AreaId == "left").Left);
        Assert.Equal(-2, plan.Regions.Single(r => r.AreaId == "left").Top);
    }

    [Fact]
    public void FullCellsStayInsideUnalignedWorkArea()
    {
        var scene = Scene(5, 5, [Item("a", "folder") with { X = 11, Y = 12 }]) with { Areas = [new("main", 3, 4, 29, 29)] };
        var p = Assert.Single(DesktopLayoutPlanner.Plan(scene).Placements);
        Assert.Equal(new DesktopPlacement("a", 10, 10), p);
    }

    [Fact]
    public void InsufficientCapacityThrowsBeforeProducingPlan()
    {
        var error = Assert.Throws<InvalidOperationException>(() => DesktopLayoutPlanner.Plan(Scene(2, 2,
            Enumerable.Range(0, 5).Select(i => Item(i.ToString(), "folder")).ToArray())));
        Assert.Contains("空间不足", error.Message);
    }

    [Fact]
    public void ImpossibleGapPackingThrows()
    {
        Assert.Throws<InvalidOperationException>(() => DesktopLayoutPlanner.Plan(Scene(2, 2, [Item("a", "app"), Item("b", "folder")])));
    }

    [Fact]
    public void EmptyCategoriesDoNotReserveRegions()
    {
        Assert.Empty(DesktopLayoutPlanner.Plan(Scene(2, 2, [])).Regions);
        Assert.Single(DesktopLayoutPlanner.Plan(Scene(2, 2, [Item("a", "folder")])).Regions);
    }

    [Fact]
    public void EachMonitorMustHaveCapacityWithoutSpillingIntoAnother()
    {
        var scene = Scene(2, 2, Enumerable.Range(0, 5).Select(i => Item(i.ToString(), "folder")).ToArray()) with
        {
            Areas = [new("main", 0, 0, 20, 20), new("spare", 20, 0, 200, 200)]
        };
        Assert.Throws<InvalidOperationException>(() => DesktopLayoutPlanner.Plan(scene));
    }

    [Fact]
    public void SparseGridDoesNotAllocateUnboundedPrefixStorage()
    {
        var scene = Scene(2, 2, []) with { SpacingX = 1, SpacingY = 20, Areas = [new("main", 0, 0, 100000, 10)] };
        Assert.Throws<ArgumentException>(() => DesktopLayoutPlanner.Plan(scene));
    }

    [Fact]
    public void HugeValidCoordinateGridIsRejectedBeforeAllocation()
    {
        var scene = Scene(2, 2, []) with { SpacingX = 1, SpacingY = 1, Areas = [new("main", 0, 0, 1000, 1000)] };
        Assert.Throws<ArgumentException>(() => DesktopLayoutPlanner.Plan(scene));
    }

    [Fact]
    public void RegionRectanglesLeaveReservedInteriorCellsFreeEvenWhenTailIsEmpty()
    {
        var scene = Scene(5, 5, [Item("system", "unknown") with { X = 20, Y = 20, System = true },
            Item("a", "folder"), Item("b", "folder"), Item("c", "folder")]);
        var region = Assert.Single(DesktopLayoutPlanner.Plan(scene).Regions);
        Assert.True(region.Left + region.Columns <= 1 || region.Left >= 4 || region.Top + region.Rows <= 1 || region.Top >= 4);
    }

    [Fact]
    public void BoundaryPositionsBelongToOnlyTheNextMonitor()
    {
        var scene = Scene(2, 2, [Item("a", "folder") with { X = 20 }]) with
        {
            Areas = [new("left", 0, 0, 20, 20), new("right", 20, 0, 40, 20)]
        };
        Assert.Equal("right", Assert.Single(DesktopLayoutPlanner.Plan(scene).Regions).AreaId);
    }

    [Fact]
    public void InvalidScenesAreRejectedBeforeSearch()
    {
        var valid = Scene(5, 5, [Item("a", "app")]);
        var invalid = new[]
        {
            valid with { Identity = "" }, valid with { SpacingX = 0 }, valid with { SpacingY = -1 },
            valid with { Areas = [new("main", 0, 0, 0, 50)] },
            valid with { Areas = [new("main", 0, 0, 50, 50), new("main", 50, 0, 100, 50)] },
            valid with { Areas = [new("main", 0, 0, 50, 50), new("overlap", 40, 0, 90, 50)] },
            valid with { Items = [Item("a", "app"), Item("a", "app")] },
            valid with { Items = [Item("", "app")] },
            valid with { Items = [Item("a\u0001", "app")] },
            valid with { Identity = "scene\ridentity" },
            valid with { Items = [Item("a", "app") with { X = 51 }] },
            valid with { Areas = [new("huge", int.MinValue, int.MinValue, int.MaxValue, int.MaxValue)] },
            valid with { Items = Enumerable.Range(0, 4097).Select(i => Item(i.ToString(), "app")).ToArray() }
        };
        Assert.All(invalid, scene => Assert.Throws<ArgumentException>(() => DesktopLayoutPlanner.Plan(scene)));
    }

    [Theory]
    [InlineData("C:\\Apps\\Code.exe\u0000", "app")]
    [InlineData("C:\\Apps\\Code\n.exe", "app")]
    [InlineData("C:\\Apps\\Code.exe", "app\u0000")]
    [InlineData("C:\\Apps\\Code.exe", "app\r")]
    public void MalformedOptionalTargetMetadataIsRejectedBeforePlanning(string target, string targetKind)
    {
        var item = new DesktopItem("code", "Code", "shortcut", target, 0, 0, TargetKind: targetKind);
        Assert.Throws<ArgumentException>(() => DesktopLayoutPlanner.Plan(Scene(5, 5, [item])));
    }

    [Fact]
    public void MissingOptionalTargetMetadataStillProducesAnOtherRegion()
    {
        var item = new DesktopItem("code", "Code", "shortcut", null, 0, 0, TargetKind: null);
        var plan = DesktopLayoutPlanner.Plan(Scene(5, 5, [item]));
        Assert.Equal("other", Assert.Single(plan.Regions).Category);
        Assert.Equal(new DesktopPlacement("code", 0, 0), Assert.Single(plan.Placements));
    }

    private static bool Separated(DesktopRegion a, DesktopRegion b) =>
        b.Left >= a.Left + a.Columns + 1 || a.Left >= b.Left + b.Columns + 1 ||
        b.Top >= a.Top + a.Rows + 1 || a.Top >= b.Top + b.Rows + 1;

    private static DesktopItem Item(string id, string kind, string? name = null) => new(id, name ?? id, kind, null, 0, 0);
    private static DesktopScene Scene(int columns, int rows, DesktopItem[] items) =>
        new("scene", 10, 10, 0, 0, [new("main", 0, 0, columns * 10, rows * 10)], items, false);
}
