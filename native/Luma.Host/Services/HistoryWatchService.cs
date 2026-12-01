using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Luma.Host.Bridge;

namespace Luma.Host.Services;

/// <summary>
/// 最近编辑历史：为 preferences.historySources 解析出的文件夹根（≤8）维护 FileSystemWatcher，
/// 500ms 去抖合并后写入容量 10 的记录器；独立 JSON 原子持久化；变更后触发 history.changed 广播。
/// 无轮询：一切处理均由监视器事件驱动；后台写盘仅限单个小文件。
/// </summary>
public sealed class HistoryWatchService : IDisposable
{
    public const string HistoryFileName = "edit-history.json";
    public const int MaxRoots = 8;
    private const int MaxPending = 200;

    private readonly object _gate = new();
    private readonly object _persistGate = new();
    private readonly HistoryLog _log = new();
    private readonly string _filePath;
    private readonly IShellExecutor _shell;
    private readonly IFileSystemProbe _probe;
    private readonly StateStore? _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _debounce;

    private sealed record Root(string ProjectId, string ItemId, string Path)
    {
        public string SourceKey => ProjectId + "/" + ItemId;
    }

    private sealed class Pending
    {
        public required string Path { get; init; }
        public required string SourceKey { get; init; }
        public required CancellationTokenSource Cancel { get; set; }
        public string Change { get; set; } = "";
        public string? OldPath { get; set; }
        public bool IsDirectory { get; set; }
    }

    private sealed record PersistedEntry
    {
        [JsonRequired] public string Id { get; init; } = "";
        [JsonRequired] public string Name { get; init; } = "";
        [JsonRequired] public string Directory { get; init; } = "";
        [JsonRequired] public string FullPath { get; init; } = "";
        [JsonRequired] public string Change { get; init; } = "";
        [JsonRequired] public DateTimeOffset Time { get; init; }
        [JsonRequired] public string SourceKey { get; init; } = "";
        public string Kind { get; init; } = "file";
        public DateTimeOffset? LastOpened { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PreserveMissing { get; init; }
    }

