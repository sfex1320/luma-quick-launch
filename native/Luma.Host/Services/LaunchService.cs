using System.Diagnostics;
using System.IO;
using Luma.Host.Bridge;

namespace Luma.Host.Services;

/// <summary>文件系统探针抽象：测试注入 fake，网络路径用超时包装，避免真实 IO 卡测试线程。</summary>
public interface IFileSystemProbe
{
    bool Exists(string path);
}

public sealed class RealFileSystemProbe : IFileSystemProbe
{
    public static readonly RealFileSystemProbe Instance = new();
    public bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
}

/// <summary>Shell 启动抽象：测试统计副作用次数。生产实现 UseShellExecute，不走 cmd /c 或字符串拼接。</summary>
public interface IShellExecutor
{
    /// <summary>返回 null 表示系统已接受启动；否则为中文错误。</summary>
    string? TryLaunch(string path);
    string? TryLaunch(string path, Func<bool> stillAuthorized) => stillAuthorized() ? TryLaunch(path) : "入口或快捷键已变更，请重新操作。";
    int LaunchCount { get; }
    ShellOpenResult Open(string path, Func<bool>? stillAuthorized = null, ShellOpenPolicy? policy = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var error = stillAuthorized is null ? TryLaunch(path) : TryLaunch(path, stillAuthorized);
        return error is null ? ShellOpenResult.AcceptedRequest() : ShellOpenResult.Fail(error);
    }
}

public sealed class RealShellExecutor : IShellExecutor
{
    public static readonly RealShellExecutor Shared = new();
    private readonly WindowReuseService _reuse;
    public Func<Preferences>? PreferencesProvider { get; set; }
    public RealShellExecutor()
    {
        var platform = new WindowsWindowReusePlatform(LaunchWithShell);
        _reuse = new(platform, explorer: new ExplorerOpenService(new WindowsExplorerOpenPlatform(platform)));
    }
    internal RealShellExecutor(IWindowReusePlatform platform) => _reuse = new(platform);
    private static readonly Lazy<System.Collections.Concurrent.BlockingCollection<Action>> Queue = new(() =>
    {
        var queue = new System.Collections.Concurrent.BlockingCollection<Action>(32);
        var worker = new Thread(() => { foreach (var work in queue.GetConsumingEnumerable()) work(); })
            { IsBackground = true, Name = "Luma window reuse" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return queue;
    });
    private static int _launchCount;
    public int LaunchCount => Volatile.Read(ref _launchCount);

    public string? TryLaunch(string path) => TryLaunch(path, CancellationToken.None);
    public string? TryLaunch(string path, Func<bool> stillAuthorized) => TryLaunch(path, CancellationToken.None, stillAuthorized);

    public string? TryLaunch(string path, CancellationToken callerCancellation) => TryLaunch(path, callerCancellation, null);

    public string? TryLaunch(string path, CancellationToken callerCancellation, Func<bool>? stillAuthorized) =>
        Open(path, stillAuthorized, cancellation: callerCancellation).Error;

    public ShellOpenResult Open(string path, Func<bool>? stillAuthorized = null, ShellOpenPolicy? policy = null, CancellationToken cancellation = default)
    {
        // Every caller is a background launch operation. One bounded STA worker owns COM
        // objects; blocked Shell extensions cannot grow workers or stall window.sync.
        var completion = new TaskCompletionSource<ShellOpenResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token = source.Token;
        var selectedPolicy = policy ?? ShellOpenPolicy.From(PreferencesProvider?.Invoke());
        var operationId=Guid.NewGuid().ToString("N")[..8];
        var operationTimer=Stopwatch.StartNew();
        if (!Queue.Value.TryAdd(() =>
        {
            try { Log.Info($"Shell operation id={operationId} stage=start queuedMs={operationTimer.ElapsedMilliseconds}"); completion.TrySetResult(_reuse.OpenDetailed(path, selectedPolicy, token, stillAuthorized)); }
            catch (OperationCanceledException) { completion.TrySetResult(ShellOpenResult.Fail("窗口查找超时，请稍后重试。")); }
            catch (Exception ex) { Log.Error($"窗口复用失败：{ex}"); completion.TrySetResult(ShellOpenResult.Fail("无法检查或打开目标窗口，请稍后重试。")); }
            finally { Log.Info($"Shell operation id={operationId} stage=end elapsedMs={operationTimer.ElapsedMilliseconds} cancelled={token.IsCancellationRequested}"); source.Dispose(); }
        })) { source.Dispose(); return ShellOpenResult.Fail("窗口打开请求较多，请稍后重试。"); }
        if (completion.Task.Wait(TimeSpan.FromSeconds(3))) return completion.Task.Result;
        Log.Warn($"Shell operation id={operationId} stage=timeout elapsedMs={operationTimer.ElapsedMilliseconds}");
        try { source.Cancel(); } catch (ObjectDisposedException) { }
        return ShellOpenResult.Fail("窗口查找仍在进行，请稍后重试。");
    }

    private static string? LaunchWithShell(string path)
    {
        try
        {
            var psi = new ProcessStartInfo(path)
            {
                UseShellExecute = true,
                WorkingDirectory = !WebsiteService.IsUrl(path) && Path.GetDirectoryName(path) is { Length: > 0 } dir ? dir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            using var process = Process.Start(psi);
            if (process is null)
            {
                // Shell 返回 null 且无异常：系统选择默认处理（如协议由默认应用接管），视为已接受。
                Log.Info($"Shell 已处理启动请求：{path}");
            }
            Interlocked.Increment(ref _launchCount);
            Log.Info($"Shell 新启动：{path}");
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Error($"Shell 启动失败 ({ex.NativeErrorCode}): {path} -> {ex.Message}");
            return ex.NativeErrorCode is 5 or 1200 or 1203 or 1222
                ? "没有权限访问该路径或目标不可用。"
                : "系统无法打开该路径，请检查文件关联或路径是否有效。";
        }
        catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or NotSupportedException)
        {
            Log.Error($"Shell 启动失败: {path} -> {ex.Message}");
            return "路径已失效，请重新设置。";
        }
    }
}

public sealed class LaunchOutcome
{
    public bool Accepted { get; init; }
    public string? ErrorCode { get; init; }
    public string? Message { get; init; }
    public string? OpeningResult { get; init; }
    public bool Verified { get; init; }

