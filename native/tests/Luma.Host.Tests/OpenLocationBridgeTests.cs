using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;

public class OpenLocationBridgeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-location-tests", Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public async Task 保存入口与目录令牌可打开父目录_页面路径被拒绝()
    {
        Directory.CreateDirectory(_dir);
        var root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "file.txt");
        File.WriteAllText(file, "content");
        var store = new StateStore(Path.Combine(_dir, "config"));
        store.Load();
        var state = TestStates.OneProject("proj", root);
        state.Projects[0].Items.Add(TestStates.Item("file", file, "file"));
        Assert.Equal(SaveOutcome.Saved, store.Save(state, 0).Outcome);
        var shell = new FakeShell();
        var folder = new FolderService(store, shell);
        var history = new HistoryWatchService(Path.Combine(_dir, "history.json"), shell, store: store);
        var router = new BridgeRouter(store, new LaunchService(store, shell), new FakePicker(), new FakeWindows(), new ImmediateSync(), folders: folder, history: history);
        var client = new FakeClient("dock");
        router.Attach(client);
        async Task<JsonElement> Send(string id, string method, string param)
        {
            await router.HandleMessage(client, $$"""{"protocol":1,"type":"request","id":"{{id}}","method":"{{method}}","params":{{param}}}""");
            return JsonDocument.Parse(client.Sent.Last()).RootElement.Clone();
        }

        var saved = await Send("s", "shell.openLocation", """{"source":{"type":"saved","projectId":"proj","itemId":"file"}}""");
        Assert.True(saved.GetProperty("ok").GetBoolean(), saved.ToString());
        Assert.Equal(root, shell.Launched[0]);

        var listed = await Send("l", "folder.list", """{"projectId":"proj","itemId":"main"}""");
        var entry = listed.GetProperty("result").GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("name").GetString() == "file.txt");
        var token = entry.GetProperty("id").GetString();
        var folderParams = JsonSerializer.Serialize(new { source = new { type = "folder", projectId = "proj", itemId = "main", entryId = token } });
        var folderLocation = await Send("f", "shell.openLocation", folderParams);
        Assert.True(folderLocation.GetProperty("ok").GetBoolean(), folderLocation.ToString());
        Assert.Equal(root, shell.Launched[1]);

        history.RecordOpened(file, "proj", "file", "file");
        var historyId = Assert.Single(history.List()).Id;
        var historyParams = JsonSerializer.Serialize(new { source = new { type = "history", id = historyId } });
        var historical = await Send("h", "shell.openLocation", historyParams);
        Assert.True(historical.GetProperty("ok").GetBoolean(), historical.ToString());
        Assert.Equal(root, shell.Launched[2]);

        var forgedHistory = await Send("hf", "shell.openLocation", """{"source":{"type":"history","id":"forged"}}""");
        Assert.False(forgedHistory.GetProperty("ok").GetBoolean());
        var forgedSearch = await Send("sf", "shell.openLocation", """{"source":{"type":"search","resultId":"forged"}}""");
        Assert.False(forgedSearch.GetProperty("ok").GetBoolean());

        var invalidParams = JsonSerializer.Serialize(new { source = new { type = "saved", projectId = "proj", itemId = "file", path = file } });
        var rejected = await Send("bad", "shell.openLocation", invalidParams);
        Assert.False(rejected.GetProperty("ok").GetBoolean());
        Assert.Equal(3, shell.Launched.Count);
        history.Dispose();
    }
}
