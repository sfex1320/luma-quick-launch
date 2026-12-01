using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;
public sealed class ClipboardBridgeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-clipboard-tests", Guid.NewGuid().ToString("N"));
    private readonly StateStore _store;
    private readonly FakeClient _client = new("dock");
    private readonly ClipboardFake _clipboard = new();
    private readonly BridgeRouter _router;
    public ClipboardBridgeTests()
    {
        Directory.CreateDirectory(_dir);
        Directory.CreateDirectory(Path.Combine(_dir, "target"));
        _store = new StateStore(_dir); _store.Load();
        var state = TestStates.OneProject("p", Path.Combine(_dir, "target"));
        Assert.Equal(SaveOutcome.Saved, _store.Save(state, 0).Outcome);
        _router = new(_store, new LaunchService(_store), new FakePicker(), new FakeWindows(), new ImmediateSync(), clipboard: _clipboard);
        _router.Attach(_client);
    }
    private async Task<JsonElement> Call(string method, object parameters)
    {
        var id = Guid.NewGuid().ToString("N");
        await _router.HandleMessage(_client, JsonSerializer.Serialize(new { protocol = 1, type = "request", id, method, @params = parameters }));
        return JsonDocument.Parse(_client.Sent.Last(s => s.Contains(id))).RootElement;
    }
    [Theory]
    [InlineData("copy")]
    [InlineData("move")]
    public async Task PasteConsumesConfirmedSnapshotAndPreservesLaterClipboard(string operation)
    {
        var file = Path.Combine(_dir, "source.txt"); File.WriteAllText(file, "actual content");
        _clipboard.Data = new([file], operation, 4);
        var prepared = await Call("clipboard.prepare", new { });
        var token = prepared.GetProperty("result").GetProperty("token").GetString();
        Assert.DoesNotContain(_dir.Replace("\\", "\\\\"), prepared.ToString());
        _clipboard.Data = new([Path.Combine(_dir, "unrelated.txt")], "copy", 5);
        var listing = await Call("folder.list", new { projectId = "p", itemId = "main" });
        var args = new { token, targetProject = "p", targetItem = "main", targetFolderId = listing.GetProperty("result").GetProperty("folderId").GetString() };
        var result = await Call("folder.paste", args);
        Assert.True(result.GetProperty("ok").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("result").GetProperty("completed").GetBoolean(), result.ToString());
        Assert.Equal("actual content", File.ReadAllText(Path.Combine(_dir, "target", "source.txt")));
        Assert.Equal(operation == "copy", File.Exists(file));
        Assert.False(_clipboard.Cleared);
        Assert.False((await Call("folder.paste", args)).GetProperty("ok").GetBoolean());
    }
    [Fact]
    public async Task OnlySavedIdsOrBoundCapabilitiesCanWriteClipboard()
    {
        var result = await Call("clipboard.write", new { operation = "copy", source = new { type = "saved", projectId = "p", itemId = "main" } });
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(Path.Combine(_dir, "target"), Assert.Single(_clipboard.Data.Paths));
        Assert.False((await Call("clipboard.write", new { operation = "move", source = new { type = "saved", projectId = "p", itemId = "unknown" } })).GetProperty("ok").GetBoolean());
        Assert.False((await Call("clipboard.write", new { operation = "copy", source = new { type = "saved", projectId = "p", itemId = "main", path = @"C:\other" } })).GetProperty("ok").GetBoolean());
        Assert.False((await Call("clipboard.write", new { operation = "copy", source = new { type = "search", resultId = "guessed" } })).GetProperty("ok").GetBoolean());
    }
    public void Dispose() { Directory.Delete(_dir, true); }
    private sealed class ClipboardFake : IFileClipboard
    {
        public FileClipboardData Data = new([], "copy", 0);
        public bool Cleared;
        public FileClipboardData Read() => Data;
        public void Write(string path, string operation) => Data = new([path], operation, Data.Sequence + 1);
        public void ClearIfUnchanged(uint sequence) { if (Data.Sequence == sequence) Cleared = true; }
    }
}