    public static LaunchOutcome Ok(ShellOpenResult? opening = null) => new() { Accepted = true, OpeningResult = opening?.OpeningResult, Verified = opening?.Verified ?? false };
    public static LaunchOutcome Fail(string code, string message) => new() { Accepted = false, ErrorCode = code, Message = message };
}

// Internal authority snapshot: the captured path never follows a later rebind.
internal sealed record AuthorizedFileSource(string Path, Func<bool> StillAuthorized);

/// <summary>
/// shell.openItem 实现：按 ID 从最新已保存状态解析路径 → 静态校验 → 后台存在性检查（带超时，网络路径不卡 UI）→ Shell 启动。
/// 同一请求 id 在 60 秒内返回缓存结果，不重复启动。
/// </summary>
public sealed class LaunchService
{
    /// <summary>存在性检查超时：覆盖不可达 UNC；超时按 PATH_NOT_FOUND 处理且不重试。生产默认 5 秒，测试可注入更短值。</summary>
    public TimeSpan ProbeTimeout { get; }
    private static readonly TimeSpan DedupWindow = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly Dictionary<string, (Lazy<LaunchOutcome> Outcome, DateTime At)> _recent = new();
    private readonly StateStore _store;
    private readonly IShellExecutor _shell;
    private readonly IFileSystemProbe _probe;
    private readonly SemaphoreSlim _probeSlots = new(2, 2);
    private readonly RelocationService? _relocation;
    private sealed class LocationRequest
    {
        public required Lazy<LaunchOutcome> Work { get; init; }
        public DateTimeOffset? CompletedAt { get; set; }
    }
    private readonly Dictionary<(string Client, string Request), LocationRequest> _locationRequests = new();
    private readonly Func<DateTimeOffset> _clock;

    /// <summary>原生侧修复入口路径（重定位改绑）成功后触发，参数为保存后的最新状态，用于桥接广播。</summary>
    public event Action<AppState>? StateRepaired;
    /// <summary>成功启动已保存的本地文件/目录后通知历史服务。</summary>
    public event Action<string, string, string, string>? LocalItemOpened;

