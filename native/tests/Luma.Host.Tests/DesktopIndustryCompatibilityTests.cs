using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Luma.Host.Desktop;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DesktopIndustryCompatibilityTests
{
    private static string DirectoryForTest() => Path.Combine(Path.GetTempPath(), "LumaIndustryCompatibilityTests", Guid.NewGuid().ToString("N"));
    private static DesktopItem FileItem(string extension, string kind) => new(
        @"C:\Desktop\item" + extension + "|1234ABCD:0000000000000001:0123456789ABCDEF",
        "item" + extension, kind, @"C:\Desktop\item" + extension, 400, 400, TargetKind: kind);
    private static DesktopScene Scene(params DesktopItem[] items) => new("desktop:compatibility", 80, 80, 0, 0,
        [new("main", 0, 0, 800, 800)], items, false);
    private static string SaveOldUndo(DesktopScene saved)
    {
        var directory = DirectoryForTest(); Directory.CreateDirectory(directory);
        var state = new DesktopStoredState(1, 3, new(), new(DateTimeOffset.UtcNow, saved), null);
        var json = JsonNode.Parse(JsonSerializer.Serialize(state))!.AsObject();
        json.Remove("SelectionMode"); json.Remove("AllowCrossScreen");
        foreach (var item in json["Undo"]!["Scene"]!["Items"]!.AsArray()) item!.AsObject().Remove("Link");
        File.WriteAllText(Path.Combine(directory, "desktop-organizer.json"), json.ToJsonString());
        return directory;
    }

    [Theory]
    [InlineData(".url", "unknown", "web", false)]
    [InlineData(".zip", "folder", "document", false)]
    [InlineData(".url", "unknown", "web", true)]
    [InlineData(".zip", "folder", "document", true)]
    public async Task ActualVersionOneClassificationShapesRestorePositionAndSavedAutoArrange(
        string extension, string oldKind, string freshKind, bool savedAutoArrange)
    {
        var old = FileItem(extension, oldKind);
        var saved = Scene(old) with { AutoArrange = savedAutoArrange };
        var fresh = old with { Kind = freshKind, TargetKind = freshKind, X = 0, Y = 0,
            Link = extension == ".url" ? new("https", "example.org", "/") : null };
        var platform = new Fake(Scene(fresh));
        var directory = SaveOldUndo(saved);
        using var service = new DesktopOrganizerService(directory, () => platform);

        var result = await service.RestoreAsync();

        Assert.True(result.Completed, result.Message);
        Assert.Equal(1, result.ChangedCount); Assert.Equal(1, result.VerifiedCount);
        Assert.Equal(400, Assert.Single(platform.Scene.Items).X);
        Assert.Equal(400, Assert.Single(platform.Scene.Items).Y);
        Assert.Equal(savedAutoArrange, platform.Scene.AutoArrange);
        Assert.Equal(1, platform.Writes);
        Assert.Equal(1, new DesktopLayoutStore(directory).Read().Version);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("target")]
    [InlineData("name")]
    [InlineData("system")]
    [InlineData("kind")]
    [InlineData("targetKind")]
    [InlineData("ordinary")]
    [InlineData("weak")]
    [InlineData("malformedStrong")]
    [InlineData("unrelatedStrongPath")]
    [InlineData("unc")]
    [InlineData("missingTargetKind")]
    public async Task CompatibilityDoesNotRestoreReplacementsOrUnrelatedTypeChanges(string change)
    {
        var old = FileItem(".url", "unknown");
        var fresh = old with { Kind = "web", TargetKind = "web", X = 0, Y = 0 };
        switch (change)
        {
            case "id": fresh = fresh with { Id = fresh.Id.Replace("0000000000000001", "0000000000000002") }; break;
            case "target": fresh = fresh with { Target = @"C:\Desktop\other.url" }; break;
            case "name": fresh = fresh with { Name = "renamed.url" }; break;
            case "system": fresh = fresh with { System = true }; break;
            case "kind": fresh = fresh with { Kind = "app" }; break;
            case "targetKind": fresh = fresh with { TargetKind = "app" }; break;
            case "ordinary": old = FileItem(".txt", "unknown"); fresh = old with { Kind = "web", TargetKind = "web", X = 0, Y = 0 }; break;
            case "weak": old = old with { Id = "same-path" }; fresh = fresh with { Id = old.Id }; break;
            case "malformedStrong": old = old with { Id = old.Target + "|not-a-file-id" }; fresh = fresh with { Id = old.Id }; break;
            case "unrelatedStrongPath": old = old with { Id = old.Id.Replace("item.url", "different.url") }; fresh = fresh with { Id = old.Id }; break;
            case "unc":
                old = old with { Target = @"\\server\Desktop\item.url", Id = @"\\server\Desktop\item.url|1234ABCD:0000000000000001:0123456789ABCDEF" };
                fresh = fresh with { Target = old.Target, Id = old.Id }; break;
            case "missingTargetKind": old = old with { TargetKind = null }; break;
        }
        Assert.False(DesktopSceneChecks.ItemIdentity(old, fresh));
        var platform = new Fake(Scene(fresh));
        using var service = new DesktopOrganizerService(SaveOldUndo(Scene(old)), () => platform);
        await service.RestoreAsync();
        Assert.Equal(0, platform.Writes); Assert.Equal(0, Assert.Single(platform.Scene.Items).X);
    }

    [Fact]
    public async Task UnmodifiedLinkHintChangeDoesNotRollbackSuccessfullyMovedIcon()
    {
        var moving = FileItem(".txt", "document");
        var unmodified = FileItem(".url", "web") with { X = 720, Y = 720, Link = new("https", "example.org", "/old") };
        var saved = Scene(moving, unmodified);
        var platform = new Fake(saved with { Items = [moving with { X = 0, Y = 0 }, unmodified] });
        platform.AfterPosition = _ => platform.Scene = platform.Scene with { Items = platform.Scene.Items.Select(i =>
            i.Id == unmodified.Id ? i with { Link = null } : i).ToArray() };
        using var service = new DesktopOrganizerService(SaveOldUndo(saved), () => platform);

        var result = await service.RestoreAsync();

        Assert.True(result.Completed, result.Message); Assert.Equal(1, platform.Writes);
        Assert.Equal(400, platform.Scene.Items.Single(i => i.Id == moving.Id).X);
        Assert.Null(platform.Scene.Items.Single(i => i.Id == unmodified.Id).Link);
    }

    [Fact]
    public async Task RollbackCountsRestoredIdentityAndCoordinatesDespiteHintChange()
    {
        var item = FileItem(".url", "web") with { Link = new("https", "example.org", "/old") };
        var saved = Scene(item);
        var platform = new Fake(saved with { Items = [item with { X = 0, Y = 0 }] });
        platform.AfterPosition = writes =>
        {
            platform.Scene = platform.Scene with { Items = [Assert.Single(platform.Scene.Items) with { Link = null }] };
            if (writes == 1) throw new IOException("reported failure after first positioning");
        };
        using var service = new DesktopOrganizerService(SaveOldUndo(saved), () => platform);

        var result = await service.RestoreAsync();

        Assert.False(result.Completed); Assert.Equal(2, platform.Writes);
        Assert.Equal(0, Assert.Single(platform.Scene.Items).X);
        Assert.Contains("已核验回退 1/1", result.Message);
    }

    [Theory]
    [InlineData("position")]
    [InlineData("identity")]
    [InlineData("topology")]
    [InlineData("autoArrange")]
    public async Task CompletionStillRejectsActualNonHintChanges(string change)
    {
        var moving = FileItem(".txt", "document");
        var unmodified = FileItem(".url", "web") with { X = 720, Y = 720 };
        var saved = Scene(moving, unmodified);
        var platform = new Fake(saved with { Items = [moving with { X = 0, Y = 0 }, unmodified] });
        platform.AfterPosition = writes =>
        {
            if (writes != 1) return;
            platform.Scene = change switch
            {
                "position" => platform.Scene with { Items = platform.Scene.Items.Select(i => i.Id == unmodified.Id ? i with { X = 640 } : i).ToArray() },
                "identity" => platform.Scene with { Items = platform.Scene.Items.Select(i => i.Id == unmodified.Id ? i with { Target = @"C:\Desktop\replacement.url" } : i).ToArray() },
                "topology" => platform.Scene with { SpacingX = 81 },
                _ => platform.Scene with { AutoArrange = true }
            };
        };
        using var service = new DesktopOrganizerService(SaveOldUndo(saved), () => platform);
        Assert.False((await service.RestoreAsync()).Completed);
    }

    [Fact]
    public void InternetReaderRejectsOwnedAncestorJunctionAndPreservesTargetBytes()
    {
        var directory = DirectoryForTest();
        var target = Path.Combine(directory, "target");
        var child = Path.Combine(target, "child");
        Directory.CreateDirectory(child);
        var path = Path.Combine(child, "site.url");
        var bytes = System.Text.Encoding.UTF8.GetBytes("[InternetShortcut]\nURL=https://example.org/owned");
        File.WriteAllBytes(path, bytes);
        var junction = Path.Combine(directory, "junction");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
        start.ArgumentList.Add($"New-Item -ItemType Junction -Path '{junction.Replace("'", "''")}' -Target '{target.Replace("'", "''")}' -ErrorAction Stop | Out-Null");
        using var process = System.Diagnostics.Process.Start(start)!;
        Assert.True(process.WaitForExit(10000));
        Assert.Equal(0, process.ExitCode);
        Assert.NotNull(DesktopInternetShortcutReader.Read(path));
        Assert.Null(DesktopInternetShortcutReader.Read(Path.Combine(junction, "child", "site.url")));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        // Retain the owned fixture: no recursive deletion or traversal of the junction target.
    }

    private sealed class Fake(DesktopScene scene) : IDesktopPlatform
    {
        public DesktopScene Scene = scene;
        public int Writes;
        public Action<int>? AfterPosition;
        public DesktopScene Capture() => Scene;
        public void Position(IReadOnlyList<DesktopPlacement> placements)
        {
            Writes++;
            Scene = Scene with { Items = Scene.Items.Select(i => placements.FirstOrDefault(p => p.Id == i.Id) is { } p ?
                i with { X = p.X, Y = p.Y } : i).ToArray() };
            AfterPosition?.Invoke(Writes);
        }
        public void SetAutoArrange(bool enabled) => Scene = Scene with { AutoArrange = enabled };
        public void Dispose() { }
    }
}
