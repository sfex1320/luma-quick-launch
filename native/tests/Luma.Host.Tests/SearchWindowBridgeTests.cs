using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
using Path = System.IO.Path;

namespace Luma.Host.Tests;

/// <summary>search.window / search.openUrl / history.* 的桥接参数校验与客户端限制。</summary>
public class SearchWindowBridgeTests : IDisposable
{
    private readonly string _dir;
    private readonly StateStore _store;
    private readonly BridgeRouter _router;
    private readonly FakeClient _search;
    private readonly FakeClient _dock;
    private readonly FakeWindows _windows;
    private readonly FakeShell _shell;
    private readonly HistoryWatchService _history;

    public SearchWindowBridgeTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "luma-search-bridge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = new StateStore(_dir);
        _store.Load();
        _shell = new FakeShell();
        _windows = new FakeWindows();
        _history = new HistoryWatchService(Path.Combine(_dir, HistoryWatchService.HistoryFileName), _shell, debounce: TimeSpan.FromMilliseconds(20));
        _router = new BridgeRouter(_store, new LaunchService(_store, _shell, new FakeProbe(), TimeSpan.FromMilliseconds(300)),
            new FakePicker(), _windows, new ImmediateSync(), history: _history);
        _search = new FakeClient("search");
        _dock = new FakeClient("dock");
        _router.Attach(_search);
        _router.Attach(_dock);
    }

    public void Dispose()
    {
        _history.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string Request(string id, string method, string paramsJson = "{}") =>
        $$"""{"protocol":1,"type":"request","id":"{{id}}","method":"{{method}}","params":{{paramsJson}}}""";

    private async Task<JsonElement> Send(FakeClient from, string raw)
    {
        await _router.HandleMessage(from, raw);
        var requestId = JsonDocument.Parse(raw).RootElement.GetProperty("id").GetString();
        var last = from.Sent.ToArray().LastOrDefault(message => JsonDocument.Parse(message).RootElement.TryGetProperty("id", out var id) && id.GetString() == requestId) ?? throw new InvalidOperationException("没有收到应答");
        return JsonDocument.Parse(last).RootElement.Clone();
    }

    [Fact]
    public async Task search_window_非search客户端_拒绝()
    {
        var response = await Send(_dock, Request("w1", "search.window", """{"action":"minimize"}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_REQUEST", response.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("仅搜索窗", response.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(_windows.SearchActions);
    }

    [Theory]
    [InlineData("""{"action":"close"}""")]
    [InlineData("""{"action":1}""")]
    [InlineData("""{"action":"drag","extra":1}""")]
    [InlineData("""{}""")]
    public async Task search_window_非法action或字段_拒绝(string paramsJson)
    {
        var response = await Send(_search, Request("w2", "search.window", paramsJson));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_REQUEST", response.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(_windows.SearchActions);
    }

    [Theory]
    [InlineData("drag")]
    [InlineData("minimize")]
    [InlineData("maximize")]
    public async Task search_window_合法动作_转发给宿主窗口(string action)
    {
        var response = await Send(_search, Request("w3", "search.window", $$"""{"action":"{{action}}"}"""));
        Assert.True(response.GetProperty("ok").GetBoolean(), response.ToString());
        Assert.True(response.GetProperty("result").GetProperty("accepted").GetBoolean());
        Assert.Equal(new[] { action }, _windows.SearchActions);
    }

    [Fact]
    public async Task search_window_窗口已关闭_accepted为false()
    {
        _windows.SearchActionResult = false;
        var response = await Send(_search, Request("w4", "search.window", """{"action":"minimize"}"""));
        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.False(response.GetProperty("result").GetProperty("accepted").GetBoolean());
    }

    [Fact]
    public async Task search_openUrl_非search客户端_拒绝()
    {
        var response = await Send(_dock, Request("u1", "search.openUrl", """{"url":"https://example.com"}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Empty(_shell.Launched);
    }

    [Theory]
    [InlineData("""{"url":"ftp://example.com/file"}""")]
    [InlineData("""{"url":"javascript:alert(1)"}""")]
    [InlineData("""{"url":"not a url"}""")]
    [InlineData("""{"url":""}""")]
    public async Task search_openUrl_非http或非法地址_拒绝(string paramsJson)
    {
        var response = await Send(_search, Request("u2", "search.openUrl", paramsJson));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_REQUEST", response.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(_shell.Launched);
    }

    [Fact]
    public async Task search_openUrl_超过2048字符_拒绝()
    {
        var url = "https://example.com/" + new string('a', 2050);
        var response = await Send(_search, Request("u3", "search.openUrl", $$"""{"url":"{{url}}"}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Empty(_shell.Launched);
    }

    [Fact]
    public async Task search_openUrl_合法地址_经有界Shell打开默认浏览器()
    {
        var response = await Send(_search, Request("u4", "search.openUrl", """{"url":"https://example.com/docs?id=1"}"""));
        Assert.True(response.GetProperty("ok").GetBoolean(), response.ToString());
        Assert.True(response.GetProperty("result").GetProperty("accepted").GetBoolean());
        Assert.Equal(new[] { "https://example.com/docs?id=1" }, _shell.Launched);
    }

    [Fact]
    public async Task search_openUrl_Shell失败_映射中文错误()
    {
        _shell.FailWith = "系统无法打开该路径，请检查文件关联或路径是否有效。";
        var response = await Send(_search, Request("u5", "search.openUrl", """{"url":"https://example.com"}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("ACCESS_DENIED", response.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task history_list_空历史_返回空数组()
    {
        var response = await Send(_dock, Request("h1", "history.list"));
        Assert.True(response.GetProperty("ok").GetBoolean(), response.ToString());
        Assert.Empty(response.GetProperty("result").GetProperty("entries").EnumerateArray());
    }

    [Theory]
    [InlineData("""{"id":"x"}""")]            // 多余字段
    [InlineData("""{"id":"x","target":"open"}""")] // 非法 target
    [InlineData("""{"target":"file"}""")]      // 缺 id
    public async Task history_open_参数非法_拒绝(string paramsJson)
    {
        var response = await Send(_dock, Request("h2", "history.open", paramsJson));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_REQUEST", response.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task history_open_id超长_拒绝()
    {
        var response = await Send(_dock, Request("h3", "history.open", $$"""{"id":"{{new string('x', 65)}}","target":"file"}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task history_remove_参数非法_拒绝()
    {
        var response = await Send(_dock, Request("h4", "history.remove", """{"id":"x","extra":1}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
        Assert.Equal("INVALID_REQUEST", response.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task history_list_带字段_拒绝()
    {
        var response = await Send(_dock, Request("h5", "history.list", """{"extra":1}"""));
        Assert.False(response.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task history_remove_不存在记录_accepted为false()
    {
        var response = await Send(_dock, Request("h6", "history.remove", """{"id":"ghost"}"""));
        Assert.True(response.GetProperty("ok").GetBoolean());
        Assert.False(response.GetProperty("result").GetProperty("accepted").GetBoolean());
    }

    [Fact]
    public async Task history_全流程_记录广播不含fullPath_打开并清除()
    {
        var root = Path.Combine(_dir, "监看根");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "方案.key");
        _history.Reconcile(new[] { ("proj", "item", root) });
        File.WriteAllText(file, "v1");
        for (var i = 0; i < 200 && _history.List().Count == 0; i++) await Task.Delay(50);
        var entry = Assert.Single(_history.List());

        _search.Sent.Clear();
        _dock.Sent.Clear();
        var listed = await Send(_dock, Request("h7", "history.list"));
        var wire = Assert.Single(listed.GetProperty("result").GetProperty("entries").EnumerateArray());
        Assert.Equal("方案.key", wire.GetProperty("name").GetString());
        Assert.Equal("监看根", wire.GetProperty("directory").GetString());
        Assert.Equal("created", wire.GetProperty("change").GetString());
        Assert.Equal("proj/item", wire.GetProperty("sourceKey").GetString());
        Assert.False(wire.EnumerateObject().Any(p => p.Name == "fullPath"), "线格式绝不能包含 fullPath");
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}[+-]\d{2}:\d{2}$", wire.GetProperty("time").GetString()!);

        var opened = await Send(_search, Request("h8", "history.open", $$"""{"id":"{{entry.Id}}","target":"folder"}"""));
        Assert.True(opened.GetProperty("ok").GetBoolean(), opened.ToString());
        Assert.Equal(new[] { root }, _shell.Launched);

        var cleared = await Send(_dock, Request("h9", "history.clear"));
        Assert.True(cleared.GetProperty("result").GetProperty("accepted").GetBoolean());
        Assert.Empty(_history.List());
        // 变化后广播 history.changed 到全部客户端
        foreach (var client in new[] { _search, _dock })
            Assert.Contains(client.Sent, payload => payload.Contains("\"event\":\"history.changed\""));
    }
}