    /// <summary>测试缝：替换重定位修复时的保存调用（默认 StateStore.Save 的正常 expectedRevision 流程）。</summary>
    internal Func<AppState, long, SaveResult>? SaveHook { get; set; }

    public LaunchService(StateStore store, IShellExecutor? shell = null, IFileSystemProbe? probe = null, TimeSpan? probeTimeout = null, RelocationService? relocation = null, Func<DateTimeOffset>? clock = null)
    {
        _store = store;
        _shell = shell ?? RealShellExecutor.Shared;
        _probe = probe ?? RealFileSystemProbe.Instance;
        ProbeTimeout = probeTimeout ?? TimeSpan.FromSeconds(5);
        _relocation = relocation;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    internal LaunchOutcome OpenActionTarget(FrozenActionTarget target,Func<bool> authorized,ShellOpenPolicy policy,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(!authorized())return LaunchOutcome.Fail("INVALID_REQUEST","入口绑定已变更。");
        if(PathRules.Validate(target.Path) is not null || !_probe.Exists(target.Path))return LaunchOutcome.Fail("PATH_NOT_FOUND","保存目标已失效。");
        cancellation.ThrowIfCancellationRequested();
        var result=_shell.Open(target.Path,()=>!cancellation.IsCancellationRequested && authorized(),policy,cancellation);
        if(result.Accepted && target.Kind is "file" or "folder" && target.Reference.ProjectId is not null && target.Reference.ItemId is not null)
        {
            try{LocalItemOpened?.Invoke(target.Path,target.Reference.ProjectId,target.Reference.ItemId,target.Kind);}
            catch(Exception ex){Log.Warn("动作打开后的历史通知失败："+ex.GetType().Name);}
        }
        return result.Accepted?LaunchOutcome.Ok(result):LaunchOutcome.Fail("ACCESS_DENIED",result.Error??"打开失败。");
    }

    /// <summary>search.openUrl：仅 http/https 的系统默认浏览器启动；与入口启动共用同一个有界 RealShellExecutor。</summary>
    public LaunchOutcome OpenUrl(string url)
    {
        if (string.IsNullOrEmpty(url) || url.Length > 2048 || !WebsiteService.IsUrl(url))
            return LaunchOutcome.Fail("INVALID_REQUEST", "网址无效，仅支持不超过 2048 字符的 HTTP(S) 地址。");
        var result = _shell.Open(url);
        if (!result.Accepted) return LaunchOutcome.Fail("ACCESS_DENIED", result.Error!);
        Log.Info("search.openUrl 已由系统默认浏览器处理");
        return LaunchOutcome.Ok(result);
    }

    /// <summary>已由原生授权解析的真实目录；调用方不得传页面路径。</summary>
    internal LaunchOutcome OpenContainingDirectory(string clientId, string requestId, Func<AuthorizedFileSource> resolve)
    {
        if (string.IsNullOrWhiteSpace(clientId) || clientId.Length > 200 || string.IsNullOrWhiteSpace(requestId) || requestId.Length > 200)
            return LaunchOutcome.Fail(ProtocolErrors.InvalidRequest, "打开请求编号无效。");
        LocationRequest request;
        lock (_gate)
        {
            var now = _clock();
            foreach (var key in _locationRequests.Where(pair => pair.Value.CompletedAt is { } completed && now - completed >= DedupWindow).Select(pair => pair.Key).ToArray())
                _locationRequests.Remove(key);
            if (!_locationRequests.TryGetValue((clientId, requestId), out request!))
            {
                // Never evict pending or retained outcomes to admit another request.
                if (_locationRequests.Count >= 256) return LaunchOutcome.Fail(ProtocolErrors.Busy, "打开请求较多，请稍后重试。");
                LocationRequest? created = null;
                created = new LocationRequest { Work = new Lazy<LaunchOutcome>(() =>
                {
                    try
                    {
                        var source = resolve();
                        if (!source.StillAuthorized()) return LaunchOutcome.Fail(ProtocolErrors.AccessDenied, "入口已变更，请重新操作。");
                        if (PathRules.Validate(source.Path) is not null || !Directory.Exists(source.Path))
                            return LaunchOutcome.Fail(ProtocolErrors.PathNotFound, "所在目录已移动或不可访问。");
                        var result = _shell.Open(source.Path, source.StillAuthorized);
                        return result.Accepted ? LaunchOutcome.Ok(result) : LaunchOutcome.Fail(ProtocolErrors.AccessDenied, result.Error!);
                    }
                    catch (FolderOperationException ex) { return LaunchOutcome.Fail(ex.Code, ex.Message); }
                    catch (ArgumentException ex) { return LaunchOutcome.Fail(ProtocolErrors.InvalidRequest, ex.Message); }
                    catch (OperationCanceledException) { return LaunchOutcome.Fail("CANCELLED", "打开操作已取消。"); }
                    catch (Exception ex) { Log.Error("打开所在位置失败：" + ex); return LaunchOutcome.Fail(ProtocolErrors.InternalError, "无法打开所在位置。"); }
                    finally { lock (_gate) created!.CompletedAt = _clock(); }
                }, LazyThreadSafetyMode.ExecutionAndPublication) };
                request = created;
                _locationRequests[(clientId, requestId)] = request;
            }
        }
        // Resolve and wait outside the admission lock, including concurrent retries.
        return request.Work.Value;
    }

    /// <summary>调用方（BridgeRouter）负责把此方法放进后台任务，避免网络路径卡 UI。</summary>
    public LaunchOutcome OpenItem(string requestId, string projectId, string itemId, Func<bool>? stillAuthorized = null)
    {
        Lazy<LaunchOutcome> operation;
        lock (_gate)
        {
            if (_recent.TryGetValue(requestId, out var cached) &&
                (!cached.Outcome.IsValueCreated || DateTime.UtcNow - cached.At < DedupWindow))
                operation = cached.Outcome;
            else
            {
                operation = new Lazy<LaunchOutcome>(() => ResolveAndLaunch(projectId, itemId, stillAuthorized),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _recent[requestId] = (operation, DateTime.UtcNow);
                if (_recent.Count > 256) CleanupDedup();
            }
        }
        // 相同 ID 共享进行中的操作；不同 ID 不在全局锁内等待网络探针。
        return operation.Value;
    }

    private LaunchOutcome ResolveAndLaunch(string projectId, string itemId, Func<bool>? stillAuthorized)
    {
        if (_store.LoadError is { } errorMessage) return LaunchOutcome.Fail("IO_ERROR", errorMessage);
        var state = _store.Current;
        var project = state.Projects.FirstOrDefault(p => p.Id == projectId);
        if (project is null) return LaunchOutcome.Fail("PATH_NOT_FOUND", "未找到对应项目，可能已被删除。");
        var item = project.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return LaunchOutcome.Fail("PATH_NOT_FOUND", "未找到对应入口，可能已被删除。");

        var path = item.Path;
        var kind = item.Kind;
        var invalid = kind == "url" ? WebsiteService.IsUrl(path) ? null : "网址无效。" : PathRules.Validate(path);
        if (invalid is not null) return LaunchOutcome.Fail("INVALID_REQUEST", invalid);

        var originalPath = path;
        if (kind != "url" && !ProbeWithTimeout(path))
        {
            var relocated = TryRelocate(path, kind, projectId, itemId);
            if (relocated is null)
                return LaunchOutcome.Fail("PATH_NOT_FOUND", "文件夹或文件已移动、不可达，请重新设置路径。");
            path = relocated;
        }

        bool Authorized()
        {
            var latest = _store.Current.Projects.FirstOrDefault(p => p.Id == projectId)?.Items.FirstOrDefault(i => i.Id == itemId);
            // 修复保存与其他窗口冲突时仍允许本次启动：旧绑定或新绑定都算数。
            return latest is not null && (latest.Path == path || latest.Path == originalPath) && latest.Kind == kind && stillAuthorized?.Invoke() != false;
        }
        if (!Authorized())
            return LaunchOutcome.Fail("CANCELLED", "入口或快捷键已变更，请重新操作。");
        var result = _shell.Open(path, Authorized);
        if (!result.Accepted) return LaunchOutcome.Fail("ACCESS_DENIED", result.Error!);
        if (kind is "file" or "folder")
        {
            try { LocalItemOpened?.Invoke(path, projectId, itemId, kind); }
            catch (Exception ex) { Log.Warn($"打开历史记录失败：{ex.Message}"); }
        }
        Log.Info($"shell.openItem 启动 project={projectId} item={itemId} path={path}");
        return LaunchOutcome.Ok(result);
    }

    /// <summary>Repair a missing saved directory before issuing fresh browsing capabilities; never launches a window.</summary>
    internal void RepairFolderForBrowse(string projectId, string itemId)
    {
        var item = _store.Current.Projects.FirstOrDefault(p => p.Id == projectId)?.Items.FirstOrDefault(i => i.Id == itemId);
        if (item is null || item.Kind != "folder" || PathRules.Validate(item.Path) is not null) return;
        if (!ProbeWithTimeout(item.Path)) TryRelocate(item.Path, item.Kind, projectId, itemId);
    }

    private bool ProbeWithTimeout(string path)
    {
        if (!_probeSlots.Wait(0)) return false;
        try
        {
            var task = Task.Run(() => { try { return _probe.Exists(path); } finally { _probeSlots.Release(); } });
            return task.Wait(ProbeTimeout) && task.Result;
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    /// <summary>
    /// 探针失败后的重定位：.lnk 交给 Shell 自行解析，其余 file/folder/app 查询 Windows 索引；
    /// 恰好 1 个候选则改绑 StateStore（冲突只启动不改绑），0 或多个候选返回 null 维持原错误。
    /// </summary>
    private string? TryRelocate(string path, string kind, string projectId, string itemId)
    {
        if (_relocation is null || kind is not ("file" or "folder" or "app")) return null;
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        string? candidate;
        try { candidate = _relocation.RelocateAsync(path, kind).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            Log.Warn($"重定位查询失败：{ex.Message}");
            return null;
        }
        if (candidate is null || !ProbeWithTimeout(candidate)) return null;
        RepairSavedPath(projectId, itemId, path, candidate);
        return candidate;
    }

    /// <summary>原生侧改绑：加载当前 state → 替换该入口 path → 正常 expectedRevision 保存；RevisionConflict 重载重试一次。</summary>
    private void RepairSavedPath(string projectId, string itemId, string oldPath, string newPath)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var current = _store.Current;
            var item = current.Projects.FirstOrDefault(p => p.Id == projectId)?.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is null || !string.Equals(item.Path, oldPath, StringComparison.OrdinalIgnoreCase)) return;
            var next = WithRepairedPath(current, projectId, itemId, newPath);
            var result = SaveHook is { } hook ? hook(next, current.Revision) : _store.Save(next, current.Revision);
            if (result.Outcome == SaveOutcome.Saved)
            {
                Log.Info($"入口已自动改绑新路径 project={projectId} item={itemId}");
                StateRepaired?.Invoke(result.State!);
                return;
            }
            if (result.Outcome != SaveOutcome.RevisionConflict)
            {
                Log.Warn($"重定位改绑保存失败：{result.Message}");
                return;
            }
        }
        Log.Warn("重定位改绑与其他保存冲突，仅本次启动使用新路径。");
    }

    /// <summary>仅替换目标入口 path 的克隆；其余项目/入口对象共享，绝不就地改动权威状态。</summary>
    private static AppState WithRepairedPath(AppState state, string projectId, string itemId, string newPath) => new()
    {
        SchemaVersion = state.SchemaVersion,
        Revision = state.Revision,
        Preferences = state.Preferences,
        Actions = state.Actions,
        Projects = state.Projects.Select(project => project.Id != projectId ? project : new Project
        {
            Id = project.Id,
            Name = project.Name,
            Description = project.Description,
            Color = project.Color,
            Pinned = project.Pinned,
            Favorite = project.Favorite,
            WorkflowId = project.WorkflowId,
            Items = project.Items.Select(item => item.Id != itemId ? item : new LaunchItem
            {
                Id = item.Id,
                Name = item.Name,
                Path = newPath,
                Kind = item.Kind,
                Launch = item.Launch,
                Note = item.Note,
                WebsiteIcon = item.WebsiteIcon,
            }).ToList(),
        }).ToList(),
    };

    private void CleanupDedup()
    {
        var cutoff = DateTime.UtcNow - DedupWindow;
        foreach (var key in _recent.Where(kv => kv.Value.Outcome.IsValueCreated && kv.Value.At < cutoff).Select(kv => kv.Key).ToList())
            _recent.Remove(key);
    }
}
