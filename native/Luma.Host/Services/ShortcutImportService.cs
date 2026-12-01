using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Luma.Host.Services;

public sealed record ImportedShortcut(string Name, string Path, string Kind);

/// <summary>Only call with paths supplied by the native picker or WebView file objects.</summary>
public sealed class ShortcutImportService
{
    private static readonly SemaphoreSlim ActionImportSlots = new(2, 2);

    /// <summary>Run shell COM on a dedicated STA with fixed admission and a bounded response time.</summary>
    public async Task<IReadOnlyList<ImportedShortcut>> ResolveForActionAsync(IReadOnlyList<string> paths)
    {
        if (!await ActionImportSlots.WaitAsync(0))
            throw new ArgumentException("快捷方式解析正忙，请稍后重试。");
        var completion = new TaskCompletionSource<IReadOnlyList<ImportedShortcut>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { completion.SetResult(ResolveForAction(paths)); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { ActionImportSlots.Release(); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        try { worker.Start(); }
        catch { ActionImportSlots.Release(); throw; }
        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException ex) { throw new ArgumentException("快捷方式解析超时，请直接选择程序 EXE 文件。", nameof(paths), ex); }
    }

    /// <summary>Only action imports bind a .lnk to its installed executable. Other imports keep their original semantics.</summary>
    public IReadOnlyList<ImportedShortcut> ResolveForAction(IReadOnlyList<string> paths)
    {
        var selected = Resolve(paths);
        var results = new List<ImportedShortcut>(selected.Count);
        foreach (var entry in selected)
        {
            if (entry.Kind == "folder")
            {
                results.Add(entry);
                continue;
            }
            if (!Path.GetExtension(entry.Path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                if (Path.GetExtension(entry.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    ValidateSafeFile(entry.Path);
                results.Add(entry);
                continue;
            }
            try
            {
                ValidateSafeFile(entry.Path);
                var shortcut = ReadShortcut(entry.Path);
                if (!string.IsNullOrWhiteSpace(shortcut.Arguments)) throw InvalidAppShortcut();
                var target = Environment.ExpandEnvironmentVariables(shortcut.TargetPath);
                if (!Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase)) throw InvalidAppShortcut();
                ValidateSafeFile(target);
                if (!string.IsNullOrWhiteSpace(shortcut.WorkingDirectory))
                {
                    var workingDirectory = Environment.ExpandEnvironmentVariables(shortcut.WorkingDirectory);
                    ValidateSafeDirectory(workingDirectory);
                    // LaunchService starts a bound EXE in its own directory. A shortcut
                    // requiring another working directory cannot retain that behavior.
                    if (!Path.GetFullPath(workingDirectory).TrimEnd(Path.DirectorySeparatorChar).Equals(
                            Path.GetDirectoryName(Path.GetFullPath(target))?.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                        throw InvalidAppShortcut();
                }
                var name = Path.GetFileNameWithoutExtension(entry.Name);
                results.Add(new ImportedShortcut(name[..Math.Min(name.Length, 120)], Path.GetFullPath(target), "app"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or COMException or TargetInvocationException or ArgumentException)
            {
                throw new ArgumentException("此快捷方式无法安全绑定到实际 EXE；请选择已安装程序的 EXE 文件。", nameof(paths), ex);
            }
        }
        return results;
    }

    private static ArgumentException InvalidAppShortcut() => new("快捷方式包含参数或没有明确的 EXE 目标。");

    private static void ValidateSafeFile(string path)
    {
        ValidatePath(path, isDirectory: false);
    }

    private static void ValidateSafeDirectory(string path)
    {
        ValidatePath(path, isDirectory: true);
    }

    private static void ValidatePath(string path, bool isDirectory)
    {
        if (path.Length is < 1 or > 4096 || path.IndexOfAny(['\r', '\n', '\0']) >= 0 ||
            PathRules.Validate(path) is not null || !Path.IsPathFullyQualified(path) ||
            (isDirectory ? !Directory.Exists(path) : !File.Exists(path))) throw InvalidAppShortcut();
        for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw InvalidAppShortcut();
        }
    }

    private static (string TargetPath, string Arguments, string WorkingDirectory) ReadShortcut(string path)
    {
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!);
            link = shell!.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [path]);
            string Property(string name) => (string?)link!.GetType().InvokeMember(name, BindingFlags.GetProperty, null, link, null) ?? "";
            return (Property("TargetPath"), Property("Arguments"), Property("WorkingDirectory"));
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }
    public IReadOnlyList<ImportedShortcut> Resolve(IReadOnlyList<string> paths)
    {
        if (paths.Count > 100) throw new ArgumentException("每次最多导入 100 个入口。", nameof(paths));
        var results = new List<ImportedShortcut>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            if (raw is null || raw.Length > 4096 || PathRules.Validate(raw) is not null)
                throw new ArgumentException("包含无效入口，请选择实际存在的文件、软件或文件夹。", nameof(paths));
            try
            {
                var path = Path.GetFullPath(raw);
                if (!seen.Add(path)) continue;
                var folder = Directory.Exists(path);
                if (!folder && !File.Exists(path))
                    throw new ArgumentException("部分入口已移动或无法访问，本次未导入，请重新选择。", nameof(paths));
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                if (string.IsNullOrEmpty(name)) name = path;
                results.Add(new ImportedShortcut(name[..Math.Min(name.Length, 120)], path, Classify(path, folder)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw new ArgumentException("部分入口无法访问，本次未导入，请重新选择。", nameof(paths), ex);
            }
        }
        return results;
    }

    public static string Classify(string path, bool folder = false) => folder ? "folder" :
        Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" or ".appref-ms" ? "app" : "file";
}