    private List<Root> _roots = new();
    private List<(Root Root, FileSystemWatcher Watcher)> _watchers = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Fingerprint(DateTime LastWrite, long Length, FileAttributes Attributes);
    private readonly List<(string? Old, string New, DateTimeOffset Until, Fingerprint? Snapshot)> _suppressed = new();
    private bool _disposed;
    private bool _enabled = true;
    private long _watchGeneration;
    private readonly HashSet<string> _preservedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>记录器变化（已持久化）：参数为不含变更原因的新→旧快照，用于广播 history.changed。</summary>
    public event Action<IReadOnlyList<HistoryEntry>>? Changed;

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _enabled == enabled) return;
            _enabled = enabled;
            _watchGeneration++;
            if (!enabled)
            {
                _preservedPaths.Clear();
                foreach (var entry in _log.Entries) _preservedPaths.Add(entry.FullPath);
            }
            foreach (var (_, watcher) in _watchers) DisposeQuietly(watcher);
            _watchers.Clear();
            foreach (var pending in _pending.Values) CancelQuietly(pending);
            _pending.Clear(); _suppressed.Clear();
            if (enabled) _watchers = _roots.Select(root => (root, watcher: TryCreateWatcher(root)))
                .Where(pair => pair.watcher is not null).Select(pair => (pair.root, pair.watcher!)).ToList();
            if (enabled) Persist(); // Persist the recording baseline on explicit reenable, without creating an activity.
        }
    }

    public HistoryWatchService(string filePath, IShellExecutor? shell = null, IFileSystemProbe? probe = null,
        Func<DateTimeOffset>? clock = null, TimeSpan? debounce = null, StateStore? store = null)
    {
        _filePath = filePath;
        _shell = shell ?? RealShellExecutor.Shared;
        _probe = probe ?? RealFileSystemProbe.Instance;
        _store = store;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _debounce = debounce ?? TimeSpan.FromMilliseconds(500);
        _enabled = store?.Current.Preferences.HistoryEnabled ?? true;
        LoadPersisted();
        if (!_enabled) foreach (var entry in _log.Entries) _preservedPaths.Add(entry.FullPath);
    }

    /// <summary>按最新偏好重建监视根；根集合未变化时不做任何事。</summary>
    public void Reconcile(IReadOnlyList<(string projectId, string itemId, string path)> roots)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var wanted = roots.Take(MaxRoots)
                .Select(r => new Root(r.projectId, r.itemId, NormalizePath(r.path)))
                .ToList();
            if (SameRoots(_roots, wanted)) return;
            _watchGeneration++;
            foreach (var (_, watcher) in _watchers) DisposeQuietly(watcher);
            foreach (var pending in _pending.Values) CancelQuietly(pending);
            _pending.Clear();
            _roots = wanted;
            _watchers = (_enabled ? wanted : new List<Root>()).Select(root => (root, watcher: TryCreateWatcher(root)))
                .Where(pair => pair.watcher is not null)
                .Select(pair => (pair.root, pair.watcher!))
                .ToList();
            Log.Info($"最近历史监看根已更新：{_watchers.Count}/{wanted.Count} 个生效");
        }
    }

    /// <summary>当前快照（新→旧）；失效目标保留为删除活动。</summary>
    public IReadOnlyList<HistoryEntry> List()
    {
        lock (_gate)
        {
            if (!_enabled || _disposed) return _log.Entries;
            var missing = _log.Entries.Where(entry => entry.Change != "deleted" && !_preservedPaths.Contains(entry.FullPath) && !SafeExists(entry.FullPath)).ToArray();
            foreach (var entry in missing) _log.MarkDeleted(entry.FullPath, entry.SourceKey, _clock(), entry.Kind);
            if (missing.Length > 0) Publish();
            return _log.Entries;
        }
    }

    /// <summary>仅在 Shell 成功后调用。无监看根时也可记录已保存入口下的打开。</summary>
    public void RecordOpened(string fullPath, string projectId, string itemId, string kind)
    {
        lock (_gate)
        {
            if (!_enabled || _disposed) return;
            if (kind is not ("file" or "folder") || !SafeActivityPath(fullPath) ||
                string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(itemId) || !SafeExists(fullPath)) return;
            var root = _roots.FirstOrDefault(r => IsUnderRoot(fullPath, r.Path));
            _preservedPaths.Remove(fullPath);
            _log.Opened(fullPath, root?.SourceKey ?? "open:" + projectId + "/" + itemId, kind, _clock());
            Publish();
        }
    }

    /// <summary>成功打开的搜索结果由原生已验证的短期能力转成持久历史 ID。</summary>
    public void RecordOpenedFromSearch(string fullPath, string kind, string origin = "search")
    {
        lock (_gate)
        {
            if (!_enabled || _disposed) return;
            if (kind is not ("file" or "folder") || !SafeActivityPath(fullPath) || !SafeExists(fullPath)) return;
            var root = _roots.FirstOrDefault(r => IsUnderRoot(fullPath, r.Path));
            _preservedPaths.Remove(fullPath);
            _log.Opened(fullPath, root?.SourceKey ?? "issued:" + origin, kind, _clock());
            Publish();
        }
    }

    /// <summary>显式磁盘提交或监视器事件；不在监看根内的路径不入列。</summary>
    public void RecordDiskChange(string change, string path, string? oldPath, bool isDirectory)
    {
        lock (_gate)
        {
            if (!_enabled || _disposed) return;
            if (!SafeActivityPath(path, change == "deleted") || path.Length > 4096) return;
            var snapshot = change is "renamed" or "moved" or "created" or "copied" or "linked" ? SafeFingerprint(path) : null;
            lock (_gate)
            {
                // FileSystemWatcher can report the same native commit before or after this callback.
                // Keep its delayed event from downgrading a precise move/rename into create/delete.
                foreach (var candidate in new[] { path, oldPath }.Where(p => p is not null).Select(p => p!))
                {
                    if (_pending.Remove(candidate, out var pending)) CancelQuietly(pending);
                }
                _suppressed.RemoveAll(pair => pair.Until <= _clock());
                if (change is "renamed" or "moved" or "created" or "copied" or "linked")
                    _suppressed.Add((oldPath, path, _clock().AddSeconds(2), snapshot));
                if (_suppressed.Count > 128) _suppressed.RemoveRange(0, _suppressed.Count - 128);
            }
            var root = _roots.FirstOrDefault(r => IsUnderRoot(path, r.Path) || oldPath is not null && IsUnderRoot(oldPath, r.Path));
            var sourceKey = root is not null && IsUnderRoot(path, root.Path) ? root.SourceKey : "issued:operation";
            var now = _clock();
            _preservedPaths.Remove(path);
            if (oldPath is not null) _preservedPaths.Remove(oldPath);
            if (change == "deleted") _log.MarkDeleted(path, sourceKey, now, isDirectory ? "folder" : "file");
            else if (change is "renamed" or "moved" && oldPath is not null)
            {
                if (isDirectory) _log.RewritePrefix(oldPath, path, sourceKey, now);
                _log.Rename(oldPath, path, sourceKey, now, isDirectory ? "folder" : "file", change);
            }
            else if (change is "created" or "modified" or "copied" or "linked")
                _log.Touch(path, change == "copied" || change == "linked" ? "created" : change, sourceKey, now, isDirectory ? "folder" : "file");
            else return;
            Publish();
        }
    }

    /// <summary>打开记录对应的文件（target=file）或其所在目录（target=folder）。</summary>
    public LaunchOutcome Open(string id, string target)
    {
        string fullPath;
        try { fullPath = ResolveFilePath(id, allowDeletedParent: target == "folder"); }
        catch (FolderOperationException ex) { return LaunchOutcome.Fail(ex.Code, ex.Message); }
        var launchPath = target == "folder" ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(fullPath)) : fullPath;
        if (string.IsNullOrEmpty(launchPath))
        {
            lock (_gate) if (_enabled && _log.RemoveId(id)) Publish();
            return LaunchOutcome.Fail(ProtocolErrors.PathNotFound, "文件已移动或删除，已从最近历史移除。");
        }
        if (!SafeExists(launchPath)) return LaunchOutcome.Fail(ProtocolErrors.PathNotFound, "所在目录已移动或删除。");
        var opening = _shell.Open(launchPath, CaptureOpeningAuthorization(id, fullPath));
        if (!opening.Accepted) return LaunchOutcome.Fail(ProtocolErrors.AccessDenied, opening.Error!);
        if (target == "file")
        {
            var entry = _log.Find(id);
            lock (_gate) if (_enabled && !_disposed && entry is not null) { _preservedPaths.Remove(fullPath); _log.Opened(fullPath, entry.SourceKey, entry.Kind, _clock()); Publish(); }
        }
        Log.Info($"history.open 启动 target={target}");
        return LaunchOutcome.Ok(opening);
    }

    internal AuthorizedFileSource CaptureOpeningSource(string id)
    {
        var path = ResolveFilePath(id, allowDeletedParent: true);
        return new(path, CaptureOpeningAuthorization(id, path));
    }

    private Func<bool> CaptureOpeningAuthorization(string id, string fullPath)
    {
        // StateStore raises StateChanged while holding its lock and can acquire _gate.
        // Always read the state first, outside the history gate; never reverse this order.
        var state = _store?.Current;
        var original = _log.Find(id);
        if (original is null || original.FullPath != fullPath) return () => false;
        Root? sourceRoot;
        lock (_gate) sourceRoot = _roots.FirstOrDefault(root => root.SourceKey == original.SourceKey && IsUnderRoot(fullPath, root.Path));
        var ids = sourceRoot is not null ? new[] { sourceRoot.ProjectId, sourceRoot.ItemId } :
            original.SourceKey.StartsWith("open:", StringComparison.Ordinal) ? original.SourceKey[5..].Split('/') : Array.Empty<string>();
        var saved = ids.Length == 2 ? state?.Projects.FirstOrDefault(p => p.Id == ids[0])?.Items.FirstOrDefault(i => i.Id == ids[1]) : null;
        var savedPath = saved?.Path; var savedKind = saved?.Kind;
        return () =>
        {
            var latest = _store?.Current;
            if (sourceRoot is not null && _store is not null &&
                latest?.Preferences.HistorySources?.Any(source => source.ProjectId == sourceRoot.ProjectId && source.ItemId == sourceRoot.ItemId) != true)
                return false; // The authoritative preference revokes before dispatcher root reconciliation.
            lock (_gate)
            {
                var current = _log.Find(id);
                if (_disposed || current is null || current.FullPath != fullPath || current.SourceKey != original.SourceKey || current.Kind != original.Kind) return false;
                if (sourceRoot is not null && !_roots.Contains(sourceRoot)) return false;
            }
            if (sourceRoot is not null && _store is null) return true;
            if (ids.Length == 2)
            {
                var binding = latest?.Projects.FirstOrDefault(p => p.Id == ids[0])?.Items.FirstOrDefault(i => i.Id == ids[1]);
                if (binding is null || binding.Path != savedPath || binding.Kind != savedKind || PathRules.Validate(binding.Path) is not null) return false;
                return sourceRoot is not null ? binding.Kind == "folder" && RootIdentityMatches(binding.Path, sourceRoot.Path) :
                    SamePath(binding.Path, fullPath) || binding.Kind == "folder" && IsUnderRoot(fullPath, binding.Path);
            }
            return original.SourceKey is "issued:search" or "issued:recent" or "issued:operation" && SafeActivityPath(fullPath, original.Change == "deleted");
        };
    }

    private static bool SamePath(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    internal static bool RootIdentityMatches(string binding, string root) => SamePath(NormalizePath(binding), NormalizePath(root));

    internal string ResolveFilePath(string id, bool allowDeletedParent = false)
    {
        var entry = _log.Find(id) ?? throw new FolderOperationException(ProtocolErrors.PathNotFound, "最近历史记录不存在或已移除。");
        var missing = entry.Change == "deleted" || !SafeExists(entry.FullPath);
        if (!SafeActivityPath(entry.FullPath, missing))
            throw new FolderOperationException(ProtocolErrors.AccessDenied, "最近历史路径已变更或包含重解析点。");
        bool authorized;
        lock (_gate) authorized = _roots.Any(root => root.SourceKey == entry.SourceKey && IsUnderRoot(entry.FullPath, root.Path));
        if (!authorized && entry.SourceKey is "issued:search" or "issued:recent" or "issued:operation") authorized = SafeActivityPath(entry.FullPath, entry.Change == "deleted");
        if (!authorized && entry.SourceKey.StartsWith("open:", StringComparison.Ordinal) && _store is not null)
        {
            var parts = entry.SourceKey[5..].Split('/');
            if (parts.Length == 2)
            {
                var saved = _store.Current.Projects.FirstOrDefault(p => p.Id == parts[0])?.Items.FirstOrDefault(i => i.Id == parts[1]);
                authorized = saved is not null && PathRules.Validate(saved.Path) is null &&
                    (string.Equals(saved.Path, entry.FullPath, StringComparison.OrdinalIgnoreCase) ||
                     saved.Kind == "folder" && IsUnderRoot(entry.FullPath, saved.Path));
            }
        }
        if (!authorized) throw new FolderOperationException(ProtocolErrors.AccessDenied, "该历史入口的保存来源已变更或不在监看根内。");
        if (missing)
        {
            if (allowDeletedParent) return entry.FullPath;
            lock (_gate) if (_enabled && entry.Change != "deleted") { _log.MarkDeleted(entry.FullPath, entry.SourceKey, _clock(), entry.Kind); Publish(); }
            throw new FolderOperationException(ProtocolErrors.PathNotFound, "文件已移动或删除。");
        }
        return entry.FullPath;
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            if (_log.Find(id) is { } entry) _preservedPaths.Remove(entry.FullPath);
            if (!_log.RemoveId(id)) return false;
            Publish(explicitChange: true);
            return true;
        }
    }

    public bool Clear()
    {
        lock (_gate)
        {
            _preservedPaths.Clear();
            if (!_log.Clear()) return true;
            Publish(explicitChange: true);
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watchGeneration++;
            foreach (var (_, watcher) in _watchers) DisposeQuietly(watcher);
            _watchers = new();
            foreach (var pending in _pending.Values) CancelQuietly(pending);
            _pending.Clear();
        }
        lock (_gate) if (_enabled) Persist();
    }

    #region Watchers

    private FileSystemWatcher? TryCreateWatcher(Root root)
    {
        try
        {
            if (root.Path.Length == 0 || PathRules.Validate(root.Path) is not null || !Directory.Exists(root.Path))
            {
                Log.Warn($"最近历史监看根不可用，已跳过：{root.SourceKey}");
                return null;
            }
            var watcher = new FileSystemWatcher(root.Path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite |
                    NotifyFilters.CreationTime | NotifyFilters.Size | NotifyFilters.Attributes,
                InternalBufferSize = 64 * 1024,
            };
            var generation = _watchGeneration;
            watcher.Created += (_, e) => Enqueue(root, generation, e.FullPath, "created");
            watcher.Changed += (_, e) => Enqueue(root, generation, e.FullPath, "modified");
            watcher.Renamed += (_, e) => Enqueue(root, generation, e.FullPath, "renamed", e.OldFullPath);
            watcher.Deleted += (_, e) => Enqueue(root, generation, e.FullPath, "deleted");
            watcher.Error += (_, _) => _ = Task.Run(() => Rebuild(root, generation));
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn($"最近历史监看创建失败：{ex.Message}");
            return null;
        }
    }

    /// <summary>缓冲区溢出等 Error 后重建该根监视器；不崩溃、不上报。</summary>
    private void Rebuild(Root root, long generation)
    {
        lock (_gate)
        {
            if (_disposed || !_enabled || generation != _watchGeneration) return;
            var index = _watchers.FindIndex(pair => pair.Root == root);
            if (index < 0) return;
            DisposeQuietly(_watchers[index].Watcher);
            var recreated = TryCreateWatcher(root);
            if (recreated is null) _watchers.RemoveAt(index);
            else _watchers[index] = (root, recreated);
            Log.Warn($"最近历史监看已重建：{root.SourceKey}");
        }
    }

    private void Enqueue(Root root, long generation, string fullPath, string change, string? oldPath = null)
    {
        if (string.IsNullOrEmpty(fullPath) || fullPath.Length > 4096) return;
        if (SamePath(fullPath, _filePath) || SamePath(fullPath, _filePath + ".tmp")) return;
        if (IsIgnoredName(fullPath)) return;
        var isDirectory = false;
        if (change != "deleted")
        {
            // 隐藏/系统文件忽略（best-effort）。
            var attributes = ReadAttributes(fullPath);
            if (attributes is { } attr)
            {
                if ((attr & FileAttributes.Directory) != 0)
                {
                    isDirectory = true;
                }
                if ((attr & (FileAttributes.Hidden | FileAttributes.System)) != 0) return;
            }
        }
        Pending pending;
        lock (_gate)
        {
            if (_disposed || !_enabled || generation != _watchGeneration) return;
            if (!_roots.Contains(root)) return; // 已取消的监看器可能仍派发排队回调。
            if (Suppressed(fullPath, change, oldPath)) return;
            if (_pending.TryGetValue(fullPath, out var existing))
            {
                CancelQuietly(existing);
                existing.Cancel = new CancellationTokenSource(); // 去抖重新计时：旧 flush 已被取消
                existing.Change = MergeChange(existing.Change, change);
                existing.OldPath = oldPath ?? existing.OldPath;
                existing.IsDirectory = isDirectory;
                pending = existing;
            }
            else
            {
                // 改名：旧路径上未flush的挂起事件并入新路径。
                if (oldPath is not null && _pending.Remove(oldPath, out var stale)) CancelQuietly(stale);
                pending = new Pending { Path = fullPath, SourceKey = root.SourceKey, Cancel = new CancellationTokenSource(), Change = change, OldPath = oldPath, IsDirectory = isDirectory };
                if (_pending.Count >= MaxPending)
                {
                    // 超出全局待处理上限：丢弃最旧，绝不无限排队。
                    var oldest = _pending.First();
                    _pending.Remove(oldest.Key);
                    CancelQuietly(oldest.Value);
                }
                _pending[fullPath] = pending;
            }
        }
        _ = FlushAfterDelay(pending);
    }

    private bool Suppressed(string path, string change, string? oldPath)
    {
        foreach (var pair in _suppressed)
        {
            if (pair.Until <= _clock()) continue;
            if (change == "renamed" && pair.Old is not null && oldPath is not null &&
                string.Equals(oldPath, pair.Old, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, pair.New, StringComparison.OrdinalIgnoreCase)) return true;
            if (change == "deleted" && pair.Old is not null && string.Equals(path, pair.Old, StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(pair.Old) && !Directory.Exists(pair.Old)) return true;
            if (change is "created" or "modified" && string.Equals(path, pair.New, StringComparison.OrdinalIgnoreCase) &&
                pair.Snapshot is not null && pair.Snapshot == SafeFingerprint(path)) return true;
        }
        return false;
    }

    private static string MergeChange(string existing, string incoming) => (existing, incoming) switch
    {
        (_, "deleted") => "deleted",
        ("deleted", _) => incoming,
        ("created", _) => "created",
        ("renamed", _) => "renamed",
        _ => incoming,
    };

    private async Task FlushAfterDelay(Pending pending)
    {
        try { await Task.Delay(_debounce, pending.Cancel.Token).ConfigureAwait(false); }
        catch (Exception) { return; } // 取消或已释放：由后续事件接管
        var shouldSkip = pending.Change != "deleted" && ShouldSkipEvent(pending.Path);
        var changed = false;
        lock (_gate)
        {
            if (_disposed || !_enabled) return;
            if (!_pending.TryGetValue(pending.Path, out var current) || !ReferenceEquals(current, pending)) return;
            _pending.Remove(pending.Path);
            pending.Cancel.Dispose();
            if (!_roots.Any(root => root.SourceKey == pending.SourceKey && IsUnderRoot(pending.Path, root.Path))) return;
            _preservedPaths.Remove(pending.Path);
            if (pending.OldPath is not null) _preservedPaths.Remove(pending.OldPath);
            switch (pending.Change)
            {
                case "deleted":
                    var knownFolder = _log.Entries.Any(entry =>
                        string.Equals(entry.FullPath, pending.Path, StringComparison.OrdinalIgnoreCase) && entry.Kind == "folder" ||
                        entry.FullPath.StartsWith(pending.Path.TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase));
                    changed = _log.MarkDeleted(pending.Path, pending.SourceKey, _clock(), pending.IsDirectory || knownFolder ? "folder" : "file");
                    break;
                case "renamed" when pending is { IsDirectory: true, OldPath: { } oldDirectory }:
                    if (shouldSkip) break;
                    changed = _log.RewritePrefix(oldDirectory, pending.Path);
                    _log.Rename(oldDirectory, pending.Path, pending.SourceKey, _clock(), "folder", RenameChange(oldDirectory, pending.Path));
                    changed = true;
                    break;
                case "renamed" when pending.OldPath is { } oldPath:
                    if (shouldSkip) break;
                    _log.Rename(oldPath, pending.Path, pending.SourceKey, _clock(), pending.IsDirectory ? "folder" : "file", RenameChange(oldPath, pending.Path));
                    changed = true;
                    break;
                default:
                    if (shouldSkip) break;
                    _log.Touch(pending.Path, pending.Change, pending.SourceKey, _clock(), pending.IsDirectory ? "folder" : "file");
                    changed = true;
                    break;
            }
        }
        if (changed) Publish();
    }

    /// <summary>入列/落盘时忽略：目录、隐藏/系统属性、已消失（best-effort）。</summary>
    private static bool ShouldSkipEvent(string fullPath)
    {
        var attributes = ReadAttributes(fullPath);
        if (attributes is not { } attr) return true;
        return (attr & (FileAttributes.Hidden | FileAttributes.System)) != 0;
    }

    private static string RenameChange(string oldPath, string newPath) =>
        string.Equals(Path.GetDirectoryName(oldPath), Path.GetDirectoryName(newPath), StringComparison.OrdinalIgnoreCase)
            ? "renamed" : "moved";

    private static Fingerprint? SafeFingerprint(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return new Fingerprint(File.GetLastWriteTimeUtc(path),
                (attributes & FileAttributes.Directory) != 0 ? -1 : new FileInfo(path).Length, attributes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    #endregion

    #region Persistence

    private void Publish(bool explicitChange = false)
    {
        lock (_gate)
        {
            if (_disposed || (!_enabled && !explicitChange)) return;
            Persist();
            try { Changed?.Invoke(_log.Entries); }
            catch (Exception ex) { Log.Warn($"最近历史广播失败：{ex.Message}"); }
        }
    }

    private void Persist()
    {
        lock (_persistGate)
        {
            var temp = _filePath + ".tmp";
            try
            {
                var directory = Path.GetDirectoryName(_filePath);
                if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);
                var json = JsonSerializer.Serialize(new
                {
                    entries = _log.Entries.Select(entry => new PersistedEntry
                    {
                        Id = entry.Id,
                        Name = entry.Name,
                        Directory = entry.Directory,
                        FullPath = entry.FullPath,
                        Change = entry.Change,
                        Time = entry.Time,
                        SourceKey = entry.SourceKey,
                        Kind = entry.Kind,
                        LastOpened = entry.LastOpened,
                        PreserveMissing = _preservedPaths.Contains(entry.FullPath),
                    }).ToArray(),
                }, ContractsJson.Options);
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                if (File.Exists(_filePath)) File.Replace(temp, _filePath, null, ignoreMetadataErrors: true);
                else File.Move(temp, _filePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"最近历史保存失败：{ex.Message}");
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }

    private void LoadPersisted()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_filePath));
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return;
            var loaded = new List<HistoryEntry>();
            foreach (var element in entries.EnumerateArray())
            {
                var entry = element.Deserialize<PersistedEntry>(ContractsJson.Options);
                if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Length > 64 ||
                    string.IsNullOrEmpty(entry.Name) || entry.Name.Length > 255 ||
                    string.IsNullOrWhiteSpace(entry.FullPath) || entry.FullPath.Length > 4096 ||
                    entry.Change is not ("created" or "modified" or "renamed" or "moved" or "deleted" or "opened") ||
                    entry.Kind is not ("file" or "folder") ||
                    string.IsNullOrWhiteSpace(entry.SourceKey) || entry.SourceKey.Length > 420)
                    continue;
                loaded.Add(new HistoryEntry(entry.Id, entry.Name, entry.Directory, entry.FullPath, entry.Change, entry.Time, entry.SourceKey, entry.Kind, entry.LastOpened));
                if (entry.PreserveMissing) _preservedPaths.Add(entry.FullPath);
            }
            _log.Load(loaded);
            _preservedPaths.IntersectWith(_log.Entries.Select(entry => entry.FullPath));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Warn($"最近历史记录文件损坏，按空处理：{ex.Message}");
        }
    }

    #endregion

    private bool SafeExists(string path)
    {
        try { return _probe.Exists(path); }
        catch (Exception) { return false; }
    }

    internal static bool SafeActivityPath(string path, bool missingTarget = false)
    {
        try
        {
            if (path.Length > 4096 || PathRules.Validate(path) is not null || !Path.IsPathFullyQualified(path) ||
                path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase)) return false;
            var root = Path.GetPathRoot(path);
            if (root is null || path[root.Length..].Contains(':')) return false;
            var current = missingTarget ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) : path;
            for (; current is not null; current = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current)))
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) return false;
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    internal static bool IsUnderRoot(string fullPath, string root)
    {
        var trimmed = root.TrimEnd('\\', '/');
        return fullPath.StartsWith(trimmed + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception) { return Path.TrimEndingDirectorySeparator(path); }
    }

    private static bool SameRoots(List<Root> current, List<Root> wanted) =>
        current.Count == wanted.Count &&
        current.All(root => wanted.Any(other => other.ProjectId == root.ProjectId && other.ItemId == root.ItemId &&
            string.Equals(other.Path, root.Path, StringComparison.OrdinalIgnoreCase)));

    private static bool IsIgnoredName(string fullPath)
    {
        var name = Path.GetFileName(fullPath);
        return name.Length == 0 || name.StartsWith("~$", StringComparison.Ordinal) ||
            name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
    }

    private static FileAttributes? ReadAttributes(string fullPath)
    {
        try { return File.GetAttributes(fullPath); }
        catch (Exception) { return null; }
    }

    private static void DisposeQuietly(FileSystemWatcher watcher)
    {
        try { watcher.EnableRaisingEvents = false; watcher.Dispose(); }
        catch (Exception) { }
    }

    private static void CancelQuietly(Pending pending)
    {
        try { pending.Cancel.Cancel(); pending.Cancel.Dispose(); }
        catch (Exception) { }
    }
}
