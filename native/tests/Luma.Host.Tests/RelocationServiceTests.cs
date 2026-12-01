using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
using Path = System.IO.Path;

namespace Luma.Host.Tests;

/// <summary>RelocationService：唯一匹配采纳 / 歧义拒绝 / 无匹配拒绝 / 60 秒负缓存 / 索引不可用不缓存。</summary>
public class RelocationServiceTests
{
    private sealed class FakeIndex : IWindowsSearchProvider
    {
        public List<IndexedSearchItem> Rows { get; } = new();
        public int Calls { get; private set; }
        public bool Throw { get; set; }
        public Task<IReadOnlyList<IndexedSearchItem>> QueryAsync(string query, string scope, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throw) throw new InvalidOperationException("索引不可用。");
            return Task.FromResult<IReadOnlyList<IndexedSearchItem>>(Rows.ToArray());
        }
    }

    private readonly FakeIndex _index = new();
    private RelocationService Service() => new(_index);

    [Fact]
    public async Task StaleOriginalIndexRowDoesNotMakeNewLocationAmbiguous()
    {
        _index.Rows.Add(new("report", @"C:\old\parent\report.txt", "file"));
        _index.Rows.Add(new("report", @"D:\new\parent\report.txt", "file"));
        Assert.Equal(@"D:\new\parent\report.txt", await Service().RelocateAsync(@"C:\old\parent\report.txt", "file"));
    }
    private sealed class BlockedIndex : IWindowsSearchProvider
    {
        public Task<IReadOnlyList<IndexedSearchItem>> QueryAsync(string query, string scope, CancellationToken token) => new TaskCompletionSource<IReadOnlyList<IndexedSearchItem>>().Task;
    }
    [Fact]
    public async Task ProviderIgnoringCancellationStillReturnsWithinTimeout()
    {
        var service = new RelocationService(new BlockedIndex(), timeout: TimeSpan.FromMilliseconds(20));
        Assert.Null(await service.RelocateAsync(@"C:\parent\report.txt", "file").WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task 唯一候选_文件名扩展名父目录全同_采纳()
    {
        _index.Rows.Add(new IndexedSearchItem("报告", "E:\\新位置\\工作\\报告.docx", "file"));
        _index.Rows.Add(new IndexedSearchItem("报告", "E:\\其他\\报告.docx", "file")); // 父目录不同：剔除
        var result = await Service().RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file");
        Assert.Equal("E:\\新位置\\工作\\报告.docx", result);
    }

    [Fact]
    public async Task 类型不一致_剔除()
    {
        _index.Rows.Add(new IndexedSearchItem("素材", "E:\\新位置\\工作\\素材", "folder"));
        var result = await Service().RelocateAsync("D:\\旧位置\\工作\\素材", "file");
        Assert.Null(result);
    }

    [Fact]
    public async Task 扩展名不同_剔除()
    {
        _index.Rows.Add(new IndexedSearchItem("报告", "E:\\新位置\\工作\\报告.pdf", "file"));
        Assert.Null(await Service().RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
    }

    [Fact]
    public async Task 多个候选_歧义拒绝并写负缓存()
    {
        _index.Rows.Add(new IndexedSearchItem("a", "E:\\x\\工作\\报告.docx", "file"));
        _index.Rows.Add(new IndexedSearchItem("b", "E:\\y\\工作\\报告.docx", "file"));
        var service = Service();
        Assert.Null(await service.RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
        Assert.Null(await service.RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
        Assert.Equal(1, _index.Calls); // 60 秒内不重复查询
    }

    [Fact]
    public async Task 无匹配_拒绝并写负缓存()
    {
        var service = Service();
        Assert.Null(await service.RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
        Assert.Null(await service.RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
        Assert.Equal(1, _index.Calls);
    }

    [Fact]
    public async Task 索引不可用_不算确定结论_不写负缓存()
    {
        _index.Throw = true;
        var service = Service();
        Assert.Null(await service.RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
        Assert.Null(await service.RelocateAsync("D:\\旧位置\\工作\\报告.docx", "file"));
        Assert.Equal(2, _index.Calls);
    }

    [Fact]
    public async Task 文件夹入口_仅接受目录候选()
    {
        _index.Rows.Add(new IndexedSearchItem("素材", "E:\\新\\工作\\素材", "folder"));
        _index.Rows.Add(new IndexedSearchItem("素材", "E:\\新\\工作\\素材.zip", "file")); // 名字不同：剔除
        var result = await Service().RelocateAsync("D:\\旧\\工作\\素材", "folder");
        Assert.Equal("E:\\新\\工作\\素材", result);
    }
}

/// <summary>LaunchService × RelocationService：探针失败后的自动改绑与冲突回退。</summary>
public class LaunchRelocationTests : IDisposable
{
    private readonly string _dir;
    private readonly StateStore _store;
    private readonly FakeShell _shell = new();
    private readonly FakeProbe _probe = new();
    private readonly FakeIndexForLaunch _index = new();

    private sealed class FakeIndexForLaunch : IWindowsSearchProvider
    {
        public List<IndexedSearchItem> Rows { get; } = new();
        public int Calls { get; private set; }
        public Task<IReadOnlyList<IndexedSearchItem>> QueryAsync(string query, string scope, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<IndexedSearchItem>>(Rows.ToArray());
        }
    }

    public LaunchRelocationTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "luma-relocation-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = new StateStore(_dir);
        _store.Load();
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private LaunchService Service()
    {
        SaveProject("atelier", "D:\\旧位置\\工作\\报告.docx");
        return new LaunchService(_store, _shell, _probe, TimeSpan.FromMilliseconds(300), new RelocationService(_index));
    }

    private void SaveProject(string projectId, string path)
    {
        var state = TestStates.OneProject(projectId, path);
        state.Projects[0].Items[0].Kind = "file";
        state.Revision = _store.Current.Revision;
        Assert.Equal(SaveOutcome.Saved, _store.Save(state, _store.Current.Revision).Outcome);
    }

    [Fact]
    public void BrowseRepairsMissingRootWithoutLaunchingAnything()
    {
        var state = TestStates.OneProject("p", @"C:\old\parent\project");
        Assert.Equal(SaveOutcome.Saved, _store.Save(state, _store.Current.Revision).Outcome);
        _index.Rows.Add(new("project", @"D:\new\parent\project", "folder"));
        _probe.Existing.Add(@"D:\new\parent\project");
        var launcher = new LaunchService(_store, _shell, _probe, relocation: new RelocationService(_index));
        launcher.RepairFolderForBrowse("p", "main");
        Assert.Empty(_shell.Launched);
        Assert.Equal(@"D:\new\parent\project", _store.Current.Projects[0].Items[0].Path);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SuccessfulRelocationPreservesActionsAndAllWorkflowBindingsOnReload(bool shortcut, bool otherProject)
    {
        var state = TestStates.OneProject("p", @"C:\old\parent\report.txt");
        state.Projects[0].Items[0].Kind = "file";
        state.Projects[0].WorkflowId = "a";
        state.Actions = [ActionGraphTests.Valid()];
        if (shortcut)
            state.Preferences.Shortcuts = [new() { Id="workflow", Code="KeyW", Ctrl=true, Scope="global", Action="workflow", WorkflowId="a" }];
        if (otherProject)
        {
            var other = TestStates.OneProject("other", @"C:\other").Projects[0];
            other.WorkflowId = "a";
            state.Projects.Add(other);
        }
        var actionsJson = JsonSerializer.Serialize(state.Actions, ContractsJson.Options);
        Assert.Equal(SaveOutcome.Saved, _store.Save(state, 0).Outcome);
        _index.Rows.Add(new("report", @"D:\new\parent\report.txt", "file"));
        _probe.Existing.Add(@"D:\new\parent\report.txt");
        var launcher = new LaunchService(_store, _shell, _probe, relocation: new RelocationService(_index));

        Assert.True(launcher.OpenItem("relocate-actions", "p", "main").Accepted);
        var reload = new StateStore(_dir);
        Assert.Equal(StoreOutcome.Loaded, reload.Load().Outcome);
        Assert.Equal(2, reload.Current.Revision);
        Assert.Equal(@"D:\new\parent\report.txt", reload.Current.Projects[0].Items[0].Path);
        Assert.Equal(actionsJson, JsonSerializer.Serialize(reload.Current.Actions, ContractsJson.Options));
        Assert.Equal("a", reload.Current.Projects[0].WorkflowId);
        if (shortcut) Assert.Equal("a", Assert.Single(reload.Current.Preferences.Shortcuts!).WorkflowId);
        if (otherProject) Assert.Equal("a", reload.Current.Projects.Single(p => p.Id == "other").WorkflowId);
        Assert.Equal(new[] { @"D:\new\parent\report.txt" }, _shell.Launched);
    }

    [Fact]
    public void ConcurrentManualRebindIsNotOverwrittenByRelocationRetry()
    {
        var service = Service();
        _index.Rows.Add(new("报告", @"E:\新位置\工作\报告.docx", "file"));
        _probe.Existing.Add(@"E:\新位置\工作\报告.docx");
        service.SaveHook = (_, _) => { SaveProject("atelier", @"D:\manual.docx"); return SaveResult.Conflict(); };
        Assert.False(service.OpenItem("r", "atelier", "main").Accepted);
        Assert.Equal(@"D:\manual.docx", _store.Current.Projects[0].Items[0].Path);
        Assert.Empty(_shell.Launched);
    }

    [Fact]
    public void 唯一候选_用新路径启动并改绑StateStore()
    {
        var service = Service();
        _index.Rows.Add(new IndexedSearchItem("报告", "E:\\新位置\\工作\\报告.docx", "file"));
        _probe.Existing.Add("E:\\新位置\\工作\\报告.docx");
        var repaired = 0;
        service.StateRepaired += _ => repaired++;

        var outcome = service.OpenItem("relocate-1", "atelier", "main");
        Assert.True(outcome.Accepted, outcome.Message);
        Assert.Equal(new[] { "E:\\新位置\\工作\\报告.docx" }, _shell.Launched);
        Assert.Equal("E:\\新位置\\工作\\报告.docx", _store.Current.Projects[0].Items[0].Path);
        Assert.Equal(1, repaired);
    }

    [Fact]
    public void 无候选_维持原PATH_NOT_FOUND错误()
    {
        var service = Service();
        var outcome = service.OpenItem("relocate-2", "atelier", "main");
        Assert.False(outcome.Accepted);
        Assert.Equal("PATH_NOT_FOUND", outcome.ErrorCode);
        Assert.Equal("文件夹或文件已移动、不可达，请重新设置路径。", outcome.Message);
        Assert.Empty(_shell.Launched);
        Assert.Equal("D:\\旧位置\\工作\\报告.docx", _store.Current.Projects[0].Items[0].Path);
    }

    [Fact]
    public void lnk路径_交给Shell解析_不查询索引()
    {
        SaveProject("atelier", "D:\\旧位置\\工作\\报告.docx - 快捷方式.lnk");
        var service = new LaunchService(_store, _shell, _probe, TimeSpan.FromMilliseconds(300), new RelocationService(_index));
        var outcome = service.OpenItem("relocate-3", "atelier", "main");
        Assert.False(outcome.Accepted);
        Assert.Equal("PATH_NOT_FOUND", outcome.ErrorCode);
        Assert.Equal(0, _index.Calls);
    }

    [Fact]
    public void 改绑保存持续冲突_只启动不改绑()
    {
        var service = Service();
        _index.Rows.Add(new IndexedSearchItem("报告", "E:\\新位置\\工作\\报告.docx", "file"));
        _probe.Existing.Add("E:\\新位置\\工作\\报告.docx");
        service.SaveHook = (_, _) => SaveResult.Conflict();

        var outcome = service.OpenItem("relocate-4", "atelier", "main");
        Assert.True(outcome.Accepted, outcome.Message);
        Assert.Equal(new[] { "E:\\新位置\\工作\\报告.docx" }, _shell.Launched);
        Assert.Equal("D:\\旧位置\\工作\\报告.docx", _store.Current.Projects[0].Items[0].Path); // 未改绑
    }

    [Fact]
    public void 改绑保存首次冲突_重载重试一次后成功且保留他人修改()
    {
        var service = Service();
        _index.Rows.Add(new IndexedSearchItem("报告", "E:\\新位置\\工作\\报告.docx", "file"));
        _probe.Existing.Add("E:\\新位置\\工作\\报告.docx");
        var attempts = 0;
        service.SaveHook = (state, expected) =>
        {
            attempts++;
            if (attempts == 1)
            {
                // 模拟其他窗口抢先保存：真实推进 revision，使第一次修复过期。
                var external = TestStates.OneProject("atelier", "D:\\旧位置\\工作\\报告.docx");
                external.Projects[0].Items[0].Kind = "file";
                external.Projects[0].Description = "其他窗口的保存";
                external.Revision = _store.Current.Revision;
                Assert.Equal(SaveOutcome.Saved, _store.Save(external, external.Revision).Outcome);
                return SaveResult.Conflict();
            }
            return _store.Save(state, expected);
        };

        var outcome = service.OpenItem("relocate-5", "atelier", "main");
        Assert.True(outcome.Accepted, outcome.Message);
        Assert.Equal(2, attempts);
        Assert.Equal("E:\\新位置\\工作\\报告.docx", _store.Current.Projects[0].Items[0].Path);
        Assert.Equal("其他窗口的保存", _store.Current.Projects[0].Description); // 不丢失他人修改
    }
}
