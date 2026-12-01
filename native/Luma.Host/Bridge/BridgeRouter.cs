using System.Text.Json;
using System.IO;
using System.Windows;
using Luma.Host.Services;

namespace Luma.Host.Bridge;

/// <summary>挂接在宿主上的一个前端页面（浮岛 / 管理窗）。PostJson 由窗口实现，内部回到 UI 线程调用 PostWebMessageAsJson。</summary>
public interface IHostClient
{
    string ClientId { get; }
    long SessionGeneration => 0;
    void PostJson(string json);
    void Detach();
}

/// <summary>线程调度抽象：生产用 WPF Dispatcher；测试用同步直通。</summary>
public interface ISyncContext
{
    void Post(Action action);
    Task<T> RunBackground<T>(Func<Task<T>> work);
    Task<T> PostAsync<T>(Func<Task<T>> func);
}

public sealed class DispatcherSyncContext : ISyncContext
{
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    public DispatcherSyncContext(System.Windows.Threading.Dispatcher dispatcher) => _dispatcher = dispatcher;

    public void Post(Action action) => _dispatcher.BeginInvoke(action);

    public Task<T> RunBackground<T>(Func<Task<T>> work) => Task.Run(work);

    public Task<T> PostAsync<T>(Func<Task<T>> func)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.BeginInvoke(async () =>
        {
            try { completion.SetResult(await func()); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        return completion.Task;
    }
}

/// <summary>宿主窗口能力（由 App 实现）：window.sync / window.openSettings / 对话框归属。</summary>
public interface IWindowHost
{
    void SyncDock(bool expanded, Rect[] rects, bool interacting = false, long? visibilityId = null);
    void SyncDockWithProtection(bool expanded, Rect[] rects, bool interacting, long? visibilityId, bool outsideClickProtected, double? surfaceHeight = null) => SyncDock(expanded, rects, interacting, visibilityId);
    void SyncActionDropZone(Rect? rect,long? visibilityId) { }
    void SetDockIdleRelease(bool eligible, long? visibilityId) { }
    ActionDropResult BeginActionDrag(string id,Func<bool> sourceAlive)=>new("cancelled","此宿主不支持动作拖放");
    void OpenSettings(string section);
    IntPtr SettingsOwnerHandle { get; }
    void ShowDock();
    void CloseSearch() { }
    /// <summary>搜索窗边框动作（drag/minimize/maximize）；窗口已关闭返回 false。</summary>
    bool SearchWindowAction(string action) => false;
    bool IsShortcutClientFocused(string clientId) => false;
}

/// <summary>系统文件夹选择对话框抽象；生产实现为 IFileOpenDialog，测试可注入 fake。</summary>
public interface IFolderPicker
{
    /// <summary>返回所选文件夹路径；用户取消返回 null。</summary>
    Task<string?> PickFolderAsync(IntPtr owner);
}

public static class ProtocolErrors
{
    public const string InvalidRequest = "INVALID_REQUEST";
    public const string UnsupportedProtocol = "UNSUPPORTED_PROTOCOL";
    public const string MethodNotFound = "METHOD_NOT_FOUND";
    public const string RevisionConflict = "REVISION_CONFLICT";
    public const string PathNotFound = "PATH_NOT_FOUND";
    public const string AccessDenied = "ACCESS_DENIED";
    public const string IoError = "IO_ERROR";
    public const string Cancelled = "CANCELLED";
    public const string Busy = "BUSY";
    public const string InternalError = "INTERNAL_ERROR";

    public static string MessageFor(string code) => code switch
    {
        UnsupportedProtocol => "协议版本不受支持。",
        MethodNotFound => "内核不支持该方法。",
        RevisionConflict => "配置已在其他窗口更新，请重新载入后再保存。",
        PathNotFound => "文件夹或文件已移动，请重新设置路径。",
        AccessDenied => "没有权限访问该路径。",
        IoError => "配置读写失败，请检查磁盘或稍后重试。",
        Cancelled => "操作已取消。",
        Busy => "内核忙，请稍后重试。",
        InternalError => "内核内部错误。",
        _ => "请求无效。",
    };
}

/// <summary>
/// 协议 v1 路由：解析 WebMessageReceived 的 JSON 请求，分发到 StateStore / LaunchService / FolderPicker / WindowHost，
/// 恰好回一个 response；保存成功后向除来源外的其他页面广播 app.stateChanged。
/// </summary>
public sealed partial class BridgeRouter
{
    private readonly object _gate = new();
    private readonly List<IHostClient> _clients = new();
    private readonly StateStore _store;
    private readonly LaunchService _launcher;
    private readonly IFolderPicker _folderPicker;
    private readonly IWindowHost _windows;
    private readonly ISyncContext _sync;
    private readonly SearchService _search;
    private readonly FolderService _folders;
    private readonly ProjectTestService _projectTests;
    private readonly ShellIconService _icons;
    private readonly FolderThumbnailService _thumbnails;
    private readonly FolderMutationService _folderMutations;
    // Admission precedes RunBackground so arbitrary request bursts cannot queue unbounded thread-pool work.
    private static readonly SemaphoreSlim FolderRepairRequests = new(2, 2);
    private static readonly SemaphoreSlim FolderMutationRequests = new(2, 2);
    private readonly RecentProjectService _recentProjects;
    private readonly ShortcutImportService _imports = new();
    private enum ActionImportMode { Apps, Mixed, Folders }
    private readonly Func<ActionImportMode, Task<string[]>> _actionFilePicker;
    private readonly SystemIntegrationService _integration;
    private readonly UpdateService _updater;
    private readonly HistoryWatchService? _history;
    public ShortcutService? Shortcuts { get; set; }
    public ActionRunner? Actions { get; set; }
    public Luma.Host.Desktop.DesktopOrganizerService? DesktopOrganizer { get; set; }
    public Func<Task<object>>? ActionCapabilities { get; set; }
    private readonly object _actionRequestGate=new();
    private readonly Dictionary<(string Client,string Request),(string RunId,DateTimeOffset At)> _actionRequests=[];
    private ActionRun AdmitAction(IHostClient client,string request,string action,Func<bool>? authorized=null)
    {
        lock(_actionRequestGate)
        {
            var now=DateTimeOffset.UtcNow;
            foreach(var key in _actionRequests.Where(p=>now-p.Value.At>TimeSpan.FromSeconds(60)).Select(p=>p.Key).ToArray())_actionRequests.Remove(key);
            if(_actionRequests.TryGetValue((client.ClientId,request),out var cached))
                return Actions!.GetRun(cached.RunId)??throw new InvalidOperationException("重复请求的运行记录已过期，请重新操作。");
            if(_actionRequests.Count>=256)throw new InvalidOperationException("动作请求过多，请稍后重试。");
            var run=Actions!.Run(action,authorized);_actionRequests[(client.ClientId,request)]=(run.RunId,now);return run;
        }
    }

    public BridgeRouter(StateStore store, LaunchService launcher, IFolderPicker folderPicker, IWindowHost windows, ISyncContext sync, FolderService? folders = null, ShellIconService? icons = null, SystemIntegrationService? integration = null, ProjectTestService? projectTests = null, FolderThumbnailService? thumbnails = null, RecentProjectService? recentProjects = null, UpdateService? updater = null, HistoryWatchService? history = null, IFileClipboard? clipboard = null, Func<Task<string[]>>? actionFilePicker = null)
    {
        _store = store;
        _launcher = launcher;
        _folderPicker = folderPicker;
        _windows = windows;
        _sync = sync;
        _search = new SearchService(store, launch: launcher);
        _folders = folders ?? new FolderService(store);
        _projectTests = projectTests ?? new ProjectTestService(_folders);
        _icons = icons ?? new ShellIconService(store);
        _thumbnails = thumbnails ?? new FolderThumbnailService(_folders);
        _folderMutations = new FolderMutationService(_folders);
        _recentProjects = recentProjects ?? new RecentProjectService(store);
        _integration = integration ?? new SystemIntegrationService();
        _updater = updater ?? new UpdateService();
        _clipboard = clipboard ?? new WindowsFileClipboard();
        _history = history;
        _actionFilePicker = actionFilePicker is null ? PickActionFilesAsync : _ => actionFilePicker();
        if (_history is not null)
        {
            _history.Changed += BroadcastHistoryChanged;
            _launcher.LocalItemOpened += _history.RecordOpened;
            _folders.LocalItemOpened += _history.RecordOpened;
            _folderMutations.DiskChanged += _history.RecordDiskChange;
            _recentProjects.LocalDocumentOpened += path => _history.RecordOpenedFromSearch(path, "file", "recent");
            _search.LocalSearchOpened += path => _history.RecordOpenedFromSearch(path, Directory.Exists(path) ? "folder" : "file");
        }
    }

    public IReadOnlyList<IHostClient> Clients
    {
        get { lock (_gate) return _clients.ToList(); }
    }

    public void Attach(IHostClient client)
    {
        lock (_gate) { _clients.Add(client); _locationClientLeases[client] = new object(); if (_desktopClientLeases.Remove(client, out var oldLease)) oldLease.Alive = false; _desktopClientLeases[client] = new DesktopClientLease(); }
        if (Actions?.Latest is { } run) client.PostJson(SerializeEvent("action.changed", run));
        Log.Info($"桥接客户端接入：{client.ClientId}（当前 {Clients.Count} 个）");
    }

    public void Detach(IHostClient client)
    {
        lock (_gate) { _clients.Remove(client); _locationClientLeases.Remove(client); if (_desktopClientLeases.Remove(client, out var lease)) lease.Alive = false; }
        _folders.Detach(client.ClientId);
        _pasteTickets.Detach(client.ClientId);
        _projectTests.Detach(client.ClientId);
        _recentProjects.Detach(client.ClientId);
        _sync.Post(() => Shortcuts?.Detach(client.ClientId));
        client.Detach();
        Log.Info($"桥接客户端断开：{client.ClientId}（剩余 {Clients.Count} 个）");
    }

    /// <summary>处理一条来自 source 的原始消息。异常兜底为 INTERNAL_ERROR，保证每个请求恰好一个应答。</summary>
    public async Task HandleMessage(IHostClient source, string raw, IReadOnlyList<string>? droppedPaths = null)
    {
        string id = "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("protocol", out var protocolEl) || protocolEl.ValueKind != JsonValueKind.Number || protocolEl.GetInt32() != 1)
            {
                // protocol 缺失/错误只能从消息里尽力取 id 回应；取不到用空 id。
                if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String) id = idEl.GetString() ?? "";
                RespondError(source, id, ProtocolErrors.UnsupportedProtocol);
                return;
            }
            if (!root.TryGetProperty("type", out var typeEl) || typeEl.GetString() != "request")
            {
                if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String) id = idEl.GetString() ?? "";
                RespondError(source, id, ProtocolErrors.InvalidRequest);
                return;
            }
            if (!root.TryGetProperty("id", out var requestIdEl) || requestIdEl.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
            {
                RespondError(source, id, ProtocolErrors.InvalidRequest);
                return;
            }
            id = requestIdEl.GetString() ?? "";
            var method = methodEl.GetString() ?? "";
            var hasParams = root.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object;
            var parameters = hasParams ? paramsEl : default;

            switch (method)
            {
                case "desktop.preview":
                case "desktop.getStatus":
                case "desktop.organize":
                case "desktop.restore":
                case "desktop.saveCategories":
                case "desktop.saveOptions":
                    DesktopEnvelope(root);
                    await HandleDesktopOrganizer(source,id,method,parameters);return;
                case "action.beginDrag":
                    await HandleActionDrag(source,id,parameters);return;
                case "action.run":
                case "action.getRun":
                case "action.cancel":
                case "action.getCapabilities":
                    await HandleAction(source,id,method,parameters);
                    return;
                case "shortcut.getStatus":
                case "shortcut.execute":
                case "shortcut.setRecording":
                    await HandleShortcut(source, id, method, parameters);
                    return;
                case "website.inspect":
                    if (!hasParams || parameters.EnumerateObject().Count() != 1 || !parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String || !WebsiteService.IsUrl(urlEl.GetString()))
                        RespondError(source, id, ProtocolErrors.InvalidRequest);
                    else RespondOk(source, id, await _sync.RunBackground(() => new WebsiteService().ReadAsync(urlEl.GetString()!)));
                    return;
                case "system.getIntegration":
                case "system.setAutoStart":
                case "system.createDesktopShortcut":
                    await HandleSystemIntegration(source, id, method, parameters);
                    return;
                case "app.getState":
                    if (_store.LoadError is { } loadError) RespondError(source, id, ProtocolErrors.IoError, loadError);
                    else
                    {
                        RespondOk(source, id, _store.Current);
                        // Attach can precede page navigation; repeat the latest summary after the renderer handshake.
                        if(Actions?.Latest is { } latest) source.PostJson(SerializeEvent("action.changed",latest));
                    }
                    return;
                case "app.saveState":
                    await HandleSaveState(source, id, parameters);
                    return;
                case "shell.openItem":
                    await HandleOpenItem(source, id, parameters);
                    return;
                case "shell.openLocation":
                    await HandleOpenLocation(source, id, parameters);
                    return;
                case "shell.getIcon":
                    await HandleGetIcon(source, id, parameters);
                    return;
                case "shell.getAppCapabilities":
                    if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != 2 ||
                        !parameters.TryGetProperty("projectId", out var capProject) || capProject.ValueKind != JsonValueKind.String ||
                        !parameters.TryGetProperty("itemId", out var capItem) || capItem.ValueKind != JsonValueKind.String)
                    { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                    RespondOk(source, id, new { recentSupported = await _recentProjects.SupportsRecentAsync(source.ClientId, capProject.GetString()!, capItem.GetString()!) });
                    return;
                case "folder.transfer":
                    await HandleFolderTransfer(source, id, parameters, droppedPaths);
                    return;
                case "shell.getRecent":
                case "shell.openRecent":
                    await HandleRecentProjects(source, id, method, parameters);
                    return;
                case "folder.getThumbnail":
                    await HandleGetThumbnail(source, id, parameters);
                    return;
                case "folder.getPath":
                case "folder.createFolder":
                case "folder.rename":
                case "folder.move":
                    await HandleFolderMutation(source, id, method, parameters);
                    return;
                case "folder.resolveReference":
                    ClipboardFields(parameters, "projectId", "itemId", "entryId");
                    var referenceProject = ClipboardString(parameters, "projectId"); var referenceItem = ClipboardString(parameters, "itemId"); var referenceEntry = ClipboardString(parameters, "entryId");
                    if (!await FolderMutationRequests.WaitAsync(0)) { RespondError(source, id, ProtocolErrors.Busy); return; }
                    try { RespondOk(source, id, await _sync.RunBackground(() => Task.FromResult(_imports.Resolve([_folders.ResolveMutationEntry(source.ClientId, referenceProject, referenceItem, referenceEntry).Path])))); }
                    finally { FolderMutationRequests.Release(); }
                    return;
                case "folder.list":
                case "folder.open":
                    await HandleFolder(source, id, method, parameters);
                    return;
                case "project.detectTest":
                case "project.runTest":
                    await HandleProjectTest(source, id, method, parameters);
                    return;
                case "shell.pickFolder":
                    await HandlePickFolder(source, id);
                    return;
                case "action.pickFiles":
                case "action.resolveDrop":
                    if (!hasParams || source.ClientId != "settings" || !Clients.Contains(source) || !TryActionImportMode(parameters, out var importMode) ||
                        (method == "action.resolveDrop" && importMode == ActionImportMode.Folders))
                    { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                    IReadOnlyList<string> actionPaths;
                    if (method == "action.resolveDrop")
                    {
                        if (droppedPaths is null || droppedPaths.Count is < 1 or > 100)
                        { RespondError(source, id, ProtocolErrors.InvalidRequest, "请从资源管理器拖入实际目标。"); return; }
                        actionPaths = droppedPaths;
                    }
                    else actionPaths = await _sync.PostAsync(() => _actionFilePicker(importMode));
                    if (!Clients.Contains(source)) { RespondError(source, id, ProtocolErrors.Cancelled); return; }
                    if (actionPaths.Count == 0) { RespondOk(source, id, Array.Empty<ImportedShortcut>()); return; }
                    var selectedTargets = await _imports.ResolveForActionAsync(actionPaths);
                    if (selectedTargets.Any(entry => entry.Kind switch
                    {
                        "app" => importMode == ActionImportMode.Folders || !Path.GetExtension(entry.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase),
                        "folder" => importMode == ActionImportMode.Apps,
                        "file" => importMode != ActionImportMode.Mixed,
                        _ => true
                    }))
                    { RespondError(source, id, ProtocolErrors.InvalidRequest, importMode == ActionImportMode.Folders ? "请重新选择实际文件夹。" : "动作软件步骤只接受实际 EXE 或指向 EXE 的快捷方式。"); return; }
                    RespondOk(source, id, selectedTargets);
                    return;
                case "shell.pickFiles":
                    var files = await _sync.PostAsync(() =>
                    {
                        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, DereferenceLinks = false, CheckFileExists = true, Title = "添加软件或文件", Filter = "软件和文件|*.*" };
                        var owner = _windows.SettingsOwnerHandle;
                        var ownerWindow = System.Windows.Interop.HwndSource.FromHwnd(owner)?.RootVisual as Window;
                        var selected = ownerWindow is null ? dialog.ShowDialog() : dialog.ShowDialog(ownerWindow);
                        return Task.FromResult(selected == true ? dialog.FileNames : Array.Empty<string>());
                    });
                    RespondOk(source, id, await _sync.RunBackground(() => Task.FromResult(_imports.Resolve(files))));
                    return;
                case "shell.resolveDrop":
                    if (droppedPaths is null || droppedPaths.Count == 0 || droppedPaths.Count > 100)
                        RespondError(source, id, ProtocolErrors.InvalidRequest, "请从资源管理器拖入真实的文件夹、软件或文件（最多 100 项）。");
                    else RespondOk(source, id, await _sync.RunBackground(() => Task.FromResult(_imports.Resolve(droppedPaths))));
                    return;
                case "clipboard.write":
                case "clipboard.prepare":
                case "folder.paste":
                    await HandleClipboard(source, id, method, parameters);
                    return;
                case "search.query":
                    if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("query", out var queryEl) || queryEl.ValueKind != JsonValueKind.String || !parameters.TryGetProperty("scope", out var scopeEl) || scopeEl.ValueKind != JsonValueKind.String || queryEl.GetString()!.Length > 200 || scopeEl.GetString() is not ("all" or "shortcuts" or "files" or "content" or "settings"))
                        RespondError(source, id, ProtocolErrors.InvalidRequest);
                    else if (parameters.TryGetProperty("appAliases", out var aliasEl) && aliasEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || parameters.TryGetProperty("fuzzyNames", out var fuzzyEl) && fuzzyEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) RespondError(source, id, ProtocolErrors.InvalidRequest);
                    else RespondOk(source, id, await _search.QueryAsync(source.ClientId, queryEl.GetString()!, scopeEl.GetString()!, !parameters.TryGetProperty("appAliases", out var aliasValue) || aliasValue.GetBoolean(), parameters.TryGetProperty("fuzzyNames", out var fuzzyValue) && fuzzyValue.GetBoolean()));
                    return;
                case "search.open":
                    if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("resultId", out var resultEl) || resultEl.ValueKind != JsonValueKind.String)
                    { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                    var target = parameters.TryGetProperty("target", out var targetEl) && targetEl.ValueKind == JsonValueKind.String ? targetEl.GetString()! : "file";
                    if (parameters.EnumerateObject().Any(p => p.Name is not ("resultId" or "target")) || parameters.TryGetProperty("target", out targetEl) && (targetEl.ValueKind != JsonValueKind.String || target is not ("file" or "folder")))
                    { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                    var outcome = await _sync.RunBackground(() => Task.FromResult(_search.Open(source.ClientId, id, resultEl.GetString()!, target)));
                    if (outcome.Accepted) RespondOk(source, id, new { accepted = true, openingResult = outcome.OpeningResult, verified = outcome.Verified });
                    else RespondError(source, id, outcome.ErrorCode ?? ProtocolErrors.InternalError, outcome.Message);
                    return;
                case "search.window":
                case "search.openUrl":
                    await HandleSearchWindow(source, id, method, parameters);
                    return;
                case "history.list":
                case "history.open":
                case "history.remove":
                case "history.clear":
                    await HandleHistory(source, id, method, parameters, hasParams);
                    return;
                case "window.closeSearch":
                    _sync.Post(_windows.CloseSearch);
                    RespondOk(source, id, new { accepted = true });
                    return;
                case "window.sync":
                    HandleWindowSync(source, id, parameters);
                    return;
                case "window.openSettings":
                    HandleOpenSettings(source, id, parameters);
                    return;
                case "update.check":
                    if (hasParams && parameters.EnumerateObject().Any()) { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                    try { RespondOk(source, id, await _sync.RunBackground(_updater.CheckAsync)); }
                    catch (Exception ex)
                    {
                        Log.Error($"update.check 失败：{ex.Message}");
                        RespondError(source, id, ProtocolErrors.InternalError, ex.Message);
                    }
                    return;
                case "update.download":
                    await HandleUpdateDownload(source, id, parameters);
                    return;
                case "update.apply":
                    await HandleUpdateApply(source, id, parameters);
                    return;
                default:
                    RespondError(source, id, ProtocolErrors.MethodNotFound);
                    return;
            }
        }
        catch (FolderOperationException ex)
        {
            RespondError(source, id, ex.Code, ex.Message);
        }
        catch (SystemIntegrationException ex)
        {
            RespondError(source, id, ex.Code, ex.Message);
        }
        catch (JsonException)
        {
            RespondError(source, id, ProtocolErrors.InvalidRequest);
        }
        catch (ArgumentException ex)
        {
            RespondError(source, id, ProtocolErrors.InvalidRequest, ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error($"处理消息异常 method 路径 id={id}: {ex}");
            RespondError(source, id, ProtocolErrors.InternalError);
        }
    }

    private Task<string[]> PickActionFilesAsync(ActionImportMode mode)
    {
        var owner = _windows.SettingsOwnerHandle;
        var ownerWindow = System.Windows.Interop.HwndSource.FromHwnd(owner)?.RootVisual as Window;
        if (mode == ActionImportMode.Folders)
        {
            var folders = new Microsoft.Win32.OpenFolderDialog { Multiselect = true, Title = "添加文件夹到动作" };
            var accepted = ownerWindow is null ? folders.ShowDialog() : folders.ShowDialog(ownerWindow);
            return Task.FromResult(accepted == true ? folders.FolderNames : Array.Empty<string>());
        }
        var mixed = mode == ActionImportMode.Mixed;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true, DereferenceLinks = false, CheckFileExists = true,
            Title = mixed ? "添加软件或文件到动作" : "为动作选择软件 EXE 或快捷方式",
            Filter = mixed ? "软件和文件|*.*" : "软件和快捷方式|*.exe;*.lnk|所有文件|*.*",
        };
        var selected = ownerWindow is null ? dialog.ShowDialog() : dialog.ShowDialog(ownerWindow);
        return Task.FromResult(selected == true ? dialog.FileNames : Array.Empty<string>());
    }

    private static bool TryActionImportMode(JsonElement parameters, out ActionImportMode mode)
    {
        mode = ActionImportMode.Apps;
        if (parameters.ValueKind != JsonValueKind.Object) return false;
        if (!parameters.EnumerateObject().Any()) return true;
        if (parameters.EnumerateObject().Count() != 1 || !parameters.TryGetProperty("mode", out var value) || value.ValueKind != JsonValueKind.String)
            return false;
        switch (value.GetString())
        {
            case "mixed": mode = ActionImportMode.Mixed; return true;
            case "folders": mode = ActionImportMode.Folders; return true;
            default: return false;
        }
    }

    private async Task HandleRecentProjects(IHostClient source, string id, string method, JsonElement parameters)
    {
        var last = method == "shell.getRecent" ? "limit" : "entryId";
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != 3 ||
            parameters.EnumerateObject().Any(p => p.Name is not ("projectId" or "itemId") && p.Name != last) ||
            !parameters.TryGetProperty("projectId", out var project) || project.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty("itemId", out var item) || item.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty(last, out var value))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        if (method == "shell.getRecent")
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var limit) || limit is < 6 or > 10)
            { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
            RespondOk(source, id, await _recentProjects.GetAsync(source.ClientId, project.GetString()!, item.GetString()!, limit));
        }
        else
        {
            if (value.ValueKind != JsonValueKind.String)
            { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
            RespondOk(source, id, new { accepted = await _recentProjects.OpenAsync(source.ClientId, project.GetString()!, item.GetString()!, value.GetString()!) });
        }
    }

    private async Task HandleProjectTest(IHostClient source, string id, string method, JsonElement parameters)
    {
        var tokenName = method == "project.detectTest" ? "folderId" : "taskId";
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != 3 ||
            parameters.EnumerateObject().Any(p => p.Name is not ("projectId" or "itemId") && p.Name != tokenName) ||
            !parameters.TryGetProperty("projectId", out var project) || project.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty("itemId", out var item) || item.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty(tokenName, out var token) || token.ValueKind != JsonValueKind.String ||
            new[] { project.GetString(), item.GetString(), token.GetString() }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 200))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        if (method == "project.detectTest")
            RespondOk(source, id, new { task = await _projectTests.DetectAsync(source.ClientId, project.GetString()!, item.GetString()!, token.GetString()!) });
        else
            RespondOk(source, id, new { opened = await _projectTests.RunAsync(source.ClientId, project.GetString()!, item.GetString()!, token.GetString()!) });
    }

    private async Task HandleShortcut(IHostClient source, string id, string method, JsonElement parameters)
    {
        var expected = method == "shortcut.getStatus" ? 0 : 1;
        var field = method == "shortcut.setRecording" ? "active" : "id";
        if (!Clients.Contains(source) || parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != expected ||
            (expected == 1 && (!parameters.TryGetProperty(field, out var value) ||
            (field == "active" ? value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) :
                value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()) || value.GetString()!.Length > 200))))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        var result = await _sync.PostAsync<object>(async () =>
        {
            if (!Clients.Contains(source)) return new { accepted = false };
            if (method == "shortcut.getStatus") return new { bindings = Shortcuts?.GetStatus() ?? [] };
            if (method == "shortcut.setRecording")
            {
                var active = parameters.GetProperty("active").GetBoolean();
                var accepted = Shortcuts is not null && (!active || _windows.IsShortcutClientFocused(source.ClientId));
                if (accepted) Shortcuts!.SetRecording(source.ClientId, active);
                return new { accepted };
            }
            return new { accepted = Shortcuts is not null && source.ClientId == "dock" &&
                await Shortcuts.ExecutePanelAsync(parameters.GetProperty("id").GetString()!, _windows.IsShortcutClientFocused(source.ClientId)) };
        });
        RespondOk(source, id, result);
    }

    private async Task HandleSystemIntegration(IHostClient source, string id, string method, JsonElement parameters)
    {
        var setting = method == "system.setAutoStart";
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != (setting ? 1 : 0) ||
            (setting && (!parameters.TryGetProperty("enabled", out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }

        // Shell shortcut COM stays on the UI STA. No unbounded background COM work.
        var result = await _sync.PostAsync(() => Task.FromResult(method switch
        {
            "system.setAutoStart" => _integration.SetAutoStart(parameters.GetProperty("enabled").GetBoolean()),
            "system.createDesktopShortcut" => _integration.CreateDesktopShortcut(),
            _ => _integration.GetIntegration(),
        }));
        RespondOk(source, id, result);
    }

    private async Task HandleGetIcon(IHostClient source, string id, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object) { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        var isAction = parameters.TryGetProperty("actionId", out _);
        var ownerKey = isAction ? "actionId" : "projectId";
        var itemKey = isAction ? "targetId" : "itemId";
        var expected = parameters.TryGetProperty("size", out _) ? 3 : 2;
        if (parameters.EnumerateObject().Count() != expected ||
            !parameters.TryGetProperty(ownerKey, out var owner) || owner.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty(itemKey, out var item) || item.ValueKind != JsonValueKind.String)
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        var target = isAction ? new SavedTarget { ActionId = owner.GetString(), TargetId = item.GetString() }
            : new SavedTarget { ProjectId = owner.GetString(), ItemId = item.GetString() };
        var size = 64;
        if (parameters.TryGetProperty("size", out var value) && (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out size) || size is not (32 or 48 or 64 or 96)))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        RespondOk(source, id, new { dataUrl = await _icons.GetAsync(target, size) });
    }

    private async Task HandleFolderTransfer(IHostClient source, string id, JsonElement parameters, IReadOnlyList<string>? droppedPaths)
    {
        var required = new[] { "operation", "targetProject", "targetItem", "targetFolderId" };
        var optional = new[] { "sourceProject", "sourceItem", "sourceEntryId" };
        if (parameters.ValueKind != JsonValueKind.Object ||
            parameters.EnumerateObject().Select(p => p.Name).Distinct().Count() != parameters.EnumerateObject().Count() ||
            parameters.EnumerateObject().Any(p => !required.Contains(p.Name) && !optional.Contains(p.Name)) ||
            required.Any(p => !parameters.TryGetProperty(p, out _)) ||
            parameters.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()) || p.Value.GetString()!.Length > 200))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        string Value(string field) => parameters.GetProperty(field).GetString()!;
        var operation = Value("operation");
        var external = droppedPaths is { Count: > 0 };
        var hasSource = parameters.TryGetProperty("sourceProject", out _);
        if (operation is not ("copy" or "move" or "link") ||
            (external ? droppedPaths!.Count > 100 || optional.Any(p => parameters.TryGetProperty(p, out _)) :
             !hasSource || !parameters.TryGetProperty("sourceItem", out _)))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        if (!await FolderMutationRequests.WaitAsync(0)) { RespondError(source, id, ProtocolErrors.Busy); return; }
        try
        {
            var targetProject = Value("targetProject"); var targetItem = Value("targetItem"); var folderId = Value("targetFolderId");
            RespondOk(source, id, await _sync.RunBackground(async () =>
            {
                string[] paths;
                Action? validate = null;
                if (external) paths = droppedPaths!.ToArray();
                else
                {
                    var project = Value("sourceProject"); var item = Value("sourceItem");
                    string Resolve()
                    {
                        if (parameters.TryGetProperty("sourceEntryId", out var entry))
                            return _folders.ResolveMutationEntry(source.ClientId, project, item, entry.GetString()!).Path;
                        if (_store.LoadError is not null) throw new FolderOperationException(ProtocolErrors.IoError, "配置无法读取。");
                        var saved = _store.Current.Projects.FirstOrDefault(p => p.Id == project)?.Items.FirstOrDefault(i => i.Id == item);
                        if (saved is null || saved.Kind is not ("file" or "folder" or "app"))
                            throw new FolderOperationException(ProtocolErrors.InvalidRequest, "请选择已保存的文件、文件夹或软件入口。");
                        return saved.Path;
                    }
                    var path = Resolve(); paths = [path];
                    validate = () => { if (!StringComparer.OrdinalIgnoreCase.Equals(Resolve(), path)) throw new FolderOperationException(ProtocolErrors.InvalidRequest, "源入口已变更，请重新拖入。"); };
                }
                return await _folderMutations.TransferAsync(source.ClientId, targetProject, targetItem, folderId, paths, operation, validate);
            }));
        }
        finally { FolderMutationRequests.Release(); }
    }

    private async Task HandleFolderMutation(IHostClient source, string id, string method, JsonElement parameters)
    {
        var move = method == "folder.move";
        var create = method == "folder.createFolder";
        var allowed = move
            ? new[] { "sourceProject", "sourceItem", "sourceEntryIds", "targetProject", "targetItem", "targetFolderId" }
            : method == "folder.getPath" ? new[] { "projectId", "itemId", "entryId" }
            : new[] { "projectId", "itemId", create ? "folderId" : "entryId", "name" };
        bool ValidString(string property, int limit) => parameters.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) && value.GetString()!.Length <= limit;
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != allowed.Length ||
            parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != allowed.Length ||
            parameters.EnumerateObject().Any(p => !allowed.Contains(p.Name, StringComparer.Ordinal)) ||
            allowed.Where(p => p != "sourceEntryIds").Any(p => !ValidString(p, p == "name" ? 255 : 200)))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        string[] entries = [];
        if (move)
        {
            var array = parameters.GetProperty("sourceEntryIds");
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is < 1 or > 100 ||
                array.EnumerateArray().Any(entry => entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString()) || entry.GetString()!.Length > 200))
            { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
            entries = array.EnumerateArray().Select(entry => entry.GetString()!).ToArray();
            if (entries.Distinct(StringComparer.Ordinal).Count() != entries.Length)
            { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        }
        if (!await FolderMutationRequests.WaitAsync(0)) { RespondError(source, id, ProtocolErrors.Busy); return; }
        try
        {
            // Extract values before scheduling; no caller path or command can enter the service.
            string Value(string property) => parameters.GetProperty(property).GetString()!;
            if (move)
            {
                var sourceProject = Value("sourceProject"); var sourceItem = Value("sourceItem");
                var targetProject = Value("targetProject"); var targetItem = Value("targetItem"); var targetFolder = Value("targetFolderId");
                RespondOk(source, id, await _sync.RunBackground(() => _folderMutations.MoveAsync(source.ClientId, sourceProject, sourceItem, entries, targetProject, targetItem, targetFolder)));
            }
            else
            {
                var project = Value("projectId"); var item = Value("itemId"); var token = Value(create ? "folderId" : "entryId");
                if (method == "folder.getPath")
                    RespondOk(source, id, new { path = await _sync.RunBackground(() => _folderMutations.GetPathAsync(source.ClientId, project, item, token)) });
                else
                {
                    var name = Value("name");
                    var result = await _sync.RunBackground(() => create
                        ? _folderMutations.CreateFolderAsync(source.ClientId, project, item, token, name)
                        : _folderMutations.RenameAsync(source.ClientId, project, item, token, name));
                    RespondOk(source, id, result);
                }
            }
        }
        finally { FolderMutationRequests.Release(); }
    }

    private async Task HandleGetThumbnail(IHostClient source, string id, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            parameters.EnumerateObject().Any(p => p.Name is not ("projectId" or "itemId" or "entryId" or "size")) ||
            parameters.EnumerateObject().Select(p => p.Name).Distinct().Count() != parameters.EnumerateObject().Count() ||
            !parameters.TryGetProperty("projectId", out var project) || project.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty("itemId", out var item) || item.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty("entryId", out var entry) || entry.ValueKind != JsonValueKind.String)
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        var size = 64;
        if (parameters.TryGetProperty("size", out var value) &&
            (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out size) || size is not (64 or 96 or 128)))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        RespondOk(source, id, new { dataUrl = await _thumbnails.GetAsync(source.ClientId, project.GetString()!, item.GetString()!, entry.GetString()!, size) });
    }

    private async Task HandleFolder(IHostClient source, string id, string method, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("projectId", out var project) || project.ValueKind != JsonValueKind.String ||
            !parameters.TryGetProperty("itemId", out var item) || item.ValueKind != JsonValueKind.String ||
            parameters.EnumerateObject().Any(p => p.Name is not ("projectId" or "itemId") && p.Name != (method == "folder.list" ? "folderId" : "entryId")))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        if (method == "folder.list")
        {
            string? folderId = null;
            if (parameters.TryGetProperty("folderId", out var folder))
            {
                if (folder.ValueKind != JsonValueKind.String) { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                folderId = folder.GetString();
            }
            if (folderId is null)
            {
                if (!await FolderRepairRequests.WaitAsync(0)) { RespondError(source, id, ProtocolErrors.Busy); return; }
                try { await _sync.RunBackground(() => { _launcher.RepairFolderForBrowse(project.GetString()!, item.GetString()!); return Task.FromResult(true); }); }
                finally { FolderRepairRequests.Release(); }
            }
            RespondOk(source, id, await _folders.ListAsync(source.ClientId, project.GetString()!, item.GetString()!, folderId));
        }
        else
        {
            if (!parameters.TryGetProperty("entryId", out var entry) || entry.ValueKind != JsonValueKind.String)
            { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
            var outcome = await _folders.OpenAsync(source.ClientId, id, project.GetString()!, item.GetString()!, entry.GetString()!);
            if (outcome.Accepted) { Log.Info($"folder.open 启动 project={project.GetString()} item={item.GetString()}"); RespondOk(source, id, new { accepted = true, openingResult = outcome.OpeningResult, verified = outcome.Verified }); }
            else RespondError(source, id, outcome.ErrorCode ?? ProtocolErrors.InternalError, outcome.Message);
        }
    }

    private async Task HandleSaveState(IHostClient source, string id, JsonElement parameters)
    {
        long expectedRevision;
        AppState incoming;
        try
        {
            if (parameters.ValueKind != JsonValueKind.Object ||
                !parameters.TryGetProperty("state", out var stateEl) || stateEl.ValueKind != JsonValueKind.Object ||
                !parameters.TryGetProperty("expectedRevision", out var revEl) || revEl.ValueKind != JsonValueKind.Number)
            {
                RespondError(source, id, ProtocolErrors.InvalidRequest);
                return;
            }
            expectedRevision = revEl.GetInt64();
            incoming = stateEl.Deserialize<AppState>(ContractsJson.Options)
                       ?? throw new JsonException("state 反序列化为空");
        }
        catch (JsonException)
        {
            RespondError(source, id, ProtocolErrors.InvalidRequest);
            return;
        }

        var result = await _sync.RunBackground(async () => _store.Save(incoming, expectedRevision));        switch (result.Outcome)
        {
            case SaveOutcome.Saved:
                RespondOk(source, id, result.State!);
                BroadcastStateChanged(result.State!, except: source);
                return;
            case SaveOutcome.RevisionConflict:
                RespondError(source, id, ProtocolErrors.RevisionConflict);
                return;
            case SaveOutcome.InvalidState:
                RespondError(source, id, ProtocolErrors.InvalidRequest, result.Message);
                return;
            default:
                RespondError(source, id, ProtocolErrors.IoError, result.Message);
                return;
        }
    }

    private async Task HandleOpenItem(IHostClient source, string id, JsonElement parameters)
    {
        string? projectId = null, itemId = null, requestId = id;
        if (parameters.ValueKind == JsonValueKind.Object)
        {
            if (parameters.TryGetProperty("projectId", out var p) && p.ValueKind == JsonValueKind.String) projectId = p.GetString();
            if (parameters.TryGetProperty("itemId", out var i) && i.ValueKind == JsonValueKind.String) itemId = i.GetString();
        }
        if (string.IsNullOrEmpty(projectId) || string.IsNullOrEmpty(itemId))
        {
            RespondError(source, id, ProtocolErrors.InvalidRequest, "projectId 与 itemId 不能为空。");
            return;
        }
        var original = false;
        if (parameters.TryGetProperty("original", out var originalValue))
        {
            if(originalValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) {RespondError(source,id,ProtocolErrors.InvalidRequest);return;}
            original=originalValue.GetBoolean();
        }
        var project = _store.Current.Projects.FirstOrDefault(p => p.Id == projectId);
        if (!original && project?.Items.Any(i=>i.Id==itemId)==true && project.WorkflowId is { } workflow)
        {
            if(Actions is null){RespondError(source,id,ProtocolErrors.Busy,"动作服务未就绪。");return;}
            try
            {
                var run=AdmitAction(source,id,workflow,()=>{var current=_store.Current.Projects.FirstOrDefault(p=>p.Id==projectId);return current?.WorkflowId==workflow && current.Items.Any(i=>i.Id==itemId);});
                RespondOk(source,id,new{accepted=true,openingResult=(string?)null,verified=false,run});
            }
            catch(InvalidOperationException ex){RespondError(source,id,ProtocolErrors.InvalidRequest,ex.Message);}
            return;
        }
        // 网络路径探针可能耗时 5 秒，必须在后台执行，不阻塞 UI。
        var outcome = await _sync.RunBackground(async () => _launcher.OpenItem(requestId, projectId!, itemId!));
        if (outcome.Accepted) RespondOk(source, id, new { accepted = true, openingResult = outcome.OpeningResult, verified = outcome.Verified });
        else RespondError(source, id, outcome.ErrorCode ?? ProtocolErrors.InternalError, outcome.Message);
    }

    private async Task HandlePickFolder(IHostClient source, string id)
    {
        var owner = _windows.SettingsOwnerHandle;
        // 对话框必须运行在 STA UI 线程；模态期间 Dispatcher 继续泵消息，浮岛与其他请求不受影响。
        var path = await _sync.PostAsync(() => _folderPicker.PickFolderAsync(owner));
        if (path is null)
        {
            RespondOk(source, id, null);
            return;
        }
        var name = FolderDisplayName(path);
        RespondOk(source, id, new { path, name });
    }

    public static string FolderDisplayName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var name = System.IO.Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private async Task HandleActionDrag(IHostClient source,string id,JsonElement p){
        var session=source.SessionGeneration;
        bool Live(){lock(_gate)return source.SessionGeneration==session&&_clients.Any(c=>ReferenceEquals(c,source));}
        if(source.ClientId!="settings"||!Live()||p.ValueKind!=JsonValueKind.Object||p.EnumerateObject().Count()!=1||!p.TryGetProperty("id",out var value)||value.ValueKind!=JsonValueKind.String||!ActionGraphValidator.ValidId(value.GetString()??"")){RespondError(source,id,ProtocolErrors.InvalidRequest);return;}
        try{var result=await _sync.PostAsync(()=>Task.FromResult(_windows.BeginActionDrag(value.GetString()!,Live)));RespondOk(source,id,new{status=result.Status,message=result.Message});}catch(InvalidOperationException e){RespondError(source,id,ProtocolErrors.InvalidRequest,e.Message);}
    }

    private void HandleWindowSync(IHostClient source, string id, JsonElement parameters)
    {
        try
        {
            if (parameters.ValueKind != JsonValueKind.Object ||
                !parameters.TryGetProperty("expanded", out var expandedEl) || expandedEl.ValueKind != JsonValueKind.True && expandedEl.ValueKind != JsonValueKind.False ||
                !parameters.TryGetProperty("rects", out var rectsEl) || rectsEl.ValueKind != JsonValueKind.Array)
            {
                RespondError(source, id, ProtocolErrors.InvalidRequest);
                return;
            }
            var expanded = expandedEl.GetBoolean();
            double? surfaceHeight = null;
            if (parameters.TryGetProperty("surfaceHeight", out var heightEl))
            {
                if (source.ClientId != "dock" || heightEl.ValueKind != JsonValueKind.Number ||
                    !heightEl.TryGetDouble(out var value) || !double.IsFinite(value) || value is < 96 or > 4096)
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                surfaceHeight = value;
            }
            var collapseReason = "unknown";
            if (parameters.TryGetProperty("collapseReason", out var reasonEl))
            {
                if (reasonEl.ValueKind != JsonValueKind.String || reasonEl.GetString() is not
                    ("launch" or "pointer-leave" or "escape" or "entry-click" or "host" or "unknown"))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                collapseReason = reasonEl.GetString()!;
            }
            long? visibilityId = null;
            if (parameters.TryGetProperty("visibilityId", out var visibilityEl))
            {
                if (visibilityEl.ValueKind != JsonValueKind.Number || !visibilityEl.TryGetDouble(out var value) ||
                    !double.IsFinite(value) || value < 0 || value > 9007199254740991L || value != Math.Truncate(value))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                visibilityId = (long)value;
            }
            var interacting = false;
            var outsideClickProtected = false;
            if (parameters.TryGetProperty("outsideClickProtected", out var protectionEl))
            {
                if (protectionEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                outsideClickProtected = protectionEl.GetBoolean();
            }
            if (parameters.TryGetProperty("interacting", out var interactingEl))
            {
                if (interactingEl.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                interacting = interactingEl.GetBoolean();
            }
            var rects = new List<Rect>();
            foreach (var rectEl in rectsEl.EnumerateArray())
            {
                if (rectEl.ValueKind != JsonValueKind.Object) continue;
                if (!rectEl.TryGetProperty("x", out var x) || !rectEl.TryGetProperty("y", out var y) ||
                    !rectEl.TryGetProperty("width", out var w) || !rectEl.TryGetProperty("height", out var h)) continue;
                if (x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number ||
                    w.ValueKind != JsonValueKind.Number || h.ValueKind != JsonValueKind.Number) continue;
                rects.Add(new Rect(x.GetDouble(), y.GetDouble(), w.GetDouble(), h.GetDouble()));
            }
            if (rects.Count == 0 && expanded)
            {
                RespondError(source, id, ProtocolErrors.InvalidRequest, "expanded=true 时 rects 不能为空。");
                return;
            }
            Rect? actionDropRect=null;
            if(parameters.TryGetProperty("actionDropRect",out var dropEl)){
                if(source.ClientId!="dock"||dropEl.ValueKind!=JsonValueKind.Object||dropEl.EnumerateObject().Count()!=4||!dropEl.TryGetProperty("x",out var dx)||!dropEl.TryGetProperty("y",out var dy)||!dropEl.TryGetProperty("width",out var dw)||!dropEl.TryGetProperty("height",out var dh)||!dx.TryGetDouble(out var ax)||!dy.TryGetDouble(out var ay)||!dw.TryGetDouble(out var aw)||!dh.TryGetDouble(out var ah)||!double.IsFinite(ax)||!double.IsFinite(ay)||!double.IsFinite(aw)||!double.IsFinite(ah)||ax<0||ay<0||aw<24||aw>200||ah<24||ah>160){RespondError(source,id,ProtocolErrors.InvalidRequest);return;}
                actionDropRect=new Rect(ax,ay,aw,ah);
            }
            var rectsCopy = rects.ToArray();
            var documentGeneration = source.SessionGeneration;
            var mayRelease = !expanded && !interacting && !outsideClickProtected &&
                parameters.TryGetProperty("idleReleaseEligible", out var eligible) && eligible.ValueKind == JsonValueKind.True;
            _sync.Post(() =>
            {
                try
                {
                    if (source.SessionGeneration != documentGeneration) return;
                    if (Log.Detailed && !expanded && source.ClientId == "dock") Log.Info($"前端收起确认 reason={collapseReason} visibilityId={visibilityId}");
                    _windows.SyncDockWithProtection(expanded, rectsCopy, interacting, visibilityId, outsideClickProtected, surfaceHeight);
                    if (source.ClientId == "dock")
                    {
                        _windows.SyncActionDropZone(expanded ? actionDropRect : null, visibilityId);
                        _windows.SetDockIdleRelease(mayRelease, visibilityId);
                    }
                    RespondOk(source, id, new { applied = true });
                }
                catch (Exception ex)
                {
                    Log.Error($"window.sync 应用失败: {ex.Message}");
                    RespondError(source, id, ProtocolErrors.InternalError);
                }
            });
        }
        catch (Exception ex)
        {
            Log.Error($"window.sync 处理失败: {ex.Message}");
            RespondError(source, id, ProtocolErrors.InternalError);
        }
    }

    private void HandleOpenSettings(IHostClient source, string id, JsonElement parameters)
    {
        var section = "projects";
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("section", out var sectionEl) && sectionEl.ValueKind == JsonValueKind.String)
        {
            var value = sectionEl.GetString();
            if (value is "projects" or "appearance" or "search" or "history" or "shortcuts" or "actions" or "opening" or "desktop") section = value;
            else
            {
                RespondError(source, id, ProtocolErrors.InvalidRequest, "section 仅支持 projects / appearance / search / history / shortcuts / actions / opening / desktop。");
                return;
            }
        }
        var sectionCopy = section;
        _sync.Post(() => _windows.OpenSettings(sectionCopy));
        RespondOk(source, id, new { accepted = true });
    }

    private async Task HandleSearchWindow(IHostClient source, string id, string method, JsonElement parameters)
    {
        if (source.ClientId != "search")
        {
            RespondError(source, id, ProtocolErrors.InvalidRequest, "仅搜索窗可以执行该操作。");
            return;
        }
        if (method == "search.window")
        {
            if (parameters.ValueKind != JsonValueKind.Object ||
                parameters.EnumerateObject().Count() != 1 ||
                parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 1 ||
                !parameters.TryGetProperty("action", out var actionEl) || actionEl.ValueKind != JsonValueKind.String ||
                actionEl.GetString() is not ("drag" or "minimize" or "maximize"))
            { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
            var action = actionEl.GetString()!;
            RespondOk(source, id, new { accepted = await _sync.PostAsync(() => Task.FromResult(_windows.SearchWindowAction(action))) });
            return;
        }
        if (parameters.ValueKind != JsonValueKind.Object ||
            parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 1 ||
            !parameters.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String)
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        var url = urlEl.GetString()!;
        if (url.Length > 2048 || !WebsiteService.IsUrl(url))
        {
            RespondError(source, id, ProtocolErrors.InvalidRequest, "网址无效，仅支持不超过 2048 字符的 HTTP(S) 地址。");
            return;
        }
        var outcome = await _sync.RunBackground(() => Task.FromResult(_launcher.OpenUrl(url)));
        if (outcome.Accepted) RespondOk(source, id, new { accepted = true, openingResult = outcome.OpeningResult, verified = outcome.Verified });
        else RespondError(source, id, outcome.ErrorCode ?? ProtocolErrors.InternalError, outcome.Message);
    }

    private async Task HandleHistory(IHostClient source, string id, string method, JsonElement parameters, bool hasParams)
    {
        if (_history is null)
        {
            RespondError(source, id, ProtocolErrors.InternalError, "最近历史服务不可用。");
            return;
        }
        switch (method)
        {
            case "history.list":
                if (hasParams && (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Any()))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                RespondOk(source, id, await _sync.RunBackground(() => Task.FromResult(WireEntries(_history.List()))));
                return;
            case "history.clear":
                if (hasParams && (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Any()))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                RespondOk(source, id, new { accepted = await _sync.RunBackground(() => Task.FromResult(_history.Clear())) });
                return;
            default:
                var open = method == "history.open";
                var allowed = open ? new[] { "id", "target" } : new[] { "id" };
                if (parameters.ValueKind != JsonValueKind.Object ||
                    parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != allowed.Length ||
                    parameters.EnumerateObject().Any(p => !allowed.Contains(p.Name, StringComparer.Ordinal)) ||
                    !parameters.TryGetProperty("id", out var entryEl) || entryEl.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(entryEl.GetString()) || entryEl.GetString()!.Length > 64)
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                var entry = entryEl.GetString()!;
                if (!open)
                {
                    RespondOk(source, id, new { accepted = await _sync.RunBackground(() => Task.FromResult(_history.Remove(entry))) });
                    return;
                }
                if (!parameters.TryGetProperty("target", out var targetEl) || targetEl.ValueKind != JsonValueKind.String ||
                    targetEl.GetString() is not ("file" or "folder"))
                { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
                var outcome = await _sync.RunBackground(() => Task.FromResult(_history.Open(entry, targetEl.GetString()!)));
                if (outcome.Accepted) RespondOk(source, id, new { accepted = true, openingResult = outcome.OpeningResult, verified = outcome.Verified });
                else RespondError(source, id, outcome.ErrorCode ?? ProtocolErrors.InternalError, outcome.Message);
                return;
        }
    }

    /// <summary>history.list / history.changed 的线格式：绝不包含 fullPath。</summary>
    private static object WireEntries(IReadOnlyList<HistoryEntry> entries) => new
    {
        entries = entries.Select(entry => new
        {
            id = entry.Id,
            name = entry.Name,
            directory = entry.Directory,
            change = entry.Change,
            time = entry.Time.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            sourceKey = entry.SourceKey,
            kind = entry.Kind,
            lastOpened = entry.LastOpened?.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        }).ToArray(),
    };

    private async Task HandleUpdateDownload(IHostClient source, string id, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != parameters.EnumerateObject().Count() ||
            parameters.EnumerateObject().Any(p => p.Name is not ("url" or "fileName" or "sha256Url")) ||
            !parameters.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(url.GetString()) ||
            !parameters.TryGetProperty("fileName", out var fileName) || fileName.ValueKind != JsonValueKind.String ||
            !UpdateService.PackageFileNamePattern.IsMatch(fileName.GetString() ?? "") ||
            parameters.TryGetProperty("sha256Url", out var sha256) && sha256.ValueKind != JsonValueKind.String)
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        try
        {
            var urlValue = url.GetString()!;
            var fileNameValue = fileName.GetString()!;
            var sha256Value = parameters.TryGetProperty("sha256Url", out var hash) ? hash.GetString() : null;
            RespondOk(source, id, await _sync.RunBackground(() => _updater.DownloadAsync(urlValue, fileNameValue, sha256Value)));
        }
        catch (ArgumentException ex) { RespondError(source, id, ProtocolErrors.InvalidRequest, ex.Message); }
        catch (Exception ex)
        {
            Log.Error($"update.download 失败：{ex.Message}");
            RespondError(source, id, ProtocolErrors.InternalError, ex.Message);
        }
    }

    private async Task HandleUpdateApply(IHostClient source, string id, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || parameters.EnumerateObject().Count() != 1 ||
            !parameters.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(path.GetString()))
        { RespondError(source, id, ProtocolErrors.InvalidRequest); return; }
        try
        {
            var applied = await _sync.RunBackground(() => _updater.ApplyAsync(path.GetString()!));
            RespondOk(source, id, applied);
            // 便携替换脚本已启动：必须先发出应答再退出当前实例，否则前端收不到结果。
            if (applied.Accepted && applied.Mode == UpdateService.PortableMode) _sync.Post(_updater.SignalExit);
        }
        catch (ArgumentException ex) { RespondError(source, id, ProtocolErrors.InvalidRequest, ex.Message); }
        catch (Exception ex)
        {
            Log.Error($"update.apply 失败：{ex.Message}");
            RespondError(source, id, ProtocolErrors.InternalError, ex.Message);
        }
    }

    /// <summary>保存成功后向除来源外的所有页面广播 app.stateChanged（来源页面已通过 response 收到结果）。</summary>
    private void BroadcastStateChanged(AppState state, IHostClient? except)
    {
        var payload = SerializeEvent("app.stateChanged", state);
        foreach (var client in Clients)
        {
            if (ReferenceEquals(client, except)) continue;
            client.PostJson(payload);
        }
    }

    /// <summary>原生侧修复配置（如重定位改绑）后向所有页面广播最新状态。</summary>
    public void BroadcastStateChanged(AppState state) => BroadcastStateChanged(state, except: null);

    /// <summary>最近编辑历史变化：广播给全部客户端（dock / search / settings）。</summary>
    public void BroadcastHistoryChanged(IReadOnlyList<HistoryEntry> entries)
    {
        var payload = SerializeEvent("history.changed", WireEntries(entries));
        foreach (var client in Clients) client.PostJson(payload);
    }

    public void BroadcastActionDrag(bool active,string? name=null){var payload=SerializeEvent("action.dragChanged",new{active,name});foreach(var client in Clients)client.PostJson(payload);}

    public void BroadcastActionChanged(ActionRun run)
    {
        var payload=SerializeEvent("action.changed",run);
        foreach(var client in Clients)client.PostJson(payload);
    }

    private async Task HandleAction(IHostClient source,string id,string method,JsonElement parameters)
    {
        if(Actions is null){RespondError(source,id,ProtocolErrors.Busy,"动作服务未就绪。");return;}
        if(parameters.ValueKind!=JsonValueKind.Object){RespondError(source,id,ProtocolErrors.InvalidRequest);return;}
        if(method=="action.getCapabilities")
        {
            if(parameters.EnumerateObject().Any() || ActionCapabilities is null){RespondError(source,id,ProtocolErrors.InvalidRequest);return;}
            RespondOk(source,id,await ActionCapabilities());return;
        }
        var property=method=="action.run"?"id":"runId";
        if(parameters.EnumerateObject().Count()!=1 || !parameters.TryGetProperty(property,out var value) || value.ValueKind!=JsonValueKind.String || !ActionGraphValidator.ValidId(value.GetString()))
        {RespondError(source,id,ProtocolErrors.InvalidRequest);return;}
        try
        {
            var run=method switch{"action.run"=>AdmitAction(source,id,value.GetString()!),"action.cancel"=>Actions.Cancel(value.GetString()!),_=>Actions.GetRun(value.GetString()!)};
            if(run is null)RespondError(source,id,ProtocolErrors.InvalidRequest,"运行记录不存在或已过期。");else RespondOk(source,id,run);
        }
        catch(InvalidOperationException ex){RespondError(source,id,ProtocolErrors.InvalidRequest,ex.Message);}
    }

    public void BroadcastVisibility(bool visible, long? visibilityId = null)
    {
        var stateRevision = _store.Current.Revision;
        var payload = SerializeEvent("window.visibility", visibilityId is { } id
            ? (object)new { visible, visibilityId = id, stateRevision }
            : new { visible, stateRevision });
        foreach (var client in Clients) client.PostJson(payload);
    }

    private static string SerializeEvent(string eventName, object data)
    {
        var payload = new { protocol = 1, type = "event", @event = eventName, data };
        return JsonSerializer.Serialize(payload, ContractsJson.Options);
    }

    private static void RespondOk(IHostClient source, string id, object? result)
    {
        var payload = new { protocol = 1, type = "response", id, ok = true, result };
        source.PostJson(JsonSerializer.Serialize(payload, ContractsJson.Options));
    }

    private static void RespondError(IHostClient source, string id, string code, string? message = null)
    {
        var payload = new
        {
            protocol = 1,
            type = "response",
            id,
            ok = false,
            error = new { code, message = message ?? ProtocolErrors.MessageFor(code) },
        };
        source.PostJson(JsonSerializer.Serialize(payload, ContractsJson.Options));
    }
}
