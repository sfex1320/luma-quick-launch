using Xunit;
using Luma.Host.Services;

namespace Luma.Host.Tests;

/// <summary>HistoryLog 纯逻辑：去重置前、容量、改名、删除、惰性剔除。</summary>
public class HistoryLogTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void 同路径去重_置前并保留原id()
    {
        var log = new HistoryLog();
        log.Touch("D:\\work\\a.txt", "created", "p/i", Now);
        var firstId = log.Entries[0].Id;
        log.Touch("D:\\work\\b.txt", "modified", "p/i", Now.AddMinutes(1));
        log.Touch("D:\\work\\a.txt", "modified", "p/i", Now.AddMinutes(2));

        Assert.Equal(2, log.Entries.Count);
        Assert.Equal("D:\\work\\a.txt", log.Entries[0].FullPath);
        Assert.Equal(firstId, log.Entries[0].Id);
        Assert.Equal("modified", log.Entries[0].Change);
        Assert.Equal(Now.AddMinutes(2), log.Entries[0].Time);
    }

    [Fact]
    public void 容量10_超出丢弃最旧()
    {
        var log = new HistoryLog();
        for (var i = 0; i < 12; i++)
            log.Touch($"D:\\work\\f{i}.txt", "created", "p/i", Now.AddMinutes(i));
        Assert.Equal(10, log.Entries.Count);
        Assert.Equal("D:\\work\\f11.txt", log.Entries[0].FullPath);
        Assert.Equal("D:\\work\\f2.txt", log.Entries[^1].FullPath);
    }

    [Fact]
    public void 改名_更新路径名字并置前()
    {
        var log = new HistoryLog();
        log.Touch("D:\\work\\a.txt", "created", "p/i", Now);
        log.Touch("D:\\work\\b.txt", "created", "p/i", Now.AddMinutes(1));
        log.Rename("D:\\work\\a.txt", "D:\\work\\新名字.txt", "p/i", Now.AddMinutes(2));

        Assert.Equal("D:\\work\\新名字.txt", log.Entries[0].FullPath);
        Assert.Equal("新名字.txt", log.Entries[0].Name);
        Assert.Equal("work", log.Entries[0].Directory);
        Assert.Equal("renamed", log.Entries[0].Change);
    }

    [Fact]
    public void 目录改名_只改写子记录前缀_不产生目录记录()
    {
        var log = new HistoryLog();
        log.Touch("D:\\work\\旧\\a.txt", "created", "p/i", Now);
        log.Touch("D:\\work\\other.txt", "created", "p/i", Now.AddMinutes(1));

        Assert.True(log.RewritePrefix("D:\\work\\旧", "D:\\work\\新"));
        Assert.Equal(2, log.Entries.Count);
        Assert.Equal("D:\\work\\新\\a.txt", log.Entries.Single(e => e.Name == "a.txt").FullPath);
        Assert.Equal("新", log.Entries.Single(e => e.Name == "a.txt").Directory);
        Assert.Equal("created", log.Entries.Single(e => e.Name == "a.txt").Change);
        Assert.False(log.RewritePrefix("D:\\nowhere", "D:\\else"));
    }

    [Fact]
    public void 删除_剔除记录及已删目录子项()
    {
        var log = new HistoryLog();
        log.Touch("D:\\work\\sub\\a.txt", "created", "p/i", Now);
        log.Touch("D:\\work\\sub\\deep\\b.txt", "created", "p/i", Now.AddMinutes(1));
        log.Touch("D:\\work\\keep.txt", "created", "p/i", Now.AddMinutes(2));

        Assert.True(log.Remove("D:\\work\\sub"));
        Assert.Single(log.Entries);
        Assert.Equal("D:\\work\\keep.txt", log.Entries[0].FullPath);
        Assert.False(log.Remove("D:\\work\\sub"));
    }

    [Fact]
    public void 惰性剔除_仅移除不存在的记录()
    {
        var log = new HistoryLog();
        log.Touch("D:\\work\\gone.txt", "created", "p/i", Now);
        log.Touch("D:\\work\\here.txt", "created", "p/i", Now.AddMinutes(1));

        Assert.True(log.RemoveMissing(path => path.EndsWith("here.txt")));
        Assert.Single(log.Entries);
        Assert.Equal("D:\\work\\here.txt", log.Entries[0].FullPath);
        Assert.False(log.RemoveMissing(path => path.EndsWith("here.txt")));
    }

    [Fact]
    public void 父目录名_仅显示目录名_盘符根回退为盘符()
    {
        Assert.Equal("proj", HistoryLog.ParentName("D:\\work\\proj\\a.txt"));
        Assert.Equal("D:", HistoryLog.ParentName("D:\\a.txt"));
        Assert.Equal("a.txt", HistoryLog.Name("D:\\work\\a.txt"));
    }

    [Fact]
    public void 已有编辑记录被打开_保留变更原因并保存打开时间()
    {
        var log = new HistoryLog();
        log.Touch("D:\\work\\a.txt", "modified", "p/i", Now);
        var id = log.Entries[0].Id;
        log.Opened("D:\\work\\a.txt", "open:p/i", "file", Now.AddMinutes(1));
        var entry = Assert.Single(log.Entries);
        Assert.Equal(id, entry.Id);
        Assert.Equal("modified", entry.Change);
        Assert.Equal(Now.AddMinutes(1), entry.LastOpened);
        Assert.Equal(Now.AddMinutes(1), entry.Time);
    }

    [Fact]
    public void 删除保留墓碑且文件夹前缀的既有记录也标记删除()
    {
        var log = new HistoryLog();
        log.Opened("D:\\work\\sub\\a.txt", "open:p/i", "file", Now);
        log.MarkDeleted("D:\\work\\sub", "p/i", Now.AddMinutes(1), "folder");
        Assert.Equal(2, log.Entries.Count);
        Assert.All(log.Entries, entry => Assert.Equal("deleted", entry.Change));
        Assert.Equal("folder", log.Entries[0].Kind);
    }

    [Fact]
    public void 同名重建后打开_解除删除状态_改名目标去重()
    {
        var log = new HistoryLog();
        log.MarkDeleted("D:\\work\\a.txt", "p/i", Now);
        log.Opened("D:\\work\\a.txt", "open:p/i", "file", Now.AddMinutes(1));
        Assert.Equal("opened", Assert.Single(log.Entries).Change);
        log.Touch("D:\\work\\b.txt", "created", "p/i", Now.AddMinutes(2));
        log.Rename("D:\\work\\a.txt", "D:\\work\\b.txt", "p/i", Now.AddMinutes(3));
        Assert.Single(log.Entries);
        Assert.Equal("renamed", log.Entries[0].Change);
    }
}
