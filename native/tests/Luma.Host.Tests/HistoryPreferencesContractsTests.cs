using System.Text.Json;
using Luma.Host.Bridge;
using Xunit;

namespace Luma.Host.Tests;

/// <summary>preferences.menuView / historySources：DTO 往返与 StateValidator 校验。</summary>
public class HistoryPreferencesContractsTests
{
    [Fact]
    public void 可选字段_序列化反序列化_往返一致()
    {
        var state = TestStates.OneProject("atelier", "D:\\Projects\\Atelier");
        state.Preferences.MenuView = "compact";
        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "atelier", ItemId = "main" },
        };

        var json = JsonSerializer.Serialize(state, ContractsJson.Options);
        Assert.Contains("\"menuView\":\"compact\"", json);
        Assert.Contains("\"historySources\":[{\"projectId\":\"atelier\",\"itemId\":\"main\"}]", json);

        var restored = JsonSerializer.Deserialize<AppState>(json, ContractsJson.Options)!;
        Assert.Equal("compact", restored.Preferences.MenuView);
        var source = Assert.Single(restored.Preferences.HistorySources!);
        Assert.Equal("atelier", source.ProjectId);
        Assert.Equal("main", source.ItemId);
        Assert.Empty(StateValidator.Validate(restored));
    }

    [Fact]
    public void 缺省字段_不写入JSON_保持empty_state不变()
    {
        var json = JsonSerializer.Serialize(StateValidator.EmptyState(), ContractsJson.Options);
        Assert.DoesNotContain("menuView", json);
        Assert.DoesNotContain("historySources", json);
    }

    [Fact]
    public void 未知字段_反序列化拒绝()
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<HistorySource>("""{"projectId":"a","itemId":"b","extra":1}""", ContractsJson.Options));
    }

    [Fact]
    public void 非法menuView_校验拒绝()
    {
        var state = TestStates.OneProject("atelier", "D:\\A");
        state.Preferences.MenuView = "masonry";
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("菜单视图"));
        state.Preferences.MenuView = "grid";
        Assert.Empty(StateValidator.Validate(state));
    }

    [Fact]
    public void 监看来源_超过8个_拒绝()
    {
        var state = TestStates.OneProject("atelier", "D:\\A");
        state.Preferences.HistorySources = Enumerable.Range(0, 9)
            .Select(i => new HistorySource { ProjectId = "atelier", ItemId = "main" }).ToList();
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("最多 8"));
    }

    [Fact]
    public void 监看来源_重复组合_拒绝()
    {
        var state = TestStates.OneProject("atelier", "D:\\A");
        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "atelier", ItemId = "main" },
            new() { ProjectId = "atelier", ItemId = "main" },
        };
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("已在最近历史监看中"));
    }

    [Fact]
    public void 监看来源_空白或超长id_拒绝()
    {
        var state = TestStates.OneProject("atelier", "D:\\A");
        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "  ", ItemId = "main" },
        };
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("编号无效"));
        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "atelier", ItemId = new string('x', 201) },
        };
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("编号无效"));
    }

    [Fact]
    public void 监看来源_引用不存在或非文件夹_拒绝并给出指定中文错误()
    {
        var state = TestStates.OneProject("atelier", "D:\\A");
        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "atelier", ItemId = "ghost" },
        };
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("最近历史监看只能绑定已保存的文件夹入口"));

        state = TestStates.OneProject("atelier", "D:\\A");
        state.Projects[0].Items.Add(TestStates.Item("doc", "D:\\A\\说明.txt", "file"));
        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "atelier", ItemId = "doc" },
        };
        Assert.Contains(StateValidator.Validate(state), e => e.Contains("最近历史监看只能绑定已保存的文件夹入口"));

        state.Preferences.HistorySources = new List<HistorySource>
        {
            new() { ProjectId = "atelier", ItemId = "main" },
        };
        Assert.Empty(StateValidator.Validate(state));
    }
}
