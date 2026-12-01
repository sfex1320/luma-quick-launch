using System.IO;
using Luma.Host.Services;
using Luma.Host.Bridge;
using Xunit;
using Path = System.IO.Path;

namespace Luma.Host.Tests;

public class HistoryWatchServiceTests : IDisposable
{
    private readonly string _dir;
    private readonly FakeShell _shell = new();

    public HistoryWatchServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "luma-history-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string FilePath => Path.Combine(_dir, HistoryWatchService.HistoryFileName);

    private HistoryWatchService Service() => new(FilePath, _shell, debounce: TimeSpan.FromMilliseconds(50));

    private static async Task<IReadOnlyList<HistoryEntry>> WaitForEntries(HistoryWatchService service, int count)
    {
        for (var i = 0; i < 100; i++)
        {
            var entries = service.List();
            if (entries.Count >= count) return entries;
            await Task.Delay(50);
        }
        return service.List();
    }

    [Fact]
    public async Task 监视根内新建文件_去抖后入列并触发广播()
    {
        var root = Path.Combine(_dir, "工作目录");
        Directory.CreateDirectory(root);
        using var service = Service();
        var broadcasts = 0;
        service.Changed += _ => Interlocked.Increment(ref broadcasts);
        service.Reconcile(new[] { ("proj", "item", root) });

        var file = Path.Combine(root, "设计稿.psd");
        File.WriteAllText(file, "v1");
        var entries = await WaitForEntries(service, 1);

        var entry = Assert.Single(entries);
        Assert.Equal("设计稿.psd", entry.Name);
        Assert.Equal("工作目录", entry.Directory);
        Assert.Equal("created", entry.Change);
        Assert.Equal("proj/item", entry.SourceKey);
        for (var i = 0; i < 100 && broadcasts < 1; i++) await Task.Delay(30); // Touch 与广播不原子，轮询等待
        Assert.True(broadcasts >= 1);
        Assert.True(File.Exists(FilePath), "持久化文件应已原子写入");
    }

    [Fact]
    public async Task 忽略临时与隐藏文件_根集合不变不重建()
    {
        var root = Path.Combine(_dir, "工作目录");
        Directory.CreateDirectory(root);
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        service.Reconcile(new[] { ("proj", "item", root) }); // 相同根：无操作

        File.WriteAllText(Path.Combine(root, "~$锁文件.tmp"), "lock");
        File.WriteAllText(Path.Combine(root, "scratch.tmp"), "tmp");
        var hidden = Path.Combine(root, "hidden.txt");
        File.WriteAllText(hidden, "h");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        await Task.Delay(400);

        Assert.Empty(service.List());
    }

