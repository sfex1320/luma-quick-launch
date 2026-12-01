using System.IO;
using System.Text.RegularExpressions;

namespace Luma.Host.Desktop;

public static class DesktopClassifier
{
    public static IReadOnlyList<string> Categories { get; } = Array.AsReadOnly(new[]
        { "design", "coding", "office", "communication", "browsers", "games", "media", "utilities", "apps", "folders", "documents", "other" });

    private static readonly HashSet<string> DesignAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "Photoshop", "Adobe Photoshop", "Illustrator", "Adobe Illustrator", "InDesign", "Adobe InDesign",
        "Figma", "CorelDRAW", "CorelDRW", "Blender", "3ds Max", "3dsmax", "Autodesk 3ds Max",
        "Maya", "Autodesk Maya", "AutoCAD", "acad", "Autodesk AutoCAD", "MOMO 智能画布", "MOMO智能画布",
        "MOMO-Canvas", "MiniMax Design", "Affinity Designer", "Affinity Photo", "Affinity Publisher",
        "AffinityDesigner", "AffinityPhoto", "AffinityPublisher", "CorelDRAW Graphics Suite", "Corel PHOTO-PAINT", "Corel CAPTURE",
        "FontManager", "Corel Font Manager", "Eagle", "Billfish", "D5Launcher", "D5 Render", "D5 Launcher", "Chaos Vantage", "vantage",
        "CoronaImage", "Corona Image Editor", "PixPlant", "PixPlant5", "PixPlant5汉化版", "奇点模型库", "RDFactory", "渲梦工厂",
        "绘世启动器", "A绘世启动器", "ComfyUI", "Hermes Studio", "SketchUp", "Rhino", "Rhino3D", "Cinema 4D", "Cinema4D", "CINEMA 4D"
    };
    private static readonly HashSet<string> CodingAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "Visual Studio", "Microsoft Visual Studio", "devenv", "Visual Studio Code", "VS Code", "Code",
        "Cursor", "Zed", "IntelliJ IDEA", "idea", "idea64", "PyCharm", "pycharm64", "WebStorm", "webstorm64",
        "PhpStorm", "phpstorm64", "Rider", "rider64", "CLion", "clion64", "GoLand", "goland64",
        "DataGrip", "datagrip64", "RubyMine", "rubymine64", "RustRover", "rustrover64",
        "Android Studio", "studio", "studio64", "Git", "Git Bash", "git-bash", "Git GUI", "git-gui",
        "GitHub Desktop", "GitHubDesktop", "Sourcetree", "GitKraken", "Docker Desktop", "Docker",
        "OpenCode", "Codex", "Kimi Code", "ZCode", "CodeStatus-Monitor", "Trae", "HBuilderX", "DevEco Studio", "Postman",
        "Notepad++", "notepad++", "Navicat", "DBeaver", "Sublime Text", "sublime_text"
    };

    private static readonly Dictionary<string, HashSet<string>> AdditionalAliases = new(StringComparer.Ordinal)
    {
        ["office"] = Aliases("WINWORD|Microsoft Word|EXCEL|Microsoft Excel|POWERPNT|Microsoft PowerPoint|OUTLOOK|Microsoft Outlook|ONENOTE|Microsoft OneNote|wps|wpp|et|WPS Office|WPS文字|WPS表格|WPS演示|Acrobat|Adobe Acrobat|AcroRd32|Adobe Acrobat Reader|FoxitPDFReader|Foxit Reader|福昕阅读器|SumatraPDF|Notion|Obsidian|Typora|有道云笔记|YoudaoNote|Evernote|印象笔记|LibreOffice|soffice|DesktopEditors|ONLYOFFICE|ONLYOFFICE Desktop Editors|Kimi|豆包|Doubao|WorkBuddy|SpokenType|ChatGPT|Claude"),
        ["communication"] = Aliases("WeChat|Weixin|微信|QQ|TIM|腾讯QQ|DingTalk|DingtalkLauncher|钉钉|Feishu|飞书|Lark|WeCom|WXWork|企业微信|Teams|ms-teams|Microsoft Teams|Slack|Discord|Telegram|Skype|Zoom|腾讯会议|wemeetapp|WhatsApp|LocalSend|localsend_app"),
        ["browsers"] = Aliases("chrome|chrome_proxy|Google Chrome|msedge|Microsoft Edge|firefox|Mozilla Firefox|brave|Brave Browser|opera|Opera Browser|vivaldi|Vivaldi Browser|Arc|Arc Browser|360chrome|360se|360安全浏览器|360极速浏览器|QQBrowser|QQ浏览器|SogouExplorer|搜狗高速浏览器"),
        ["games"] = Aliases("steam|Steam Client Bootstrapper|EpicGamesLauncher|Epic Games Launcher|Battle.net|Battle.net Launcher|RiotClientServices|Riot Client|WeGame|腾讯游戏平台|EA|EADesktop|EA app|UbisoftConnect|Ubisoft Connect|upc|GOG Galaxy|GalaxyClient|MinecraftLauncher|Minecraft Launcher|Wuthering Waves|鸣潮|Genshin Impact|原神|MuMuNxMain|MuMu模拟器"),
        ["media"] = Aliases("vlc|VLC media player|wmplayer|Windows Media Player|PotPlayerMini|PotPlayerMini64|PotPlayer|mpv|Spotify|QQMusic|QQ音乐|cloudmusic|网易云音乐|Kugou|酷狗音乐|KuwoMusic|酷我音乐|foobar2000|MusicBee|bilibili|哔哩哔哩|iQIYI|爱奇艺|QQLive|腾讯视频|Youku|优酷|obs64|OBS Studio|obs32|剪映|JianyingPro|CapCut|Premiere Pro|Adobe Premiere Pro|Adobe Premiere|After Effects|Adobe After Effects|AfterFX|Audition|Adobe Audition|DaVinci Resolve|Resolve|HandBrake|ffmpeg"),
        ["utilities"] = Aliases("7zFM|7-Zip File Manager|WinRAR|Bandizip|bandizip|Everything|Everything Search Engine|PowerToys|Microsoft PowerToys|PowerToys.Settings|Snipaste|ShareX|TeamViewer|AnyDesk|ToDesk|向日葵|SunloginClient|百度网盘|BaiduNetdisk|夸克网盘|QuarkCloudDrive|迅雷|Thunder|ThunderStart|IDMan|Internet Download Manager|Rufus|DiskGenius|CrystalDiskInfo|HWiNFO64|CPU-Z|cpuz|GPU-Z|gpu-z|WindowsTerminal|Windows Terminal|wt|explorer|File Explorer|Luma|IObitUnlocker|IObit Unlocker|geek|Geek Uninstaller|RevoUnin|Revo Uninstaller|PCManager|华为电脑管家|lghub_system_tray|Logitech G HUB|snowshot|Snow Shot|vmware|VMware Workstation|VMware Workstation Pro|DSAssistant|Synology Assistant|GuoheView|果核看图|memreduct|Mem Reduct|RaiDrive|Display Driver Uninstaller|clash-verge|Clash Verge|HipsMain|火绒安全软件|NVIDIA App")
    };

    private static HashSet<string> Aliases(string names) => new(names.Split('|'), StringComparer.OrdinalIgnoreCase);

    public static DesktopClassification Describe(DesktopItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.System) return Fallback("system", "系统图标", "system", "system");
        var kind = item.Kind;
        if (kind == "shortcut")
        {
            if (item.Link is not null) return DescribeLink(item.Link);
            if (item.Target is null)
            {
                var hint = item.Executable is null ? DesktopSoftwareCatalog.Current.FindName(item.Name) : null;
                return hint is null ? Fallback("unknown", "其他项目", "other", "unresolved") : DesktopSoftwareCatalog.Current.Describe(hint, "name-hint");
            }
            if (!ReliableTarget(item.Target)) return Fallback("unknown", "其他项目", "other", "unsafe-target");
            kind = item.TargetKind;
        }
        if (kind == "web") return item.Link is {} link ? DescribeLink(link) : Fallback("web-links", "网页入口", "other", "unknown-link");
        if (kind == "folder") return Fallback("folders", "文件夹", "folders", "item-kind");
        if (kind is "document" or "file") return DescribeFile(item);
        if (kind != "app") return Fallback("unknown", "其他项目", "other", "unknown-kind");
        if (item.Target is not null && !ReliableTarget(item.Target)) return Fallback("unknown-apps", "其他软件", "apps", "unsafe-target");

        var catalog = DesktopSoftwareCatalog.Current;
        var basename = ReliableTarget(item.Target) ? Path.GetFileName(item.Target) : null;
        var matches = new List<DesktopCatalogProduct>();
        var fileProduct = catalog.FindExecutable(basename);
        if (fileProduct is not null) matches.Add(fileProduct);
        if (item.Executable is {} metadata)
        {
            if (catalog.FindExecutable(metadata.OriginalFilename) is {} original) matches.Add(original);
            if (catalog.FindMetadata(metadata.ProductName) is {} product) matches.Add(product);
            if (catalog.FindMetadata(metadata.FileDescription) is {} description) matches.Add(description);
        }
        var unique = matches.DistinctBy(p => p.Id, StringComparer.Ordinal).ToArray();
        if (unique.Length > 1) return Fallback("unknown-apps", "其他软件", "apps", "conflicting-identity");
        if (unique.Length == 1) return catalog.Describe(unique[0], matches.Any(p => p == fileProduct) ? "executable" : "version-resource");

        // Display names cannot override a resolved ordinary executable, even if its identity is unknown.
        if (basename is null && item.Executable is null || basename is not null && (GenericInstaller(basename) || GenericInstallerResource(item.Executable)))
        {
            if (catalog.FindName(item.Name) is {} hint) return catalog.Describe(hint, "name-hint");
        }
        var legacy = LegacyClassify(item);
        return Fallback(legacy == "apps" ? "unknown-apps" : "legacy-" + legacy,
            legacy switch { "design" => "创作工具", "coding" => "开发工具", "office" => "办公工具", "communication" => "通讯工具", "browsers" => "浏览器", "games" => "游戏娱乐", "media" => "影音工具", "utilities" => "系统工具", _ => "其他软件" }, legacy, "legacy-identity");
    }

    private static DesktopClassification DescribeLink(DesktopLinkMetadata link)
    {
        if (link.Scheme is null || link.Host is null || link.Path is null || link.Scheme.Length > 32 || link.Host.Length > 253 || link.Path.Length > 2048 ||
            link.Scheme.Any(char.IsControl) || link.Host.Any(char.IsControl) || link.Path.Any(char.IsControl))
            return Fallback("web-links", "网页入口", "other", "invalid-link");
        var catalog = DesktopSoftwareCatalog.Current;
        if (link.Scheme.Equals("steam", StringComparison.OrdinalIgnoreCase) && link.Host.Equals("rungameid", StringComparison.OrdinalIgnoreCase) &&
            link.Path.Trim('/').Length is >= 1 and <= 20 && link.Path.Trim('/').All(char.IsAsciiDigit))
            return Fallback("game-play", "游戏娱乐", "games", "steam-protocol");
        if ((link.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || link.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) &&
            catalog.FindDomain(link.Host) is {} product) return catalog.Describe(product, "web-domain");
        return Fallback("web-links", "网页入口", "other", "unknown-link");
    }

    private static DesktopClassification DescribeFile(DesktopItem item)
    {
        var extension = Path.GetExtension(item.Target ?? item.Name).ToLowerInvariant();
        var type = extension switch
        {
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".tiff" or ".ico" or ".heic" => ("images", "图片"),
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".webm" or ".m4v" => ("videos", "视频"),
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" or ".wma" => ("audio-files", "音频"),
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" => ("archives", "压缩文件"),
            ".ps1" or ".bat" or ".cmd" or ".py" or ".js" or ".ts" or ".sh" or ".vbs" or ".lua" => ("scripts", "脚本与源码"),
            _ => ("documents", "文档")
        };
        return Fallback(type.Item1, type.Item2, "documents", "file-extension");
    }

    private static DesktopClassification Fallback(string id, string name, string legacy, string source) => new(null, id, name, null, source, legacy);
    private static bool GenericInstaller(string basename) => basename.Equals("setup.exe", StringComparison.OrdinalIgnoreCase) || basename.Equals("install.exe", StringComparison.OrdinalIgnoreCase) ||
        basename.Equals("installer.exe", StringComparison.OrdinalIgnoreCase) || basename.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || basename.Equals("InstallShield.exe", StringComparison.OrdinalIgnoreCase);
    // InstallShield advertised-shortcut icon resources have generated NewShortcut*.exe names.
    // Their exact bounded version identity identifies the generic carrier, never the launched product.
    private static bool GenericInstallerResource(DesktopExecutableMetadata? value) => value is not null &&
        string.Equals(value.OriginalFilename, "_IsIcoRes.exe", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(value.ProductName, "InstallShield", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(value.FileDescription, "InstallShield", StringComparison.OrdinalIgnoreCase);

    public static string Classify(DesktopItem item, IReadOnlyDictionary<string, string>? overrides = null)
    {
        // Preserve legacy unresolved-shortcut behavior and manual override priority.
        var category = LegacyClassify(item, overrides);
        if (item.System || overrides?.ContainsKey(item.Id) == true || item.Kind == "shortcut" && !ReliableTarget(item.Target)) return category;
        var described = Describe(item);
        if (described.RecognitionSource == "conflicting-identity") return "apps";
        if (described.RecognitionSource == "steam-protocol") return "games";
        if (category is not "apps" and not "other") return category;
        return described.SoftwareId is not null ? described.LegacyCategory : category;
    }

    private static string LegacyClassify(DesktopItem item, IReadOnlyDictionary<string, string>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.System) return "system";
        if (overrides?.TryGetValue(item.Id, out var category) == true)
        {
            if (!Categories.Contains(category, StringComparer.Ordinal))
                throw new ArgumentException("桌面分类无效。", nameof(overrides));
            return category;
        }

        var kind = item.Kind;
        if (kind == "shortcut")
        {
            if (!ReliableTarget(item.Target)) return "other";
            kind = item.TargetKind;
        }
        if (kind == "folder") return "folders";
        if (kind == "document") return "documents";
        if (kind != "app") return "other";

        // A resolved file target wins over a possibly renamed display label. No filename substring matching.
        var identities = new List<string?>();
        if (ReliableTarget(item.Target)) identities.Add(Path.GetFileName(item.Target));
        // Only app-kind items reach this point; document/folder labels and unresolved links cannot use these fields.
        if (item.Executable is {} metadata)
        {
            identities.Add(metadata.OriginalFilename);
            identities.Add(NormalizeProduct(metadata.ProductName));
            identities.Add(NormalizeProduct(metadata.FileDescription));
        }
        // Compatibility for adapters supplying app identity directly without a file target.
        if (item.Target is null && item.Kind == "app" && item.Executable is null) identities.Add(item.Name);
        var matches = identities.Select(Recognize).Where(c => c is not null).Distinct(StringComparer.Ordinal).ToArray();
        return matches.Length == 1 ? matches[0]! : "apps";
    }

    private static string? Recognize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(char.IsControl)) return null;
        var alias = value.Trim();
        if (alias.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || alias.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) alias = alias[..^4];
        if (DesignAliases.Contains(alias)) return "design";
        if (CodingAliases.Contains(alias)) return "coding";
        return AdditionalAliases.FirstOrDefault(p => p.Value.Contains(alias)).Key;
    }

    // Only bounded product/description fields may lose a conventional version suffix;
    // executable basenames and arbitrary descriptive suffixes remain exact aliases.
    private static string? NormalizeProduct(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(char.IsControl)) return null;
        var product = value.Trim();
        if (Recognize(product) is not null) return product;
        var version = Regex.Match(product, @"^(.*?)(?: (?:CC|Professional|Community|Enterprise|Pro))? [vV]?\d+(?:\.\d+){0,4}(?: \(64[- ]bit\)| x64| 64 bit)?$",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return version.Success ? version.Groups[1].Value : product;
    }

    private static bool ReliableTarget(string? target) =>
        !string.IsNullOrWhiteSpace(target) && target.Length <= 32768 &&
        !target.Any(c => c < ' ' || c is '"' or '*' or '?' or '|' or '<' or '>') &&
        !target.StartsWith(@"\\.\", StringComparison.Ordinal) &&
        !target.StartsWith(@"\\?\", StringComparison.Ordinal) &&
        Path.IsPathFullyQualified(target) && !target.Contains("://", StringComparison.Ordinal);
}
