using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace Luma.Host.Services;

public sealed record FileClipboardData(string[] Paths, string Operation, uint Sequence);
public interface IFileClipboard
{
    FileClipboardData Read();
    void Write(string path, string operation);
    void ClearIfUnchanged(uint sequence);
}

/// <summary>Called only on the UI STA. File contents are never read here.</summary>
public sealed class WindowsFileClipboard : IFileClipboard
{
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    public FileClipboardData Read()
    {
        var sequence = GetClipboardSequenceNumber();
        var data = Clipboard.GetDataObject();
        var paths = data?.GetData(DataFormats.FileDrop) as string[] ?? [];
        if (paths.Length is 0 or > 100) throw new InvalidOperationException("剪贴板中没有文件，或超过 100 项。请先复制或剪切文件。");
        var operation = "copy";
        if (data?.GetData("Preferred DropEffect") is MemoryStream stream)
        {
            var bytes = stream.ToArray();
            if (bytes.Length >= 4 && BitConverter.ToInt32(bytes, 0) == 2) operation = "move";
        }
        if (sequence != GetClipboardSequenceNumber()) throw new InvalidOperationException("剪贴板已变化，请重新粘贴。");
        return new(paths, operation, sequence);
    }
    public void Write(string path, string operation)
    {
        if (PathRules.Validate(path) is not null || operation is not ("copy" or "move")) throw new InvalidOperationException("文件剪贴板参数无效。");
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { path });
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(operation == "move" ? 2 : 1)));
        Clipboard.SetDataObject(data, true);
    }
    public void ClearIfUnchanged(uint sequence) { if (GetClipboardSequenceNumber() == sequence) Clipboard.Clear(); }
}

/// <summary>Confirmation authorizes one immutable, client-bound snapshot, never a later clipboard value.</summary>
public sealed class PasteTickets(Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly object _gate = new();
    private readonly Dictionary<string, (string Client, FileClipboardData Data, DateTimeOffset Expires)> _tickets = new();
    public string Add(string client, FileClipboardData data)
    {
        if (data.Paths.Length is 0 or > 100 || data.Operation is not ("copy" or "move") || data.Paths.Any(p => PathRules.Validate(p) is not null))
            throw new InvalidOperationException("剪贴板中的文件路径无效。");
        lock (_gate)
        {
            foreach (var key in _tickets.Where(p => p.Value.Expires <= _clock() || p.Value.Client == client).Select(p => p.Key).ToArray()) _tickets.Remove(key);
            if (_tickets.Count >= 16) throw new InvalidOperationException("待确认操作过多，请稍后重试。");
            var token = Guid.NewGuid().ToString("N");
            _tickets[token] = (client, data with { Paths = data.Paths.ToArray() }, _clock().AddMinutes(2));
            return token;
        }
    }
    public void Detach(string client)
    {
        lock (_gate)
            foreach (var key in _tickets.Where(p => p.Value.Client == client).Select(p => p.Key).ToArray()) _tickets.Remove(key);
    }
    public FileClipboardData Take(string client, string token)
    {
        lock (_gate)
        {
            if (!_tickets.TryGetValue(token, out var value) || value.Client != client || value.Expires <= _clock())
                throw new InvalidOperationException("粘贴确认已过期，请重新粘贴。");
            _tickets.Remove(token);
            return value.Data;
        }
    }
}
