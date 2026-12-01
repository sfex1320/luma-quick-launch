using System.IO;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;

public class HistoryEnabledTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-history-enable-" + Guid.NewGuid().ToString("N"));
    public HistoryEnabledTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    [Fact]
    public void DisabledHistoryStopsAllRecordPathsAndPreservesFile()
    {
        var file = Path.Combine(_dir, "saved.txt"); File.WriteAllText(file, "a");
        using var service = new HistoryWatchService(Path.Combine(_dir, "history.json"));
        service.RecordOpened(file, "p", "i", "file");
        var persisted = File.ReadAllText(Path.Combine(_dir, "history.json"));
        service.SetEnabled(false);
        service.RecordOpenedFromSearch(file, "file");
        service.RecordOpened(file, "p", "i", "file");
        service.RecordDiskChange("modified", file, null, false);
        File.Delete(file);
        Assert.Equal("opened", Assert.Single(service.List()).Change);
        Assert.Equal(persisted, File.ReadAllText(Path.Combine(_dir, "history.json")));
        service.SetEnabled(true);
        Assert.Single(service.List());
        Assert.Equal("opened", service.List()[0].Change); // no backfill of disabled-period deletion
        service.RecordDiskChange("deleted", file, null, false);
        Assert.Equal("deleted", service.List()[0].Change);
    }
    [Fact]
    public async Task DisabledPendingWatcherEventCannotFlushOrBackfill()
    {
        using var service = new HistoryWatchService(Path.Combine(_dir, "history.json"), debounce: TimeSpan.FromMilliseconds(180));
        service.Reconcile(new[] { ("p", "i", _dir) });
        File.WriteAllText(Path.Combine(_dir, "pending.txt"), "a");
        service.SetEnabled(false);
        await Task.Delay(300);
        Assert.Empty(service.List());
        service.SetEnabled(true);
        await Task.Delay(250);
        Assert.Empty(service.List());
        File.WriteAllText(Path.Combine(_dir, "future.txt"), "a");
        for (var i = 0; i < 30 && service.List().Count == 0; i++) await Task.Delay(30);
        Assert.Equal("future.txt", Assert.Single(service.List()).Name);
        service.SetEnabled(false);
        Assert.True(service.Clear());
        Assert.Empty(service.List());
    }
    [Fact]
    public void RestartAfterReenableCannotBackfillDisabledDeletionButNewEventsResume()
    {
        var path = Path.Combine(_dir, "saved.txt"); File.WriteAllText(path, "a");
        var historyFile = Path.Combine(_dir, "history.json");
        using (var history = new HistoryWatchService(historyFile))
        {
            history.RecordOpenedFromSearch(path, "file"); history.SetEnabled(false);
            File.Delete(path); history.SetEnabled(true);
        }
        using var restored = new HistoryWatchService(historyFile);
        Assert.Equal("opened", Assert.Single(restored.List()).Change);
        File.WriteAllText(path, "b"); restored.RecordDiskChange("modified", path, null, false);
        Assert.Equal("modified", Assert.Single(restored.List()).Change);
        File.Delete(path); restored.RecordDiskChange("deleted", path, null, false);
        Assert.Equal("deleted", Assert.Single(restored.List()).Change);
    }
}
