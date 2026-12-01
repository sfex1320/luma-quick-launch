using System.IO;
using System.Text.Json;
using Luma.Host.Services;

namespace Luma.Host.Bridge;

public sealed partial class BridgeRouter
{
    private readonly Dictionary<IHostClient, object> _locationClientLeases = new();

    private async Task HandleOpenLocation(IHostClient source, string id, JsonElement parameters)
    {
        ClipboardFields(parameters, "source");
        var reference = parameters.GetProperty("source");
        object? lease;
        lock (_gate) _locationClientLeases.TryGetValue(source, out lease);
        bool ClientAlive() { lock (_gate) return lease is not null && _locationClientLeases.TryGetValue(source, out var current) && ReferenceEquals(current, lease); }
        var outcome = await _sync.RunBackground(() => Task.FromResult(_launcher.OpenContainingDirectory(source.ClientId, id,
            () => ResolveContainingDirectory(source.ClientId, reference, ClientAlive))));
        if (outcome.Accepted) RespondOk(source, id, new { accepted = true, openingResult = outcome.OpeningResult, verified = outcome.Verified });
        else RespondError(source, id, outcome.ErrorCode ?? ProtocolErrors.InternalError, outcome.Message);
    }

    private AuthorizedFileSource ResolveContainingDirectory(string client, JsonElement reference, Func<bool> clientAlive)
    {
        var type = ClipboardString(reference, "type");
        AuthorizedFileSource source;
        if (type == "history")
        {
            ClipboardFields(reference, "type", "id");
            source = _history?.CaptureOpeningSource(ClipboardString(reference, "id"))
                ?? throw new FolderOperationException(ProtocolErrors.InvalidRequest, "最近项目不可用。");
        }
        else if (type == "search")
        {
            ClipboardFields(reference, "type", "resultId");
            source = _search.CaptureOpeningSource(client, ClipboardString(reference, "resultId"));
        }
        else if (type == "folder")
        {
            ClipboardFields(reference, "type", "projectId", "itemId", "entryId");
            source = _folders.CaptureOpeningSource(client, ClipboardString(reference, "projectId"), ClipboardString(reference, "itemId"), ClipboardString(reference, "entryId"));
        }
        else
        {
            if (type != "saved") throw new ArgumentException("位置来源无效。");
            ClipboardFields(reference, "type", "projectId", "itemId");
            var project = ClipboardString(reference, "projectId"); var item = ClipboardString(reference, "itemId");
            var saved = _store.Current.Projects.FirstOrDefault(p => p.Id == project)?.Items.FirstOrDefault(i => i.Id == item);
            if (_store.LoadError is not null || saved is null || saved.Kind is not ("folder" or "file" or "app") || PathRules.Validate(saved.Path) is not null)
                throw new ArgumentException("请选择有效文件或文件夹入口。");
            var pathSnapshot = saved.Path; var kindSnapshot = saved.Kind;
            source = new(pathSnapshot, () =>
            {
                var current = _store.Current.Projects.FirstOrDefault(p => p.Id == project)?.Items.FirstOrDefault(i => i.Id == item);
                return current is not null && current.Path == pathSnapshot && current.Kind == kindSnapshot;
            });
        }
        var path = source.Path;
        if (!HistoryWatchService.SafeActivityPath(path, type == "history" && !File.Exists(path) && !Directory.Exists(path)))
            throw new FolderOperationException(ProtocolErrors.AccessDenied, "入口路径已变更或包含重解析点。");
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(parent))
            throw new FolderOperationException(ProtocolErrors.PathNotFound, "所在目录不存在。");
        return new(parent, () => clientAlive() && source.StillAuthorized());
    }
}