    [Fact]
    public async Task 改名与删除_记录跟随更新()
    {
        var root = Path.Combine(_dir, "工作目录");
        Directory.CreateDirectory(root);
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });

        var original = Path.Combine(root, "旧名.txt");
        File.WriteAllText(original, "v1");
        await WaitForEntries(service, 1);

        var renamed = Path.Combine(root, "新名.txt");
        File.Move(original, renamed);
        for (var i = 0; i < 100 && (service.List().Count != 1 || service.List()[0].Change != "renamed"); i++)
            await Task.Delay(50);
        var entry = Assert.Single(service.List());
        Assert.Equal("新名.txt", entry.Name);
        Assert.Equal("renamed", entry.Change);

        File.Delete(renamed);
        for (var i = 0; i < 100 && service.List()[0].Change != "deleted"; i++) await Task.Delay(50);
        Assert.Equal("deleted", Assert.Single(service.List()).Change);
    }

    [Fact]
    public async Task 持久化_损坏按空处理_重启可读回()
    {
        var root = Path.Combine(_dir, "工作目录");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "笔记.txt");
        using (var service = Service())
        {
            service.Reconcile(new[] { ("proj", "item", root) });
            File.WriteAllText(file, "v1");
            await WaitForEntries(service, 1);
        }

        using (var reloaded = Service())
        {
            var entry = Assert.Single(reloaded.List());
            Assert.Equal("笔记.txt", entry.Name);
        }

        File.WriteAllText(FilePath, "{ 不是JSON");
        using (var corrupted = Service())
        {
            Assert.Empty(corrupted.List());
        }
    }

    [Fact]
    public async Task List惰性剔除_文件已不存在()
    {
        var root = Path.Combine(_dir, "工作目录");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "旧文件.txt");
        using (var service = Service())
        {
            service.Reconcile(new[] { ("proj", "item", root) });
            File.WriteAllText(file, "v1");
            await WaitForEntries(service, 1);
        }
        File.Delete(file);

        // 新实例：记录从持久化读回，List 时惰性标记删除。
        using var fresh = Service();
        Assert.Equal("deleted", Assert.Single(fresh.List()).Change);
    }

    [Fact]
    public async Task Open_越根拒绝_不触碰Shell()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        var tracked = Path.Combine(root, "逃逸.txt");
        File.WriteAllText(tracked, "v1");
        var entries = await WaitForEntries(service, 1);
        service.Reconcile(Array.Empty<(string, string, string)>()); // 最新偏好已无监看根

        var denied = service.Open(entries[0].Id, "file");
        Assert.False(denied.Accepted);
        Assert.Equal("ACCESS_DENIED", denied.ErrorCode);
        Assert.Empty(_shell.Launched);
    }

    [Fact]
    public async Task Open_file与folder_经有界Shell启动()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "报告.docx");
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(file, "v1");
        var entries = await WaitForEntries(service, 1);

        Assert.True(service.Open(entries[0].Id, "file").Accepted);
        Assert.True(service.Open(entries[0].Id, "folder").Accepted);
        Assert.Equal(new[] { file, root }, _shell.Launched);
    }

    [Fact]
    public async Task Open_文件已消失_返回指定中文错误并剔除记录()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "消失.txt");
        var probe = new FakeProbe();
        probe.Existing.Add(file);
        using var service = new HistoryWatchService(FilePath, _shell, probe, debounce: TimeSpan.FromMilliseconds(50));
        service.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(file, "v1");
        var entries = await WaitForEntries(service, 1);

        // 探针判定文件不存在（真实文件保留，监视器无事件，Open 路径确定）。
        probe.Existing.Remove(file);
        var outcome = service.Open(entries[0].Id, "file");
        Assert.False(outcome.Accepted);
        Assert.Equal("PATH_NOT_FOUND", outcome.ErrorCode);
        Assert.Equal("文件已移动或删除。", outcome.Message);
        Assert.Empty(_shell.Launched);
        Assert.Equal("deleted", Assert.Single(service.List()).Change);
    }

    [Fact]
    public async Task Remove与Clear_变更后广播并持久化()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(Path.Combine(root, "a.txt"), "1");
        File.WriteAllText(Path.Combine(root, "b.txt"), "2");
        var entries = await WaitForEntries(service, 2);

        var broadcasts = 0;
        service.Changed += _ => Interlocked.Increment(ref broadcasts);
        Assert.True(service.Remove(entries[0].Id));
        Assert.False(service.Remove(entries[0].Id));
        Assert.Single(service.List());
        Assert.True(service.Clear());
        Assert.Empty(service.List());
        Assert.True(broadcasts >= 2);
    }

    [Fact]
    public void 已保存目录打开_无监看根仍可持久化且来源改绑后拒绝启动()
    {
        var root = Path.Combine(_dir, "已保存目录");
        Directory.CreateDirectory(root);
        var store = new StateStore(Path.Combine(_dir, "config"));
        store.Load();
        var initialSave = store.Save(TestStates.OneProject("proj", root), 0);
        Assert.True(initialSave.Outcome == SaveOutcome.Saved, initialSave.Message);
        using var service = new HistoryWatchService(FilePath, _shell, store: store);
        service.RecordOpened(root, "proj", "main", "folder");
        var entry = Assert.Single(service.List());
        Assert.Equal("opened", entry.Change);
        Assert.Equal("folder", entry.Kind);
        Assert.NotNull(entry.LastOpened);
        Assert.True(service.Open(entry.Id, "file").Accepted);

        var changed = TestStates.OneProject("proj", Path.Combine(_dir, "other"));
        changed.Revision = 1;
        var changedSave = store.Save(changed, 1);
        Assert.True(changedSave.Outcome == SaveOutcome.Saved, changedSave.Message);
        var denied = service.Open(entry.Id, "file");
        Assert.False(denied.Accepted);
        Assert.Equal(ProtocolErrors.AccessDenied, denied.ErrorCode);
    }

    [Fact]
    public async Task 监看根文件夹和删除墓碑_记录目录种类并允许打开仍存在的父目录()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        var sub = Path.Combine(root, "子目录");
        Directory.CreateDirectory(sub);
        service.RecordDiskChange("created", sub, null, true);
        var entries = service.List();
        Assert.Equal("folder", entries[0].Kind);
        Directory.Delete(sub);
        service.RecordDiskChange("deleted", sub, null, true);
        var deleted = Assert.Single(service.List());
        Assert.Equal("deleted", deleted.Change);
        Assert.False(service.Open(deleted.Id, "file").Accepted);
        Assert.True(service.Open(deleted.Id, "folder").Accepted);
        Assert.Equal(root, Assert.Single(_shell.Launched));
    }

    [Fact]
    public void 未监看搜索打开_可作为原生签发历史保存并重开()
    {
        var path = Path.Combine(_dir, "搜索结果.txt");
        File.WriteAllText(path, "content");
        using var service = Service();
        service.RecordOpenedFromSearch(path, "file");
        var entry = Assert.Single(service.List());
        Assert.Equal("issued:search", entry.SourceKey);
        Assert.True(service.Open(entry.Id, "file").Accepted);
        Assert.Equal(path, Assert.Single(_shell.Launched));
    }

    [Fact]
    public void 原生移动离开监看根_目的记录仍可重开()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        var old = Path.Combine(root, "原文件.txt");
        var moved = Path.Combine(_dir, "移动后.txt");
        File.WriteAllText(old, "content");
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        service.RecordDiskChange("created", old, null, false);
        File.Move(old, moved);
        service.RecordDiskChange("moved", moved, old, false);
        var entry = Assert.Single(service.List());
        Assert.Equal("moved", entry.Change);
        Assert.Equal("issued:operation", entry.SourceKey);
        Assert.True(service.Open(entry.Id, "file").Accepted);
        Assert.Equal(moved, Assert.Single(_shell.Launched));
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("renamed")]
    public async Task 原生提交后真实监看事件_不覆盖移动或改名原因(string change)
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        var old = Path.Combine(root, "原文件.txt");
        var destination = Path.Combine(root, "新文件.txt");
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(old, "content");
        await WaitForEntries(service, 1);
        File.Move(old, destination);
        service.RecordDiskChange(change, destination, old, false);
        await Task.Delay(300); // 越过测试去抖，覆盖真实 watcher 的迟到通知。
        var entry = Assert.Single(service.List());
        Assert.Equal(destination, entry.FullPath);
        Assert.Equal(change, entry.Change);
    }

    [Fact]
    public async Task 移动后立即保存与删除_真实监看事件仍被记录()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        var old = Path.Combine(root, "原文件.txt");
        var moved = Path.Combine(root, "新文件.txt");
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(old, "v1");
        await WaitForEntries(service, 1);
        File.Move(old, moved);
        service.RecordDiskChange("moved", moved, old, false);
        await Task.Delay(100);
        File.WriteAllText(moved, "v2-with-a-new-size");
        for (var i = 0; i < 100 && service.List()[0].Change != "modified"; i++) await Task.Delay(50);
        Assert.Equal("modified", service.List()[0].Change);
        File.Delete(moved);
        for (var i = 0; i < 100 && service.List()[0].Change != "deleted"; i++) await Task.Delay(50);
        Assert.Equal("deleted", service.List()[0].Change);
    }

    [Fact]
    public async Task 外部目录创建跨父改名删除_真实监看事件依次记录()
    {
        var root = Path.Combine(_dir, "监看根");
        var parent = Path.Combine(root, "父目录");
        Directory.CreateDirectory(parent);
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        var original = Path.Combine(root, "原目录");
        Directory.CreateDirectory(original);
        for (var i = 0; i < 100 && !service.List().Any(e => e.FullPath == original); i++) await Task.Delay(50);
        Assert.Contains(service.List(), e => e.FullPath == original && e.Kind == "folder" && e.Change == "created");
        var moved = Path.Combine(parent, "移入目录");
        Directory.Move(original, moved);
        for (var i = 0; i < 100 && !service.List().Any(e => e.FullPath == moved); i++) await Task.Delay(50);
        // Windows may report an external cross-parent move as Renamed or as Created+Deleted.
        // Without a reliable file identity, the latter must not be guessed into a move.
        Assert.Contains(service.List(), e => e.FullPath == moved && e.Kind == "folder" && e.Change is "moved" or "created");
        Directory.Delete(moved);
        for (var i = 0; i < 100 && !service.List().Any(e => e.FullPath == moved && e.Change == "deleted"); i++) await Task.Delay(50);
        Assert.Contains(service.List(), e => e.FullPath == moved && e.Kind == "folder" && e.Change == "deleted");
    }

    [Fact]
    public async Task 取消监看会清理待处理事件_迟到回调不入列()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        using var service = new HistoryWatchService(FilePath, _shell, debounce: TimeSpan.FromMilliseconds(600));
        service.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(Path.Combine(root, "待处理.txt"), "content");
        await Task.Delay(100);
        service.Reconcile(Array.Empty<(string, string, string)>());
        await Task.Delay(700);
        Assert.Empty(service.List());
    }

    [Fact]
    public void 原生目录移出监看根_子记录来源随之改为原生签发()
    {
        var root = Path.Combine(_dir, "监看根");
        var oldDir = Path.Combine(root, "旧目录");
        var newDir = Path.Combine(_dir, "新目录");
        Directory.CreateDirectory(oldDir);
        var child = Path.Combine(oldDir, "child.txt");
        File.WriteAllText(child, "content");
        using var service = Service();
        service.Reconcile(new[] { ("proj", "item", root) });
        service.RecordDiskChange("created", child, null, false);
        Directory.Move(oldDir, newDir);
        service.RecordDiskChange("moved", newDir, oldDir, true);
        var descendant = service.List().Single(e => e.Name == "child.txt");
        Assert.Equal("issued:operation", descendant.SourceKey);
        Assert.Equal("moved", descendant.Change);
        Assert.True(service.Open(descendant.Id, "file").Accepted);
    }
}
