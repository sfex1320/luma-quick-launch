using System.IO;
using System.Text.Json;
using Luma.Host.Services;

namespace Luma.Host.Bridge;

public sealed partial class BridgeRouter
{
    private readonly IFileClipboard _clipboard;
    private readonly PasteTickets _pasteTickets = new();

    private static void ClipboardFields(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != names.Length ||
            value.EnumerateObject().Select(p => p.Name).Distinct().Count() != names.Length || names.Any(n => !value.TryGetProperty(n, out _)))
            throw new ArgumentException("剪贴板参数无效。");
    }
    private static string ClipboardString(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(field.GetString()) || field.GetString()!.Length > 200)
            throw new ArgumentException("剪贴板参数无效。");
        return field.GetString()!;
    }
    private string ResolveClipboardSource(string client, JsonElement source)
    {
        var type = ClipboardString(source, "type");
        if (type == "search") { ClipboardFields(source, "type", "resultId"); return _search.ResolveFilePath(client, ClipboardString(source, "resultId")); }
        if (type == "history") { ClipboardFields(source, "type", "id"); return _history?.ResolveFilePath(ClipboardString(source, "id")) ?? throw new ArgumentException("最近项目不可用。"); }
        if (type is not ("saved" or "folder")) throw new ArgumentException("剪贴板来源无效。");
        ClipboardFields(source, type == "saved" ? ["type", "projectId", "itemId"] : ["type", "projectId", "itemId", "entryId"]);
        var project = ClipboardString(source, "projectId"); var item = ClipboardString(source, "itemId");
        if (type == "folder") return _folders.ResolveMutationEntry(client, project, item, ClipboardString(source, "entryId")).Path;
        if (_store.LoadError is not null) throw new ArgumentException("配置无法读取。");
        var saved = _store.Current.Projects.FirstOrDefault(p => p.Id == project)?.Items.FirstOrDefault(i => i.Id == item);
        if (saved is null || saved.Kind is not ("folder" or "file" or "app") || PathRules.Validate(saved.Path) is not null)
            throw new ArgumentException("请选择有效文件或文件夹入口。");
        return saved.Path;
    }
    private async Task HandleClipboard(IHostClient source, string id, string method, JsonElement parameters)
    {
        if (!await FolderMutationRequests.WaitAsync(0)) { RespondError(source, id, ProtocolErrors.Busy); return; }
        try
        {
            if (method == "clipboard.write")
            {
                ClipboardFields(parameters, "operation", "source");
                var operation = ClipboardString(parameters, "operation");
                if (operation is not ("copy" or "move")) throw new ArgumentException("复制或剪切操作无效。");
                var path = await _sync.RunBackground(() => Task.FromResult(ResolveClipboardSource(source.ClientId, parameters.GetProperty("source"))));
                await _sync.PostAsync(() => { _clipboard.Write(path, operation); return Task.FromResult(true); });
                RespondOk(source, id, new { accepted = true });
            }
            else if (method == "clipboard.prepare")
            {
                ClipboardFields(parameters);
                var data = await _sync.PostAsync(() => Task.FromResult(_clipboard.Read()));
                var token = _pasteTickets.Add(source.ClientId, data);
                RespondOk(source, id, new { token, operation = data.Operation, count = data.Paths.Length, names = data.Paths.Select(p => Path.GetFileName(Path.TrimEndingDirectorySeparator(p))).ToArray() });
            }
            else
            {
                ClipboardFields(parameters, "token", "targetProject", "targetItem", "targetFolderId");
                var project = ClipboardString(parameters, "targetProject"); var item = ClipboardString(parameters, "targetItem"); var folder = ClipboardString(parameters, "targetFolderId");
                var data = _pasteTickets.Take(source.ClientId, ClipboardString(parameters, "token"));
                var result = await _sync.RunBackground(() => _folderMutations.TransferAsync(source.ClientId, project, item, folder, data.Paths, data.Operation));
                if (result.Completed && data.Operation == "move")
                {
                    // A clipboard lock after a successful move must not report the disk work as failed.
                    try { await _sync.PostAsync(() => { _clipboard.ClearIfUnchanged(data.Sequence); return Task.FromResult(true); }); }
                    catch (Exception ex) { Log.Warn($"粘贴成功，剪贴板清理未完成：{ex.Message}"); }
                }
                RespondOk(source, id, result);
            }
        }
        catch (InvalidOperationException ex) { RespondError(source, id, ProtocolErrors.InvalidRequest, ex.Message); }
        catch (System.Runtime.InteropServices.ExternalException) { RespondError(source, id, ProtocolErrors.Busy, "剪贴板正被其他程序使用，请重试。"); }
        finally { FolderMutationRequests.Release(); }
    }
}
