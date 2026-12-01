using System.Text.Json;
using System.Text.Json.Serialization;

namespace Luma.Host.Bridge;

/// <summary>AppState / Project / LaunchItem / Preferences DTO。字段名与 docs/contracts/state.schema.json 对齐（camelCase），校验规则同 schema 外加 ID 唯一性。</summary>
public sealed class AppState
{
    [JsonPropertyName("actions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<ActionDefinition>? Actions { get; set; }
    [JsonRequired, JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonRequired, JsonPropertyName("revision")]
    public long Revision { get; set; }

    [JsonRequired, JsonPropertyName("projects")]
    public List<Project> Projects { get; set; } = new();

    [JsonRequired, JsonPropertyName("preferences")]
    public Preferences Preferences { get; set; } = new();
}

public sealed class Project
{
    [JsonPropertyName("workflowId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? WorkflowId { get; set; }
    [JsonRequired, JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonRequired, JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonRequired, JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonRequired, JsonPropertyName("color")] public string Color { get; set; } = "";
    [JsonRequired, JsonPropertyName("pinned")] public bool Pinned { get; set; }
    [JsonPropertyName("favorite"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Favorite { get; set; }
    [JsonRequired, JsonPropertyName("items")] public List<LaunchItem> Items { get; set; } = new();
}

public sealed class LaunchItem
{
    [JsonPropertyName("note"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; set; }
    [JsonPropertyName("websiteIcon"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? WebsiteIcon { get; set; }
    [JsonRequired, JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonRequired, JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonRequired, JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonRequired, JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("launch"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LaunchConfiguration? Launch { get; set; }
}

public sealed record LaunchConfiguration
{
    [JsonRequired, JsonPropertyName("command")] public string Command { get; init; } = "";
    [JsonRequired, JsonPropertyName("workingDirectory")] public string WorkingDirectory { get; init; } = "";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HistorySource
{
    [JsonRequired, JsonPropertyName("projectId")] public string ProjectId { get; init; } = "";
    [JsonRequired, JsonPropertyName("itemId")] public string ItemId { get; init; } = "";
}

public sealed class Preferences
{
    [JsonPropertyName("historyEnabled"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? HistoryEnabled { get; set; }
    [JsonPropertyName("folderOpenContainer"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FolderOpenContainer { get; set; }
    [JsonPropertyName("folderRepeat"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FolderRepeat { get; set; }
    [JsonPropertyName("appRepeat"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AppRepeat { get; set; }
    [JsonPropertyName("tabFallback"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TabFallback { get; set; }
    [JsonPropertyName("edgeActivationMode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? EdgeActivationMode { get; set; }
    [JsonPropertyName("hoverDelayMs"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? HoverDelayMs { get; set; }
    [JsonPropertyName("keepOpenAfterLaunch"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? KeepOpenAfterLaunch { get; set; }
    [JsonPropertyName("activationPlacement"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ActivationPlacement { get; set; }
    [JsonPropertyName("taskbarEntryName"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TaskbarEntryName { get; set; }
    [JsonPropertyName("taskbarEntryIcon"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TaskbarEntryIcon { get; set; }
    [JsonPropertyName("taskbarEntryCustomIcon"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? TaskbarEntryCustomIcon { get; set; }
    [JsonPropertyName("edgeCollapseMode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? EdgeCollapseMode { get; set; }
    [JsonPropertyName("collapseOnOutsideClick"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? CollapseOnOutsideClick { get; set; }
    [JsonPropertyName("collapseDelayMs"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CollapseDelayMs { get; set; }
    [JsonPropertyName("hoverReopensClosing"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? HoverReopensClosing { get; set; }
    [JsonPropertyName("hideActivationLineWhenIdle"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? HideActivationLineWhenIdle { get; set; }
    [JsonPropertyName("showSuccessNotices"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? ShowSuccessNotices { get; set; }
    [JsonPropertyName("shortcuts"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<ShortcutBinding>? Shortcuts { get; set; }
    [JsonPropertyName("motionSpeed"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MotionSpeed { get; set; }
    [JsonPropertyName("recentLimit"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? RecentLimit { get; set; }
    [JsonPropertyName("menuView"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MenuView { get; set; }
    [JsonPropertyName("historySources"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<HistorySource>? HistorySources { get; set; }
    [JsonRequired, JsonPropertyName("width")] public double Width { get; set; } = 640;
    [JsonRequired, JsonPropertyName("height")] public double Height { get; set; } = 88;
    [JsonRequired, JsonPropertyName("iconSize")] public double IconSize { get; set; } = 40;
    [JsonRequired, JsonPropertyName("radius")] public double Radius { get; set; } = 22;
    [JsonRequired, JsonPropertyName("material")] public string Material { get; set; } = "frost";
    [JsonRequired, JsonPropertyName("theme")] public string Theme { get; set; } = "light";
    [JsonRequired, JsonPropertyName("reducedMotion")] public bool ReducedMotion { get; set; }
    [JsonRequired, JsonPropertyName("autoHide")] public bool AutoHide { get; set; } = true;
}

public static class ContractsJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        IncludeFields = false,
        Converters = { new ActionJsonConverter() },
    };
}

public static class StateValidator
{
    public static readonly HashSet<string> Colors = new(StringComparer.Ordinal) { "mint", "blue", "violet", "peach", "gold" };
    public static readonly HashSet<string> Materials = new(StringComparer.Ordinal) { "frost", "soft", "solid" };
    public static readonly HashSet<string> Themes = new(StringComparer.Ordinal) { "light", "dark" };
    public static readonly HashSet<string> Kinds = new(StringComparer.Ordinal) { "folder", "file", "app", "url" };
    public static readonly HashSet<string> MenuViews = new(StringComparer.Ordinal) { "grid", "compact", "list" };

    /// <summary>新安装的初始空状态，与 docs/contracts/empty-state.json 逐字节一致（由测试保证）。</summary>
    public static AppState EmptyState() => new()
    {
        SchemaVersion = 1,
        Revision = 0,
        Projects = new List<Project>(),
        Preferences = new Preferences(),
    };

    /// <summary>校验状态合法性，返回中文错误列表；空列表表示合法。包含 schema 范围与 ID 唯一性（schema 表达不了的部分）。</summary>
    public static List<string> Validate(AppState state)
    {
        var errors = new List<string>();
        if (state is null) { errors.Add("状态不能为空。"); return errors; }
        if (state.SchemaVersion != 1) errors.Add("schemaVersion 必须为 1。");
        if (state.Revision < 0) errors.Add("revision 不能为负数。");
        if (state.Projects is null) { errors.Add("projects 不能为空列表字段。"); return errors; }
        if (state.Projects.Count > 100) errors.Add("项目数量最多 100 个。");

        var projectIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in state.Projects)
        {
            if (project is null) { errors.Add("项目不能为空对象。"); continue; }
            var label = string.IsNullOrEmpty(project.Id) ? "(无 id)" : project.Id;
            if (string.IsNullOrEmpty(project.Id)) errors.Add($"项目 {label}: id 不能为空。");
            else if (!projectIds.Add(project.Id)) errors.Add($"项目 {label}: id 重复。");
            if (string.IsNullOrEmpty(project.Name) || project.Name.Length > 60) errors.Add($"项目 {label}: 名称长度需在 1–60 字之间。");
            if (project.Description is null || project.Description.Length > 160) errors.Add($"项目 {label}: 描述必须是字符串且最长 160 字。");
            if (!Colors.Contains(project.Color)) errors.Add($"项目 {label}: 颜色枚举非法。");
            if (project.Items is null || project.Items.Count == 0) errors.Add($"项目 {label}: 至少需要 1 个入口。");
            else if (project.Items.Count > 200) errors.Add($"项目 {label}: 入口数量最多 200。");
            else
            {
                var itemIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in project.Items)
                {
                    if (item is null) { errors.Add($"项目 {label}: 入口不能为空对象。"); continue; }
                    var itemLabel = string.IsNullOrEmpty(item.Id) ? "(无 id)" : item.Id;
                    if (string.IsNullOrEmpty(item.Id)) errors.Add($"项目 {label} 入口 {itemLabel}: id 不能为空。");
                    else if (!itemIds.Add(item.Id)) errors.Add($"项目 {label} 入口 {itemLabel}: id 重复。");
                    if (string.IsNullOrEmpty(item.Name) || item.Name.Length > 120) errors.Add($"项目 {label} 入口 {itemLabel}: 名称长度需在 1–120 字之间。");
                    if (string.IsNullOrEmpty(item.Path) || item.Path.Length > 4096) errors.Add($"项目 {label} 入口 {itemLabel}: 路径长度需在 1–4096 字之间。");
                    if (!Kinds.Contains(item.Kind)) errors.Add($"项目 {label} 入口 {itemLabel}: kind 枚举非法。");
                    if (item.Kind == "url" && !Services.WebsiteService.IsUrl(item.Path)) errors.Add("网址只支持有效的 HTTP(S) 地址。");
                    if (item.Note?.Length > 240) errors.Add("入口备注最多 240 字。");
                    if (item.WebsiteIcon is { } icon && (item.Kind != "url" || !Services.WebsiteService.IsIconDataUrl(icon))) errors.Add("网站图标必须为已验证的小尺寸 PNG。");
                    if (item.Launch is { } launch)
                    {
                        if (item.Kind != "folder") errors.Add($"项目 {label} 入口 {itemLabel}: 只有文件夹可以保存启动命令。");
                        if (string.IsNullOrWhiteSpace(launch.Command) || launch.Command.Length > 1000 || launch.Command.IndexOfAny(['\r', '\n', '\0']) >= 0)
                            errors.Add($"项目 {label} 入口 {itemLabel}: 启动命令必须为单行非空文本，最长 1000 字。");
                        if (string.IsNullOrWhiteSpace(launch.WorkingDirectory) || launch.WorkingDirectory.Length > 4096 ||
                            launch.WorkingDirectory.IndexOfAny(['\r', '\n', '\0']) >= 0 || !System.IO.Path.IsPathFullyQualified(launch.WorkingDirectory))
                            errors.Add($"项目 {label} 入口 {itemLabel}: 工作目录必须为绝对路径，最长 4096 字。");
                    }
                }
            }
        }

        var actionIds = new HashSet<string>(StringComparer.Ordinal);
        if (state.Actions?.Count > 50) errors.Add("动作最多 50 条。");
        foreach (var action in state.Actions ?? [])
        {
            if (action is null) { errors.Add("动作不能为空。"); continue; }
            if (!Services.ActionGraphValidator.ValidId(action.Id) || !actionIds.Add(action.Id)) errors.Add("动作编号无效或重复。");
            // Preserve dangling saved references after normal project/item deletion for later repair.
            // Run admission, unlike persistence, validates against the current targets.
            errors.AddRange(Services.ActionGraphValidator.Validate(action));
        }
        foreach (var project in state.Projects.Where(p => p is not null))
            if (project.WorkflowId is not null && !actionIds.Contains(project.WorkflowId)) errors.Add("项目绑定的动作不存在。");
        var prefs = state.Preferences;
        if (prefs is null) errors.Add("preferences 不能为空。");
        else
        {
            if (prefs.Width < 320 || prefs.Width > 1120) errors.Add("外观宽度需在 320–1120 之间。");
            if (prefs.Height < 64 || prefs.Height > 160) errors.Add("外观高度需在 64–160 之间。");
            if (prefs.IconSize < 24 || prefs.IconSize > 64) errors.Add("图标大小需在 24–64 之间。");
            if (prefs.Radius < 12 || prefs.Radius > 32) errors.Add("圆角需在 12–32 之间。");
            if (!Materials.Contains(prefs.Material)) errors.Add("材质枚举非法。");
            if (!Themes.Contains(prefs.Theme)) errors.Add("主题枚举非法。");
            if (prefs.RecentLimit is < 6 or > 10) errors.Add("最近项目数量为 6–10 条。");
            if (prefs.MenuView is not null && !MenuViews.Contains(prefs.MenuView)) errors.Add("菜单视图枚举非法。");
            if (prefs.FolderOpenContainer is not null and not ("window" or "tab")) errors.Add("文件夹打开容器无效。");
            if (prefs.FolderRepeat is not null and not ("reuse" or "new")) errors.Add("目录重复打开策略无效。");
            if (prefs.AppRepeat is not null and not ("reuse" or "new")) errors.Add("软件重复打开策略无效。");
            if (prefs.TabFallback is not null and not ("error" or "window")) errors.Add("标签失败策略无效。");
            if (prefs.EdgeActivationMode is not null and not ("hover" or "click" or "shortcut")) errors.Add("顶边唤出方式无效。");
            if (prefs.HoverDelayMs is not null and not (180 or 350 or 500)) errors.Add("悬停延迟必须为 180、350 或 500 毫秒。");
            if (prefs.ActivationPlacement is not null and not ("top" or "taskbar-left" or "taskbar-right" or "taskbar-both")) errors.Add("入口位置无效。");
            if (prefs.TaskbarEntryName is { } entryName && !Services.LegacyEntryPreferences.ValidName(entryName)) errors.Add("任务栏入口名称需为 1–20 字的非空白文本，不能含控制字符。");
            if (prefs.TaskbarEntryIcon is not null and not ("none" or "logo" or "simple" or "custom")) errors.Add("任务栏入口图标模式无效。");
            if (prefs.TaskbarEntryCustomIcon is { } entryIcon && Services.LegacyEntryPreferences.DecodeIcon(entryIcon) is null) errors.Add("任务栏入口图标需为不超过 32768 字符、128×128 像素的 PNG data URI。");
            if (prefs.EdgeCollapseMode is not null and not ("leave" or "click")) errors.Add("收起方式无效。");
            if (prefs.CollapseDelayMs is < 150 or > 10000) errors.Add("离开收起延时必须为150–10000毫秒。");
            errors.AddRange(ValidateHistorySources(state, prefs.HistorySources));
            errors.AddRange(ShortcutRules.Validate(prefs.Shortcuts));
            foreach (var shortcut in prefs.Shortcuts ?? [])
                if (shortcut?.Action == "workflow" && !actionIds.Contains(shortcut.WorkflowId ?? "")) errors.Add("快捷键绑定的动作不存在。");
        }
        return errors;
    }

    /// <summary>最近历史监看来源：≤8、id 1–200 非空白、组合不重复，且必须指向已保存的文件夹入口。</summary>
    private static IEnumerable<string> ValidateHistorySources(AppState state, IReadOnlyList<HistorySource>? sources)
    {
        if (sources is null) yield break;
        if (sources.Count > 8) { yield return "最近历史监看最多 8 个文件夹。"; yield break; }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (source is null) { yield return "最近历史监看来源不能为空。"; continue; }
            if (string.IsNullOrWhiteSpace(source.ProjectId) || source.ProjectId.Length > 200 ||
                string.IsNullOrWhiteSpace(source.ItemId) || source.ItemId.Length > 200)
            { yield return "最近历史监看的项目或入口编号无效。"; continue; }
            if (!seen.Add(source.ProjectId + "/" + source.ItemId)) { yield return "该文件夹已在最近历史监看中。"; continue; }
            var target = state.Projects.FirstOrDefault(p => p.Id == source.ProjectId)?.Items.FirstOrDefault(i => i.Id == source.ItemId);
            if (target is null || target.Kind != "folder") yield return "最近历史监看只能绑定已保存的文件夹入口。";
        }
    }
}
