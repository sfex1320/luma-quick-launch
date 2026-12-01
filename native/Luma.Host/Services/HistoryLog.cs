using System.IO;

namespace Luma.Host.Services;

/// <summary>一条最近编辑记录。FullPath 仅供原生内部使用，绝不进入桥接线格式。</summary>
public sealed record HistoryEntry(string Id, string Name, string Directory, string FullPath, string Change, DateTimeOffset Time, string SourceKey,
    string Kind = "file", DateTimeOffset? LastOpened = null);

/// <summary>
/// 最近编辑历史记录器（纯逻辑，可单测）：容量 10、新→旧；同路径去重置前；
/// 改名更新路径与名字并置前；删除剔除（含已删目录下的子项）。
/// </summary>
public sealed class HistoryLog
{
    public const int Capacity = 10;

    private readonly object _gate = new();
    private readonly List<HistoryEntry> _entries = new();

    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_gate) return _entries.ToArray(); }
    }

    /// <summary>Created/Changed：同路径去重并置前，时间更新为 now，保留原记录 id。</summary>
    public void Touch(string fullPath, string change, string sourceKey, DateTimeOffset now, string kind = "file")
    {
        lock (_gate)
        {
            var index = IndexOf(fullPath);
            if (index >= 0)
            {
                var existing = _entries[index];
                _entries.RemoveAt(index);
                _entries.Insert(0, existing with { Change = change, Time = now, SourceKey = sourceKey, Kind = kind });
            }
            else
            {
                _entries.Insert(0, new HistoryEntry(Guid.NewGuid().ToString("N"), Name(fullPath), ParentName(fullPath),
                    fullPath, change, now, sourceKey, kind));
                while (_entries.Count > Capacity) _entries.RemoveAt(_entries.Count - 1);
            }
        }
    }

    /// <summary>成功打开仅更新时间戳；已有磁盘变更原因继续保留。</summary>
    public void Opened(string fullPath, string sourceKey, string kind, DateTimeOffset now)
    {
        lock (_gate)
        {
            var index = IndexOf(fullPath);
            if (index >= 0)
            {
                var existing = _entries[index];
                _entries.RemoveAt(index);
                _entries.Insert(0, existing with { Change = existing.Change == "deleted" ? "opened" : existing.Change,
                    Time = now, LastOpened = now, SourceKey = sourceKey, Kind = kind });
            }
            else _entries.Insert(0, new HistoryEntry(Guid.NewGuid().ToString("N"), Name(fullPath), ParentName(fullPath),
                fullPath, "opened", now, sourceKey, kind, now));
            while (_entries.Count > Capacity) _entries.RemoveAt(_entries.Count - 1);
        }
    }

    /// <summary>删除仍保留活动记录；目录内已有记录也标记为删除。</summary>
    public bool MarkDeleted(string fullPath, string sourceKey, DateTimeOffset now, string kind = "file")
    {
        lock (_gate)
        {
            var prefix = fullPath.TrimEnd('\\', '/') + "\\";
            var affected = _entries.Where(e => Same(e.FullPath, fullPath) || e.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
            _entries.RemoveAll(e => affected.Contains(e));
            foreach (var entry in affected.Reverse())
                _entries.Insert(0, entry with { Change = "deleted", Time = now });
            if (!affected.Any(e => Same(e.FullPath, fullPath)))
                _entries.Insert(0, new HistoryEntry(Guid.NewGuid().ToString("N"), Name(fullPath), ParentName(fullPath),
                    fullPath, "deleted", now, sourceKey, kind));
            while (_entries.Count > Capacity) _entries.RemoveAt(_entries.Count - 1);
            return true;
        }
    }

    /// <summary>文件 Renamed：命中记录更新路径与名字并置前；从未见过的路径按改名入列。</summary>
    public void Rename(string oldPath, string newPath, string sourceKey, DateTimeOffset now, string kind = "file", string change = "renamed")
    {
        lock (_gate)
        {
            var index = IndexOf(oldPath);
            if (index >= 0)
            {
                var existing = _entries[index];
                _entries.RemoveAt(index);
                _entries.RemoveAll(e => Same(e.FullPath, newPath));
                _entries.Insert(0, existing with
                {
                    FullPath = newPath,
                    Name = Name(newPath),
                    Directory = ParentName(newPath),
                    Change = change,
                    Time = now,
                    SourceKey = sourceKey,
                    Kind = kind,
                });
            }
            else Touch(newPath, change, sourceKey, now, kind);
        }
    }

    /// <summary>目录 Renamed：目录本身不作为文件记录；已记录的子文件改写路径前缀。返回是否有变化。</summary>
    public bool RewritePrefix(string oldDirectory, string newDirectory, string? newSourceKey = null, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var prefix = oldDirectory.TrimEnd('\\', '/') + "\\";
            var changed = false;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (!_entries[i].FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var entry = _entries[i];
                var rewritten = newDirectory.TrimEnd('\\', '/') + "\\" + entry.FullPath[prefix.Length..];
                _entries[i] = entry with { FullPath = rewritten, Directory = ParentName(rewritten),
                    SourceKey = newSourceKey ?? entry.SourceKey,
                    Change = now is null ? entry.Change : "moved", Time = now ?? entry.Time };
                changed = true;
            }
            return changed;
        }
    }

    /// <summary>Deleted：剔除该路径记录，以及已删除目录下的全部子记录。返回是否有变化。</summary>
    public bool Remove(string fullPath)
    {
        lock (_gate)
        {
            var prefix = fullPath.TrimEnd('\\', '/') + "\\";
            var removed = _entries.RemoveAll(e => Same(e.FullPath, fullPath) || e.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return removed > 0;
        }
    }

    public bool RemoveId(string id)
    {
        lock (_gate) return _entries.RemoveAll(e => e.Id == id) > 0;
    }

    /// <summary>惰性剔除已不存在的文件记录（history.list 时调用）。返回是否有变化。</summary>
    public bool RemoveMissing(Func<string, bool> exists)
    {
        lock (_gate) return _entries.RemoveAll(e => !exists(e.FullPath)) > 0;
    }

    /// <summary>返回清空前是否有记录。</summary>
    public bool Clear()
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return false;
            _entries.Clear();
            return true;
        }
    }

    /// <summary>启动加载：替换全部记录（已按新→旧排序），截断到容量。</summary>
    public void Load(IReadOnlyList<HistoryEntry> entries)
    {
        lock (_gate)
        {
            _entries.Clear();
            _entries.AddRange(entries.Take(Capacity));
        }
    }

    public HistoryEntry? Find(string id)
    {
        lock (_gate) return _entries.FirstOrDefault(e => e.Id == id);
    }

    private int IndexOf(string fullPath)
    {
        for (var i = 0; i < _entries.Count; i++)
            if (Same(_entries[i].FullPath, fullPath)) return i;
        return -1;
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static string Name(string fullPath)
    {
        var name = Path.GetFileName(fullPath.TrimEnd('\\', '/'));
        return Truncate(string.IsNullOrEmpty(name) ? fullPath : name);
    }

    /// <summary>仅父目录名；盘符根目录的父级显示为盘符本身。</summary>
    internal static string ParentName(string fullPath)
    {
        var parent = Path.GetDirectoryName(fullPath.TrimEnd('\\', '/'));
        if (string.IsNullOrEmpty(parent)) return "";
        var name = Path.GetFileName(parent.TrimEnd('\\', '/'));
        return Truncate(string.IsNullOrEmpty(name) ? parent.TrimEnd('\\', '/') : name);
    }

    private static string Truncate(string value) => value.Length <= 255 ? value : value[..255];
}
