using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;

public class OpeningReplyTests
{
    private sealed class ResultShell(ShellOpenResult result) : IShellExecutor
    {
        public int LaunchCount { get; private set; }
        public string? TryLaunch(string path) => throw new InvalidOperationException("detailed result must survive");
        public ShellOpenResult Open(string path, Func<bool>? stillAuthorized = null, ShellOpenPolicy? policy = null, CancellationToken cancellation = default)
        { LaunchCount++; return result; }
    }
    [Theory]
    [InlineData("newTab", true)]
    [InlineData("newWindow", true)]
    [InlineData(null, false)]
    public async Task SavedOpeningReturnsActualConfirmationAndDeduplicatesRequest(string? result, bool verified)
    {
        var dir = Path.Combine(Path.GetTempPath(), "luma-opening-reply-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new StateStore(dir); store.Load();
            var state = TestStates.OneProject("p", dir); state.Preferences.FolderRepeat = "new"; store.Save(state, 0);
            var shell = new ResultShell(ShellOpenResult.AcceptedRequest(result, verified));
            var launcher = new LaunchService(store, shell);
            var router = new BridgeRouter(store, launcher, new FakePicker(), new FakeWindows(), new ImmediateSync());
            var client = new FakeClient("dock"); router.Attach(client);
            const string request = """{"protocol":1,"type":"request","id":"same-request","method":"shell.openItem","params":{"projectId":"p","itemId":"main"}}""";
            await router.HandleMessage(client, request); await router.HandleMessage(client, request);
            using var response = JsonDocument.Parse(client.Sent.Last());
            var reply = response.RootElement.GetProperty("result");
            Assert.True(reply.TryGetProperty("openingResult", out var opening), "bridge must preserve the actual Shell result");
            Assert.Equal(result, opening.GetString());
            Assert.True(reply.TryGetProperty("verified", out var confirmation));
            Assert.Equal(verified, confirmation.GetBoolean());
            Assert.Equal(1, shell.LaunchCount);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
