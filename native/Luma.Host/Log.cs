using System.IO;
using System.Text;

namespace Luma.Host;

/// <summary>轻量文件日志：写 %LOCALAPPDATA%\Luma\logs\host.log，保留原生失败证据。线程安全。</summary>
public static class Log
{
    private static readonly object QueueGate = new(), FileGate = new();
    private static readonly Queue<string> Pending = new();
    private static bool _writing;
    private static int _omitted;
    private static string? _path;
    public static bool Detailed { get; } = Environment.GetEnvironmentVariable("LUMA_DIAGNOSTICS") == "1";

    public static void Init(string baseDir)
    {
        try
        {
            var dir = Path.Combine(baseDir, "logs");
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, $"host-{DateTime.Now:yyyyMMdd}.log");
            Info($"Luma 内核启动 pid={Environment.ProcessId} os={Environment.OSVersion.VersionString}");
        }
        catch
        {
            _path = null;
        }
    }

    public static void Info(string message)
    {
        if (_path is null) return;
        var line = Line("INFO", message);
        lock (QueueGate)
        {
            if (Pending.Count >= 256) { _omitted++; return; }
            Pending.Enqueue(line);
            if (_writing) return;
            _writing = true;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            while (true)
            {
                Flush();
                lock (QueueGate)
                {
                    if (Pending.Count > 0) continue;
                    _writing = false;
                    return;
                }
            }
        });
    }
    public static void Warn(string message) => WriteNow(Line("WARN", message));
    public static void Error(string message) => WriteNow(Line("ERROR", message));
    public static void Flush() => WriteNow(null);

    private static string Line(string level, string message) => $"{DateTime.Now:HH:mm:ss.fff} {level} {message}{Environment.NewLine}";

    private static void WriteNow(string? importantLine)
    {
        var path = _path;
        if (path is null) return;
        lock (FileGate)
        {
            string lines;
            lock (QueueGate)
            {
                if (Pending.Count == 0 && importantLine is null) return;
                var buffer = new StringBuilder();
                while (Pending.TryDequeue(out var line)) buffer.Append(line);
                if (_omitted > 0) buffer.Append(Line("INFO", $"已合并 {_omitted} 条高频日志"));
                _omitted = 0;
                buffer.Append(importantLine);
                lines = buffer.ToString();
            }
            try { File.AppendAllText(path, lines, Encoding.UTF8); }
            catch { /* Logging cannot interrupt the host. */ }
        }
    }
}
