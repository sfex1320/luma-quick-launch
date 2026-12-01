using System.Collections.Concurrent;
using System.IO;

namespace Luma.Host.Services;

/// <summary>
/// 位置移动自动识别：入口路径失效时，用文件名向 Windows Search 索引发起单次有界查询（只读索引，绝不扫描磁盘），
/// 候选须文件名/扩展名/父目录名完全相同且文件与目录类型一致；恰好 1 个候选才采纳。
/// 同一路径 60 秒负缓存，不重复查询。
/// </summary>
public sealed class RelocationService
{
    private static readonly TimeSpan NegativeWindow = TimeSpan.FromSeconds(60);

    private readonly IWindowsSearchProvider _provider;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _timeout;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _negative = new(StringComparer.OrdinalIgnoreCase);

    public RelocationService(IWindowsSearchProvider? provider = null, Func<DateTimeOffset>? clock = null, TimeSpan? timeout = null)
    {
        _provider = provider ?? new WindowsSearchProvider();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _timeout = timeout ?? TimeSpan.FromSeconds(5);
    }

    /// <summary>返回唯一候选的新路径；无匹配、歧义、索引不可用或参数无效均返回 null。</summary>
    public async Task<string?> RelocateAsync(string oldPath, string kind)
    {
        if (string.IsNullOrWhiteSpace(oldPath) || kind is not ("file" or "folder" or "app")) return null;
        string fileName;
        string parentName;
        try
        {
            var trimmed = oldPath.TrimEnd('\\', '/');
            fileName = Path.GetFileName(trimmed);
            parentName = Path.GetFileName(Path.GetDirectoryName(trimmed)?.TrimEnd('\\', '/') ?? "") ?? "";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
        if (fileName.Length == 0 || fileName.Length > 200 || fileName.Any(char.IsControl)) return null;

        var now = _clock();
        if (_negative.TryGetValue(oldPath, out var cached) && now - cached < NegativeWindow) return null;
        PruneNegative(now);

        IReadOnlyList<IndexedSearchItem> rows;
        try
        {
            using var timeout = new CancellationTokenSource(_timeout);
            var work = _provider.QueryAsync(fileName, "files", timeout.Token);
            try { rows = await work.WaitAsync(_timeout).ConfigureAwait(false); }
            finally { _ = work.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
        }
        catch (Exception)
        {
            // 索引忙/不可用不算确定结论：维持原 PATH_NOT_FOUND，但不写负缓存，下次仍可尝试。
            return null;
        }

        var extension = Path.GetExtension(fileName);
        var matches = rows
            .Where(row => Matches(row, fileName, extension, parentName, wantFolder: kind == "folder"))
            .Select(row => row.Path)
            .Where(path => !string.Equals(path.TrimEnd('\\', '/'), oldPath.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (matches.Length == 1)
        {
            Log.Info($"重定位唯一候选：{oldPath} -> {matches[0]}");
            return matches[0];
        }
        Log.Info($"重定位放弃：{oldPath} 候选数={matches.Length}");
        _negative[oldPath] = now;
        return null;
    }

    private static bool Matches(IndexedSearchItem row, string fileName, string extension, string parentName, bool wantFolder)
    {
        if (string.IsNullOrEmpty(row.Path) || row.Path.Length > 4096 || PathRules.Validate(row.Path) is not null) return false;
        var candidateName = Path.GetFileName(row.Path.TrimEnd('\\', '/'));
        if (!string.Equals(candidateName, fileName, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(Path.GetExtension(candidateName), extension, StringComparison.OrdinalIgnoreCase)) return false;
        var candidateParent = Path.GetFileName(Path.GetDirectoryName(row.Path.TrimEnd('\\', '/'))?.TrimEnd('\\', '/') ?? "") ?? "";
        if (!string.Equals(candidateParent, parentName, StringComparison.OrdinalIgnoreCase)) return false;
        return (row.Kind == "folder") == wantFolder;
    }

    private void PruneNegative(DateTimeOffset now)
    {
        if (_negative.Count <= 256) return;
        foreach (var pair in _negative)
            if (now - pair.Value >= NegativeWindow) _negative.TryRemove(pair.Key, out _);
    }
}
