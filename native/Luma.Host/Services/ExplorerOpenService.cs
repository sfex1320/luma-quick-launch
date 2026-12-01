using Luma.Host.Bridge;

namespace Luma.Host.Services;

public sealed record ShellOpenPolicy(string Container = "tab", string Repeat = "reuse", string AppRepeat = "reuse", string TabFallback = "error")
{
    public static ShellOpenPolicy From(Preferences? preferences) => new(preferences?.FolderOpenContainer ?? "tab",
        preferences?.FolderRepeat ?? "reuse", preferences?.AppRepeat ?? "reuse", preferences?.TabFallback ?? "error");
}

public sealed record ShellOpenResult(bool Accepted, string? OpeningResult, bool Verified, string? Error = null, bool EffectStarted = false)
{
    internal nint Window { get; init; }
    public bool FallbackAllowed { get; init; } = true;
    public static ShellOpenResult Fail(string message, bool started = false) => new(false, null, false, message, started);
    public static ShellOpenResult AcceptedRequest(string? result = null, bool verified = false) => new(true, result, verified, EffectStarted: true);
}

internal sealed record ExplorerLocation(nint Window, string Path);
internal interface IExplorerOpenPlatform
{
    IReadOnlyList<ExplorerLocation> Inspect();
    nint PreferredWindow(IReadOnlyList<ExplorerLocation> locations, nint recent);
    ShellOpenResult SelectExact(ExplorerLocation location, Func<bool> authorized);
    ShellOpenResult CreateTab(nint window, string path, Func<bool> authorized);
    ShellOpenResult CreateWindow(string path, Func<bool> authorized);
}

/// <summary>Shell identity owns paths; the platform must verify selection after UIA, never infer a tab from its title.</summary>
internal sealed class ExplorerOpenService(IExplorerOpenPlatform platform, Func<DateTimeOffset>? clock = null)
{
    private readonly Dictionary<string, DateTimeOffset> _starting = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private nint _recent;
    private readonly object _gate = new();
    internal ShellOpenResult Open(string path, ShellOpenPolicy policy, Func<bool> authorized)
    {
        lock (_gate)
        {
            if (!authorized()) return ShellOpenResult.Fail("操作已取消或入口已变更。");
            if (policy.Container == "window" && policy.Repeat == "new")
            {
                var fresh = platform.CreateWindow(path, authorized);
                if (fresh.Verified && fresh.Window != 0) _recent = fresh.Window;
                return fresh;
            }
            var locations = platform.Inspect();
            if (!authorized()) return ShellOpenResult.Fail("操作已取消或入口已变更。");
            var preferred = platform.PreferredWindow(locations, _recent);
            if (policy.Repeat == "reuse")
            {
                var found = locations.Where(row => string.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(row => row.Window == preferred).FirstOrDefault();
                if (found is not null)
                {
                    var selection = platform.SelectExact(found, authorized);
                    if (selection.Verified) { _recent = found.Window; _starting.Remove(path); }
                    return selection; // Existing but unselectable is never permission to duplicate.
                }
                foreach (var key in _starting.Where(pair => pair.Value <= _clock()).Select(pair => pair.Key).ToArray()) _starting.Remove(key);
                if (_starting.ContainsKey(path)) return ShellOpenResult.AcceptedRequest();
                if (_starting.Count >= 256) return ShellOpenResult.Fail("目录打开请求较多，请稍后重试。");
            }
            if (!authorized()) return ShellOpenResult.Fail("操作已取消或入口已变更。");
            // A missing choice among existing hosts is not an empty desktop or a
            // verified tab-capability failure. Do not bypass the platform's input
            // guard by starting a fallback window from this unresolved selection.
            var result = policy.Container == "tab" && preferred == 0 && locations.Count > 0
                ? ShellOpenResult.Fail("未能选定现有资源管理器窗口，请先选择目标窗口后重试。") with { FallbackAllowed = false }
                : policy.Container == "tab" ? platform.CreateTab(preferred, path, authorized) : platform.CreateWindow(path, authorized);
            if (!result.Accepted && !result.EffectStarted && result.FallbackAllowed && policy.Container == "tab" && policy.TabFallback == "window" && authorized())
                result = platform.CreateWindow(path, authorized);
            if (policy.Repeat == "reuse" && (result.Accepted || result.EffectStarted)) _starting[path] = _clock().AddSeconds(15);
            if (result.Verified) _recent = result.Window != 0 ? result.Window : preferred;
            return result;
        }
    }
}
