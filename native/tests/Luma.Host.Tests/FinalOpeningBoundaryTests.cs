using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Luma.Host.Bridge;
using Luma.Host.Services;
using Xunit;

namespace Luma.Host.Tests;

[Collection("Folder IO")]
public class FinalOpeningBoundaryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "luma-final-opening-" + Guid.NewGuid().ToString("N"));
    private readonly StateStore _store;
    private readonly PolicyShell _shell = new();
    private readonly FolderService _folders;
    private readonly SearchService _search;
    private readonly HistoryWatchService _history;
    private readonly BridgeRouter _router;
    private readonly LaunchService _launcher;
    private readonly Client _client = new("dock");
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private string Root => Path.Combine(_dir, "root");
    private string Child => Path.Combine(Root, "child");

    public FinalOpeningBoundaryTests()
    {
        Directory.CreateDirectory(Child);
        _store = new StateStore(Path.Combine(_dir, "config")); _store.Load(); Save();
        _folders = new FolderService(_store, _shell, clock: () => _now);
        _search = new SearchService(_store, shell: _shell, clock: () => _now);
        _history = new HistoryWatchService(Path.Combine(_dir, "history.json"), shell: _shell, store: _store);
        _launcher = new LaunchService(_store, _shell, clock: () => _now);
        _router = new BridgeRouter(_store, _launcher, new FakePicker(), new FakeWindows(), new ImmediateSync(), folders: _folders, history: _history);
        typeof(BridgeRouter).GetField("_search", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(_router, _search);
        _router.Attach(_client);
    }
    public void Dispose() { _history.Dispose(); try { Directory.Delete(_dir, true); } catch { } }
    private void Save(string? root = null, string kind = "folder", bool remove = false, bool watch = false)
    {
        var state = remove ? TestStates.Empty() : TestStates.OneProject("p", root ?? Root);
        if (!remove) { state.Projects[0].Items[0].Kind = kind; state.Projects[0].Items.Add(TestStates.Item("child", Child, "folder")); }
        if (watch) state.Preferences.HistorySources = new() { new() { ProjectId = "p", ItemId = "main" } };
        state.Revision = _store.Current.Revision;
        Assert.Equal(SaveOutcome.Saved, _store.Save(state, state.Revision).Outcome);
    }
    private async Task<object> Source(string type)
    {
        if (type == "saved") return new { type, projectId = "p", itemId = "main" };
        if (type == "folder") return new { type, projectId = "p", itemId = "main", entryId = Assert.Single((await _folders.ListAsync("dock", "p", "main")).Entries).Id };
        if (type == "search") return new { type, resultId = (await _search.QueryAsync("dock", "", "shortcuts")).Results.First().Id };
        _history.RecordOpened(Root, "p", "main", "folder");
        return new { type, id = Assert.Single(_history.List()).Id };
    }
    private async Task<JsonElement> Send(object source, string id = "request", Client? client = null)
    {
        client ??= _client;
        await _router.HandleMessage(client, JsonSerializer.Serialize(new { protocol = 1, type = "request", id, method = "shell.openLocation", @params = new { source } }));
        return JsonDocument.Parse(client.Sent.Last()).RootElement.Clone();
    }
    private void Revoke(string reason)
    {
        switch (reason)
        {
            case "remove": Save(remove: true); break;
            case "rebind": Save(Path.Combine(_dir, "replacement")); break;
            case "kind": Save(kind: "file"); break;
            case "detach": _router.Detach(_client); break;
            case "reattach": _router.Detach(_client); _router.Attach(_client); break;
            case "expire": _now = _now.AddMinutes(6); break;
            case "mutation": _folders.InvalidateMutationRoots(Root); break;
            case "history": _history.Clear(); break;
        }
    }
    public static IEnumerable<object[]> LocationRevocations()
    {
        foreach (var mode in new[] { "reuse", "window", "tab" })
        foreach (var type in new[] { "saved", "folder", "search", "history" })
        foreach (var reason in new[] { "remove", "rebind", "kind", "detach", "reattach" }.Concat(type is "folder" or "search" ? new[] { "expire" } : Array.Empty<string>()).Concat(type == "folder" ? new[] { "mutation" } : type == "history" ? new[] { "history" } : Array.Empty<string>()))
            yield return new object[] { type, reason, mode };
    }
    [Theory, MemberData(nameof(LocationRevocations))]
    public async Task LocationRevocationBeforeSharedEffectRejectsFrozenSource(string type, string reason, string mode)
    {
        var source = await Source(type); _shell.Mode = mode; _shell.Before = () => Revoke(reason);
        var reply = await Send(source);
        Assert.False(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        Assert.Empty(_shell.Platform.Effects);
    }
    [Theory]
    [InlineData("saved")][InlineData("folder")][InlineData("search")][InlineData("history")]
    public async Task UnchangedLocationSourceReachesSharedPolicyAndReturnsVerification(string type)
    {
        var reply = await Send(await Source(type));
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        Assert.Single(_shell.Platform.Effects);
        Assert.Equal("newWindow", reply.GetProperty("result").GetProperty("openingResult").GetString());
        Assert.True(reply.GetProperty("result").GetProperty("verified").GetBoolean());
    }
    [Theory]
    [InlineData("none")][InlineData("kind")][InlineData("detach")][InlineData("expire")][InlineData("mutation")][InlineData("remove")][InlineData("rebind")]
    public async Task FolderOpenChecksNormalizedRootAndExactCapabilityAtSharedEffect(string reason)
    {
        Save(reason == "none" ? Root + Path.DirectorySeparatorChar : Root);
        var entry = Assert.Single((await _folders.ListAsync("dock", "p", "main")).Entries);
        _shell.Before = () => Revoke(reason);
        var reply = await _folders.OpenAsync("dock", "open", "p", "main", entry.Id);
        Assert.Equal(reason == "none", reply.Accepted);
        Assert.Equal(reason == "none" ? 1 : 0, _shell.Platform.Effects.Count);
    }
    [Fact]
    public async Task EquivalentRootSpellingRemainsUsable()
    {
        var entry = Assert.Single((await _folders.ListAsync("dock", "p", "main")).Entries);
        _shell.Before = () => Save(Root.ToUpperInvariant() + Path.DirectorySeparatorChar + ".");
        Assert.True((await _folders.OpenAsync("dock", "open", "p", "main", entry.Id)).Accepted);
        Assert.Single(_shell.Platform.Effects);
    }
    [Theory]
    [InlineData("verified")][InlineData("unverified")][InlineData("failure")]
    public async Task LocationReplayRetainsExactOutcomeEvenAfterSourceRemoved(string outcome)
    {
        _shell.Platform.Result = outcome == "failure" ? ShellOpenResult.Fail("external rejection", started: true) : ShellOpenResult.AcceptedRequest(outcome == "verified" ? "newWindow" : null, outcome == "verified");
        var source = await Source("saved"); var first = await Send(source); Save(remove: true);
        var second = await Send(source);
        Assert.Equal(first.ToString(), second.ToString()); Assert.Single(_shell.Platform.Effects);
    }
    [Theory]
    [InlineData("window")][InlineData("tab")]
    public async Task NewRequestIdsEachOpenButConcurrentSameIdOnlyOpensOnce(string mode)
    {
        _shell.Mode = mode;
        var source = await Source("saved");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        _shell.Before = () => { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(5))); };
        var first = Task.Run(() => Send(source)); Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var duplicate = Task.Run(() => Send(source)); release.Set();
        await Task.WhenAll(first, duplicate).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(_shell.Platform.Effects);
        _shell.Before = null;
        await Send(source, "new-request"); Assert.Equal(2, _shell.Platform.Effects.Count);
        var other = new Client("other"); _router.Attach(other);
        await Send(source, "new-request", other); Assert.Equal(3, _shell.Platform.Effects.Count);
    }
    [Fact]
    public async Task LocationCacheIsBoundedAndKeepsRetriedFailuresUntilRetentionEnds()
    {
        var source = await Source("saved");
        _shell.Platform.Result = ShellOpenResult.Fail("rejected");
        for (var n = 0; n < 256; n++) Assert.False((await Send(source, "r" + n)).GetProperty("ok").GetBoolean());
        var saturated = await Send(source, "overflow");
        Assert.Equal(ProtocolErrors.Busy, saturated.GetProperty("error").GetProperty("code").GetString());
        _shell.Platform.Result = ShellOpenResult.AcceptedRequest("newWindow", true);
        Assert.False((await Send(source, "r0")).GetProperty("ok").GetBoolean());
        Assert.Equal(256, _shell.Platform.Effects.Count);
        _now = _now.AddSeconds(61);
        Assert.True((await Send(source, "r0")).GetProperty("ok").GetBoolean());
        Assert.Equal(257, _shell.Platform.Effects.Count);
    }
    [Theory]
    [InlineData(false, 0)][InlineData(false, 201)][InlineData(true, 0)][InlineData(true, 201)]
    public void LocationAdmissionRejectsUnboundedOrEmptyRequestIdentity(bool client, int length)
    {
        var invalid = new string('x', length);
        var outcome = _launcher.OpenContainingDirectory(client ? invalid : "dock", client ? "request" : invalid,
            () => new AuthorizedFileSource(Root, () => true));
        Assert.False(outcome.Accepted); Assert.Empty(_shell.Platform.Effects);
    }
    [Fact]
    public async Task PendingRequestSurvivesClockAdvanceAndDoesNotHoldAdmissionLock()
    {
        var source = await Source("saved");
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var visits = 0;
        _shell.Before = () => { if (Interlocked.Increment(ref visits) == 1) { entered.Set(); Assert.True(release.Wait(TimeSpan.FromSeconds(5))); } };
        var first = Task.Run(() => Send(source)); Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            _now = _now.AddMinutes(2);
            var duplicate = Task.Run(() => Send(source));
            // An unrelated request must complete while the first external operation is blocked.
            Assert.True((await Task.Run(() => Send(source, "independent")).WaitAsync(TimeSpan.FromSeconds(3))).GetProperty("ok").GetBoolean());
            release.Set();
            await Task.WhenAll(first, duplicate).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(2, _shell.Platform.Effects.Count);
            await Send(source); Assert.Equal(2, _shell.Platform.Effects.Count);
        }
        finally { release.Set(); }
    }
    [Fact]
    public async Task CancellationAndResolutionFailureAreStableRetryOutcomes()
    {
        var source = await Source("saved");
        _shell.Before = () => throw new OperationCanceledException();
        var cancelled = await Send(source); _shell.Before = null;
        Assert.False(cancelled.GetProperty("ok").GetBoolean());
        Assert.Equal(cancelled.ToString(), (await Send(source)).ToString());
        Assert.Empty(_shell.Platform.Effects);
        Save(remove: true);
        var missing = await Send(source, "missing"); Save();
        Assert.False(missing.GetProperty("ok").GetBoolean());
        Assert.Equal(missing.ToString(), (await Send(source, "missing")).ToString());
        Assert.Empty(_shell.Platform.Effects);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task LocationHistoryMonitoringRevocationRejectsBeforeReconciliation(bool reconcile)
    {
        Save(watch: true); _history.Reconcile(new[] { ("p", "main", Root) });
        _history.RecordOpened(Child, "p", "main", "folder");
        var source = new { type = "history", id = Assert.Single(_history.List()).Id };
        _shell.Before = () => { if (reconcile) _history.Reconcile(Array.Empty<(string, string, string)>()); else Save(); };
        Assert.False((await Send(source)).GetProperty("ok").GetBoolean()); Assert.Empty(_shell.Platform.Effects);
    }
    private sealed class IndexedProvider(string path) : IWindowsSearchProvider
    {
        public Task<IReadOnlyList<IndexedSearchItem>> QueryAsync(string query, string scope, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IndexedSearchItem>>(new[] { new IndexedSearchItem("child", path, "folder") });
    }
    [Theory]
    [InlineData("none")][InlineData("expire")][InlineData("detach")]
    public async Task IndexedLocationRequiresItsOriginalClientCapability(string reason)
    {
        var indexed = new SearchService(_store, provider: new IndexedProvider(Child), shell: _shell, clock: () => _now);
        typeof(BridgeRouter).GetField("_search", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(_router, indexed);
        var result = Assert.Single((await indexed.QueryAsync("dock", "child", "files")).Results);
        _shell.Before = () => Revoke(reason);
        Assert.Equal(reason == "none", (await Send(new { type = "search", resultId = result.Id })).GetProperty("ok").GetBoolean());
        Assert.Equal(reason == "none" ? 1 : 0, _shell.Platform.Effects.Count);
    }
    private sealed class Client(string id) : IHostClient
    {
        public string ClientId => id;
        public ConcurrentQueue<string> Sent { get; } = new();
        public void PostJson(string json) => Sent.Enqueue(json);
        public void Detach() { }
    }
    // Keep both shared policy services real. Only the OS boundary and queue scheduling are fake.
    private sealed class PolicyShell : IShellExecutor
    {
        public readonly Platform Platform = new();
        public Action? Before;
        public string Mode = "window";
        public int LaunchCount => Platform.Effects.Count;
        public string? TryLaunch(string path) => throw new InvalidOperationException();
        public ShellOpenResult Open(string path, Func<bool>? stillAuthorized = null, ShellOpenPolicy? policy = null, CancellationToken cancellation = default)
        {
            Before?.Invoke(); Platform.Path = path;
            return new WindowReuseService(Platform, explorer: new ExplorerOpenService(Platform)).OpenDetailed(path,
                new(Mode == "tab" ? "tab" : "window", Mode == "reuse" ? "reuse" : "new"), cancellation, stillAuthorized);
        }
    }
    private sealed class Platform : IWindowReusePlatform, IExplorerOpenPlatform
    {
        public string Path = "";
        public List<string> Effects = new();
        public ShellOpenResult Result = ShellOpenResult.AcceptedRequest("newWindow", true);
        public ReuseTarget Identify(string path) => new(path, Folder: path);
        public nint Find(ReuseTarget target) => 1;
        public bool Activate(nint window) { Effects.Add("activate"); return true; }
        public string? Launch(string path) { Effects.Add("launch:" + path); return null; }
        public IReadOnlyList<ExplorerLocation> Inspect() => new[] { new ExplorerLocation(1, Path) };
        public nint PreferredWindow(IReadOnlyList<ExplorerLocation> locations, nint recent) => 1;
        private ShellOpenResult Effect(string action, Func<bool> authorized) { if (!authorized()) return ShellOpenResult.Fail("revoked"); Effects.Add(action); return Result; }
        public ShellOpenResult SelectExact(ExplorerLocation location, Func<bool> authorized) => Effect("activate:" + location.Path, authorized);
        public ShellOpenResult CreateTab(nint window, string path, Func<bool> authorized) => Effect("navigate:" + path, authorized);
        public ShellOpenResult CreateWindow(string path, Func<bool> authorized) => Effect("launch:" + path, authorized);
    }
}
