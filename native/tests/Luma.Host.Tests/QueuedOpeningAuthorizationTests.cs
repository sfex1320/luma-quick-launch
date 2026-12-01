using System.IO;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;
namespace Luma.Host.Tests;

public class QueuedOpeningAuthorizationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-queued-auth-" + Guid.NewGuid().ToString("N"));
    public QueuedOpeningAuthorizationTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private sealed class QueuedShell(Action beforeEffect) : IShellExecutor
    {
        public List<string> Effects = new();
        public int LaunchCount => Effects.Count;
        public string? TryLaunch(string path) => throw new InvalidOperationException("use detailed opening");
        public ShellOpenResult Open(string path, Func<bool>? stillAuthorized = null, ShellOpenPolicy? policy = null, CancellationToken cancellation = default)
        {
            beforeEffect(); // simulate a request waiting on the shared worker
            foreach (var effect in new[] { "activate", "launch", "navigate" })
            {
                if (stillAuthorized?.Invoke() == false) return ShellOpenResult.Fail("revoked");
                Effects.Add(effect + ":" + path);
            }
            return ShellOpenResult.AcceptedRequest();
        }
    }
    private StateStore Store(string path)
    { var store = new StateStore(Path.Combine(_dir, Guid.NewGuid().ToString("N"))); store.Load(); Save(store, path); return store; }
    private static void Save(StateStore store, string? path)
    { var state = path is null ? TestStates.Empty() : TestStates.OneProject("p", path); state.Revision = store.Current.Revision; Assert.Equal(SaveOutcome.Saved, store.Save(state, state.Revision).Outcome); }
    [Theory]
    [InlineData(false, "folder")]
    [InlineData(true, "folder")]
    [InlineData(false, "file")]
    [InlineData(true, "file")]
    public async Task SavedSearchRequestCannotFollowQueuedSourceRemovalOrRebind(bool rebind, string target)
    {
        var path = Path.Combine(_dir, "original"); Directory.CreateDirectory(path); var store = Store(path);
        var shell = new QueuedShell(() => Save(store, rebind ? Path.Combine(_dir, "replacement") : null));
        var search = new SearchService(store, shell: shell);
        var cap = Assert.Single((await search.QueryAsync("a", "", "shortcuts")).Results);
        Assert.False(search.Open("a", "req", cap.Id, target).Accepted);
        Assert.Empty(shell.Effects);
    }
    [Theory]
    [InlineData("folder")]
    [InlineData("file")]
    public async Task SearchCapabilityExpiryWhileQueuedCannotCauseExternalEffect(string target)
    {
        var path = Path.Combine(_dir, "original"); Directory.CreateDirectory(path); var store = Store(path); var now = DateTimeOffset.UtcNow;
        var shell = new QueuedShell(() => now = now.AddMinutes(6));
        var search = new SearchService(store, shell: shell, clock: () => now);
        var cap = Assert.Single((await search.QueryAsync("a", "", "shortcuts")).Results);
        Assert.False(search.Open("a", "req", cap.Id, target).Accepted);
        Assert.Empty(shell.Effects);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HistoricalSavedSourceCannotBeRemovedOrReboundWhileQueued(bool rebind)
    {
        var path = Path.Combine(_dir, "original"); Directory.CreateDirectory(path); var store = Store(path);
        var shell = new QueuedShell(() => Save(store, rebind ? Path.Combine(_dir, "replacement") : null));
        using var history = new HistoryWatchService(Path.Combine(_dir, "history.json"), shell: shell, store: store);
        history.RecordOpened(path, "p", "main", "folder");
        var id = Assert.Single(history.List()).Id;
        Assert.False(history.Open(id, "folder").Accepted); Assert.Empty(shell.Effects);
    }
    [Fact]
    public void RemovedHistoryMonitoringRootCannotAuthorizeQueuedEntry()
    {
        var path = Path.Combine(_dir, "original"); Directory.CreateDirectory(path);
        var child = Path.Combine(path, "child.txt"); File.WriteAllText(child, "a");
        HistoryWatchService? history = null;
        var shell = new QueuedShell(() => history!.Reconcile(Array.Empty<(string, string, string)>()));
        using (history = new HistoryWatchService(Path.Combine(_dir, "history.json"), shell: shell))
        {
            history.Reconcile(new[] { ("p", "main", path) }); history.RecordOpened(child, "p", "main", "file");
            Assert.False(history.Open(Assert.Single(history.List()).Id, "folder").Accepted); Assert.Empty(shell.Effects);
        }
    }
    private static void Watch(StateStore store, string root)
    {
        var state = TestStates.OneProject("p", root); state.Revision = store.Current.Revision;
        state.Preferences.HistorySources = new() { new() { ProjectId = "p", ItemId = "main" } };
        Assert.Equal(SaveOutcome.Saved, store.Save(state, state.Revision).Outcome);
    }
    [Fact]
    public void AuthoritativeSourceRemovalRevokesQueuedChildBeforeAsyncReconcile()
    {
        var root = Path.Combine(_dir, "watched"); Directory.CreateDirectory(root);
        var child = Path.Combine(root, "child.txt"); File.WriteAllText(child, "a");
        var store = Store(root); Watch(store, root);
        var shell = new QueuedShell(() =>
        {
            var next = TestStates.OneProject("p", root); next.Revision = store.Current.Revision;
            next.Preferences.HistorySources = new();
            Assert.Equal(SaveOutcome.Saved, store.Save(next, next.Revision).Outcome);
            // Dispatcher reconciliation has not run: history still has its old watcher/root.
        });
        using var history = new HistoryWatchService(Path.Combine(_dir, "history.json"), shell: shell, store: store);
        history.Reconcile(new[] { ("p", "main", root) }); history.RecordOpened(child, "p", "main", "file");
        Assert.False(history.Open(Assert.Single(history.List()).Id, "folder").Accepted);
        Assert.Empty(shell.Effects);
    }
    [Fact]
    public void TrailingSeparatorSavedRootStillAuthorizesUnchangedWatchedChild()
    {
        var root = Path.Combine(_dir, "watched"); Directory.CreateDirectory(root);
        var child = Path.Combine(root, "child.txt"); File.WriteAllText(child, "a");
        var savedRoot = root + Path.DirectorySeparatorChar; var store = Store(savedRoot); Watch(store, savedRoot);
        var shell = new QueuedShell(() => { });
        using var history = new HistoryWatchService(Path.Combine(_dir, "history.json"), shell: shell, store: store);
        history.Reconcile(new[] { ("p", "main", savedRoot) }); history.RecordOpened(child, "p", "main", "file");
        Assert.True(history.Open(Assert.Single(history.List()).Id, "folder").Accepted);
        Assert.Equal(new[] { "activate:" + root, "launch:" + root, "navigate:" + root }, shell.Effects);
    }
    [Theory]
    [InlineData(@"C:\.\", @"C:\", true)]
    [InlineData(@"G:\.\", @"G:\", true)]
    [InlineData(@"G:\", @"C:\", false)]
    public void DriveRootIdentityUsesAbsoluteNormalizationWithoutDiskFixtures(string saved, string root, bool equivalent) =>
        Assert.Equal(equivalent, HistoryWatchService.RootIdentityMatches(saved, root));
}
