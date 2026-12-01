using System.IO;
using System.Text.Json;
using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopAdaptiveTests
{
    [Fact]
    public void OpeningSettingsNavigationPreservesDestinationAndUnknownSectionsFallBack()
    {
        Assert.Equal("https://luma.local/index.html?mode=native&section=opening", Luma.Host.Windows.SettingsWindow.SectionUrl("opening"));
        Assert.Equal("https://luma.local/index.html?mode=native&section=projects", Luma.Host.Windows.SettingsWindow.SectionUrl("unknown"));
    }
    [Theory]
    [InlineData("WINWORD.exe", "office")]
    [InlineData("WeChat.exe", "communication")]
    [InlineData("chrome.exe", "browsers")]
    [InlineData("steam.exe", "games")]
    [InlineData("vlc.exe", "media")]
    [InlineData("7zFM.exe", "utilities")]
    [InlineData("DingtalkLauncher.exe", "communication")]
    [InlineData("Docker Desktop.exe", "coding")]
    [InlineData("MOMO-Canvas.exe", "design")]
    [InlineData("D5Launcher.exe", "design")]
    [InlineData("DesktopEditors.exe", "office")]
    [InlineData("chrome_proxy.exe", "browsers")]
    [InlineData("OpenCode.exe", "coding")]
    public void ResolvedExecutableIdentityRecognizesMoreThanDesignAndCoding(string exe, string category)
        => Assert.Equal(category, DesktopClassifier.Classify(new("id", "Renamed", "shortcut", @"C:\Apps\" + exe, 0, 0, TargetKind: "app")));

    [Fact]
    public void RenamedUnknownExecutableDoesNotInheritDisplayLabelIdentity()
        => Assert.Equal("apps", DesktopClassifier.Classify(new("id", "VS Code", "shortcut", @"C:\Apps\unrelated.exe", 0, 0, TargetKind: "app")));

    [Fact]
    public async Task DefaultStatusCreatesSixNonemptyGroupsForAllMovableKinds()
    {
        var items = Enumerable.Range(0, 12).Select(i => new DesktopItem(i.ToString(), $"Item{i}", i % 3 == 0 ? "folder" : i % 3 == 1 ? "document" : "app", null, 500 + i * 10, 500)).ToArray();
        using var service = new DesktopOrganizerService(Path.Combine(Path.GetTempPath(), "LumaAdaptive", Guid.NewGuid().ToString("N")), () => new Platform(items));
        var status = JsonSerializer.SerializeToElement(await service.GetStatusAsync());
        Assert.True(status.TryGetProperty("CategoryCount", out var count));
        Assert.Equal(6, count.GetInt32());
        Assert.True(status.TryGetProperty("Groups", out var groups));
        Assert.Equal(6, groups.GetArrayLength());
        Assert.All(groups.EnumerateArray(), g => Assert.True(g.GetProperty("Count").GetInt32() > 0));
    }

    [Theory]
    [InlineData(1, 20, 1)] [InlineData(6, 20, 6)] [InlineData(12, 20, 12)]
    [InlineData(12, 2, 2)] [InlineData(6, 0, 0)]
    public void RequestedCountIsReachedWithoutEmptyGroupsAndEveryMovableItemIsAssigned(int requested, int total, int expected)
    {
        var items = Enumerable.Range(0, total).Select(i => new DesktopItem(i.ToString(), "Item" + i, i % 3 == 0 ? "folder" : i % 3 == 1 ? "document" : "app", null, 100, 100))
            .Append(new("system", "Recycle Bin", "unknown", null, 900, 900, System: true)).ToArray();
        var grouped = DesktopAdaptiveGrouping.Assign(items, requested);
        Assert.Equal(expected, grouped.Groups.Count);
        Assert.All(grouped.Groups, g => Assert.True(g.Count > 0));
        Assert.Equal(total, grouped.Groups.Sum(g => g.Count));
        Assert.Equal(total, grouped.Assignments.Count);
        Assert.False(grouped.Assignments.ContainsKey("system"));
        var reverse = DesktopAdaptiveGrouping.Assign(items.Reverse().ToArray(), requested);
        Assert.Equal(grouped.Groups, reverse.Groups);
        Assert.Equal(grouped.Assignments.OrderBy(p => p.Key), reverse.Assignments.OrderBy(p => p.Key));
    }

    [Fact]
    public void MergePrefersRelatedAppAndDocumentFamilies()
    {
        DesktopItem App(string id, string exe) => new(id, id, "app", @"C:\Apps\" + exe, 100, 100);
        var groups = DesktopAdaptiveGrouping.Assign([App("design", "Photoshop.exe"), App("coding", "Code.exe"),
            App("office", "WINWORD.exe"), App("chat", "WeChat.exe"), App("game", "steam.exe"), App("media", "vlc.exe"),
            new("folder", "Folder", "folder", null, 200, 200), new("document", "File", "document", null, 300, 300)], 4);
        Assert.Equal(groups.Assignments["design"], groups.Assignments["coding"]);
        Assert.Equal(groups.Assignments["office"], groups.Assignments["chat"]);
        Assert.Equal(groups.Assignments["game"], groups.Assignments["media"]);
        Assert.Equal(groups.Assignments["folder"], groups.Assignments["document"]);
    }

    [Fact]
    public void SplitPreservesDocumentSubtypesBeforeStableBalancedFallback()
    {
        var items = new[] { "a.png", "b.jpg", "c.txt", "d.pdf" }.Select(n => new DesktopItem(n, n, "document", @"C:\Docs\" + n, 100, 100)).ToArray();
        var groups = DesktopAdaptiveGrouping.Assign(items, 2);
        Assert.Equal(groups.Assignments["a.png"], groups.Assignments["b.jpg"]);
        Assert.Equal(groups.Assignments["c.txt"], groups.Assignments["d.pdf"]);
        Assert.NotEqual(groups.Assignments["a.png"], groups.Assignments["c.txt"]);
    }

    [Fact]
    public void LocalVersionResourceIdentityIsExactAndAmbiguityIsConservative()
    {
        var app = new DesktopItem("app", "Photoshop", "shortcut", @"C:\Apps\renamed.exe", 100, 100, TargetKind: "app",
            Executable: new("Microsoft Excel", "Microsoft Excel", "EXCEL.EXE"));
        Assert.Equal("office", DesktopClassifier.Classify(app));
        Assert.Equal("apps", DesktopClassifier.Classify(app with { Executable = new("Microsoft Excel", "Google Chrome", "EXCEL.EXE") }));
        Assert.Equal("apps", DesktopClassifier.Classify(app with { Executable = new("Photoshop document converter", null, "decode.exe") }));
        Assert.Equal("documents", DesktopClassifier.Classify(app with { TargetKind = "document" }));
        Assert.Equal("other", DesktopClassifier.Classify(app with { Target = null }));
        Assert.Equal("communication", DesktopClassifier.Classify(app with { Executable = new("微信", null, "Weixin.exe") }));
        Assert.Equal("apps", DesktopClassifier.Classify(app with { Target = @"C:\Apps\chrome-backup.exe", Executable = null }));
    }

    [Fact]
    public void GlobalGroupingRetainsMonitorsAndEveryRegionHasOneCellGap()
    {
        var items = Enumerable.Range(0, 12).Select(i => new DesktopItem(i.ToString(), $"Item{i}", "folder", null, i < 6 ? 300 : 1300, 300)).ToArray();
        var scene = new DesktopScene("multi", 100, 100, 0, 0, [new("left", 0, 0, 1000, 1000), new("right", 1000, 0, 2000, 1000)], items, false);
        var groups = DesktopAdaptiveGrouping.Assign(items, 6);
        var plan = DesktopLayoutPlanner.Plan(scene, categoryCount: 6);
        Assert.Equal(6, plan.Regions.Select(r => r.Category).Distinct().Count());
        Assert.All(plan.Placements, p => Assert.Equal(int.Parse(p.Id) < 6, p.X < 1000));
        Assert.All(plan.Regions, r => Assert.Contains(r.Category, groups.Groups.Select(g => g.Id)));
        foreach (var a in plan.Regions)
        foreach (var b in plan.Regions.Where(b => a != b && a.AreaId == b.AreaId))
            Assert.True(a.Left >= b.Left + b.Columns + 1 || b.Left >= a.Left + a.Columns + 1 || a.Top >= b.Top + b.Rows + 1 || b.Top >= a.Top + a.Rows + 1);
    }

    [Fact]
    public async Task SaveOptionsUsesRevisionAndPreservesOldUndoOverridesAndVersion()
    {
        var dir = Path.Combine(Path.GetTempPath(), "LumaAdaptive", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var scene = new Platform([new("a", "A", "folder", null, 400, 400)]).Capture();
        var old = new { Version = 1, Revision = 3, Overrides = new Dictionary<string,string> { ["a"] = "design" }, Undo = new { Time = DateTimeOffset.UtcNow, Scene = scene }, LastResult = new DesktopResult(true, 1, 1, "previous") };
        var path = Path.Combine(dir, "desktop-organizer.json"); File.WriteAllText(path, JsonSerializer.Serialize(old));
        using var service = new DesktopOrganizerService(dir, () => new Platform(scene.Items.ToArray()));
        var before = await service.GetStatusAsync(); Assert.Equal(6, before.CategoryCount); Assert.Single(before.Groups);
        var saved = await service.SaveOptionsAsync(3, 12);
        Assert.True(saved.SaveAccepted); Assert.Equal(4, saved.Revision); Assert.Equal(12, saved.CategoryCount);
        Assert.Equal(before.RestoreTime, saved.RestoreTime); Assert.Equal("design", saved.Entries[0].Category); Assert.True(saved.Entries[0].Overridden);
        Assert.Equal(before.LastResult, saved.LastResult);
        var bytes = File.ReadAllBytes(path); var stale = await service.SaveOptionsAsync(3, 1);
        Assert.False(stale.SaveAccepted); Assert.Equal(12, stale.CategoryCount); Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(1, JsonDocument.Parse(bytes).RootElement.GetProperty("Version").GetInt32());
        Assert.False((await service.SaveOptionsAsync(4, 0)).Available); Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(0)] [InlineData(13)]
    public async Task InvalidCountRejectsBeforePlatformAndStorageIO(int count)
    {
        var dir = Path.Combine(Path.GetTempPath(), "LumaAdaptive", Guid.NewGuid().ToString("N"));
        using var service = new DesktopOrganizerService(dir, () => throw new Exception("Must not capture"));
        Assert.False((await service.SaveOptionsAsync(0, count)).Available);
        Assert.False(Directory.Exists(dir));
        Assert.Throws<ArgumentOutOfRangeException>(() => DesktopLayoutPlanner.Plan(null!, categoryCount: count));
    }

    [Fact]
    public void VersionResourceReaderRecognizesLocalProductAndRejectsRemoteOrNonExecutablePaths()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "Luma.exe");
        var metadata = DesktopExecutableMetadataReader.Read(exe);
        Assert.NotNull(metadata); Assert.Equal("Luma", metadata.ProductName);
        Assert.Null(DesktopExecutableMetadataReader.Read(@"\\server\share\Photoshop.exe"));
        Assert.Null(DesktopExecutableMetadataReader.Read(@"C:\Docs\Photoshop.pdf"));
        Assert.Null(DesktopExecutableMetadataReader.Read("https://example.com/Photoshop.exe"));
    }

    [Fact]
    public void CaptureScopedCacheBoundsUniqueReadsAndCachesMissingMetadata()
    {
        int reads = 0;
        var cache = new DesktopExecutableMetadataCache(_ => { reads++; return null; });
        Assert.Null(cache.Get(@"C:\Apps\one.exe")); Assert.Null(cache.Get(@"c:\apps\ONE.exe"));
        Assert.Equal(1, reads);
        for (var i = 0; i < 500; i++) cache.Get($@"C:\Apps\item{i}.exe");
        Assert.Equal(128, reads);
        var nextCapture = new DesktopExecutableMetadataCache(_ => { reads++; return new("Luma"); });
        Assert.NotNull(nextCapture.Get(@"C:\Apps\one.exe")); Assert.Equal(129, reads);
    }

    [Theory]
    [InlineData("Adobe Photoshop CC 2026", "design")]
    [InlineData("CorelDRAW Graphics Suite 2022", "design")]
    [InlineData("Blender 5.2.2", "design")]
    [InlineData("PyCharm Community 2025.2.3", "coding")]
    [InlineData("Photoshop manual converter 2026", "apps")]
    public void ProductVersionsDoNotHideKnownIdentitiesAndArbitrarySuffixesStayUnknown(string product, string expected)
        => Assert.Equal(expected, DesktopClassifier.Classify(new("id", "unrelated", "app", @"C:\Apps\unknown.exe", 0, 0, Executable: new(product))));

    [Fact]
    public async Task OldUndoRestoresCoordinatesAndAutoArrangeWhenOnlyNewMetadataWasAdded()
    {
        var dir = Path.Combine(Path.GetTempPath(), "LumaAdaptive", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var saved = new DesktopScene("fixture", 100, 100, 0, 0, [new("main", 0, 0, 1000, 1000)],
            [new("a", "Word", "app", @"C:\Apps\WINWORD.exe", 400, 400)], true);
        new DesktopLayoutStore(dir).Write(new(1, 0, new(), new(DateTimeOffset.UtcNow, saved), null));
        var platform = new MovingPlatform(saved with { AutoArrange = false, Items = [saved.Items[0] with { X = 100, Y = 100, Executable = new("Microsoft Word", null, "WINWORD.EXE") }] });
        using var service = new DesktopOrganizerService(dir, () => platform);
        var result = await service.RestoreAsync();
        Assert.True(result.Completed, result.Message); Assert.True(platform.Scene.AutoArrange);
        Assert.Equal(400, platform.Scene.Items[0].X); Assert.Equal(400, platform.Scene.Items[0].Y);
    }

    private sealed class MovingPlatform(DesktopScene scene) : IDesktopPlatform
    {
        public DesktopScene Scene = scene;
        public DesktopScene Capture() => Scene;
        public void Position(IReadOnlyList<DesktopPlacement> positions) => Scene = Scene with { Items = Scene.Items.Select(i => positions.FirstOrDefault(p => p.Id == i.Id) is {} p ? i with { X = p.X, Y = p.Y } : i).ToArray() };
        public void SetAutoArrange(bool enabled) => Scene = Scene with { AutoArrange = enabled };
        public void Dispose() { }
    }

    private sealed class Platform(DesktopItem[] items) : IDesktopPlatform
    {
        public DesktopScene Capture() => new("fixture", 10, 10, 0, 0, [new("main", 0, 0, 1000, 1000)], items, false);
        public void Position(IReadOnlyList<DesktopPlacement> placements) => throw new InvalidOperationException();
        public void SetAutoArrange(bool enabled) => throw new InvalidOperationException();
        public void Dispose() { }
    }
}
