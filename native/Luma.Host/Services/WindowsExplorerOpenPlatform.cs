using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Luma.Host.Services;

/// <summary>Bounded STA-only Explorer operations using published Shell COM and UI Automation patterns.</summary>
internal sealed class WindowsExplorerOpenPlatform(IWindowReusePlatform windows) : IExplorerOpenPlatform
{
    private sealed record ShellRow(nint Window, string Path, nint View);
    internal static nint ResolveNewTabHost(IReadOnlySet<nint> oldHosts, IEnumerable<(nint Host,bool Active)> candidates, bool newTabSelected)
    {
        if (!newTabSelected || oldHosts.Count == 0) return 0;
        var hosts = candidates.Where(row => row.Host != 0).GroupBy(row => row.Host).ToArray();
        if(oldHosts.Any(old=>!hosts.Any(host=>host.Key==old)))return 0;
        var added = hosts.Where(host => !oldHosts.Contains(host.Key)).Take(2).ToArray();
        var active = hosts.Where(host => host.Any(row => row.Active)).Take(2).ToArray();
        return added.Length == 1 && active.Length == 1 && active[0].Key == added[0].Key && added[0].All(row => row.Active) ? added[0].Key : 0;
    }
    private sealed record BrowserRow(object Browser,nint Host);
    private sealed class IncompleteHostSnapshotException(string message,Exception? inner=null) : InvalidOperationException(message,inner);
    private uint? _inspectionInput;
    private nint _inspectionForeground;
    private ExplorerInputContinuity? _inspectionContinuity;
    public IReadOnlyList<ExplorerLocation> Inspect()
    {
        var timer=Stopwatch.StartNew();
        _inspectionInput = InputTick(); _inspectionForeground = GetForegroundWindow();
        _inspectionContinuity=new(_inspectionInput,Pointer());
        var locations=ReadShell(includeViews:false).Select(row => new ExplorerLocation(row.Window, row.Path)).ToArray();
        Log.Info($"Explorer inspect elapsedMs={timer.ElapsedMilliseconds} rows={locations.Length}");
        return locations;
    }
    public nint PreferredWindow(IReadOnlyList<ExplorerLocation> locations, nint recent)
    {
        var foreground = GetForegroundWindow();
        var selected = ChoosePreferredWindow(locations, recent, foreground, IsWindow, ReadZOrder());
        Log.Info($"Explorer host selection hosts={locations.Select(row => row.Window).Distinct().Count()} foreground=0x{foreground:X} recent=0x{recent:X} selected=0x{selected:X}");
        return selected;
    }
    internal static nint ChoosePreferredWindow(IReadOnlyList<ExplorerLocation> locations, nint recent, nint foreground, Func<nint, bool> valid, IEnumerable<nint>? zOrder = null)
    {
        if (foreground != 0 && locations.Any(row => row.Window == foreground) && valid(foreground)) return foreground;
        if (recent != 0 && locations.Any(row => row.Window == recent) && valid(recent)) return recent;
        var candidates = locations.Select(row => row.Window).Where(window => window != 0 && valid(window)).ToHashSet();
        if (candidates.Count == 1) return candidates.Single();
        // Clicking Luma moves focus away from Explorer. Use the frontmost existing
        // Shell-identified host, rather than treating several hosts as no host.
        // The activation/input guard and exact new-tab identity checks still apply.
        return zOrder?.Take(512).FirstOrDefault(window => candidates.Contains(window) && valid(window)) ?? 0;
    }

    private static IEnumerable<nint> ReadZOrder()
    {
        var visited = new HashSet<nint>();
        for (var window = GetTopWindow(0); window != 0 && visited.Count < 512 && visited.Add(window); window = GetWindow(window, 2))
        {
            if (IsWindow(window) && IsWindowVisible(window) &&
                DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) == 0 && cloaked == 0)
                yield return window;
        }
    }

    private static List<ShellRow> ReadShell(bool includeViews=true)
    {
        object? shell = null, collection = null;
        var rows = new List<ShellRow>(); var timer = Stopwatch.StartNew();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            collection = ((dynamic)shell!).Windows();
            var count = (int)((dynamic)collection).Count;
            if (count > 256) throw new TimeoutException("Shell 窗口数量超过安全上限。");
            for (var i = 0; i < count; i++)
            {
                if (timer.ElapsedMilliseconds > 1500) throw new TimeoutException("Shell 窗口读取超时。");
                object? browser = null, document = null;
                try
                {
                    browser = ((dynamic)collection).Item(i);
                    if (browser is null) continue;
                    var hwnd = new nint((long)((dynamic)browser).HWND);
                    if (!IsWindow(hwnd) || !Path.GetFileName((string)((dynamic)browser).FullName).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string url = (string)((dynamic)browser).LocationURL;
                    var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile ? WindowsWindowReusePlatform.Normalize(uri.LocalPath) : "";
                    nint view = 0;
                    if(includeViews)document = ((dynamic)browser).Document;
                    // IOleWindow is a documented COM identity boundary; do not assume that a
                    // particular Explorer version exposes it. Failure means unverified.
                    if(includeViews)view = ViewHandle(browser, document);
                    rows.Add(new(hwnd, path, view));
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                finally { Release(document); Release(browser); }
            }
            return rows;
        }
        finally { Release(collection); Release(shell); }
    }

    private static bool ExactActive(nint window, string path)
    {
        var rows = ReadShell().Where(row => row.Window == window).ToArray();
        if (rows.Length == 0) return false;
        // Some versions expose only one automation browser per host. A host with UIA tabs
        // still needs visible-view evidence, so it cannot falsely confirm an inactive row.
        var visible = rows.Where(row => row.View != 0 && IsActiveView(window, row.View)).ToArray();
        if (visible.Length > 0) return visible.All(row => string.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase));
        var tabs = Tabs(window);
        return tabs.Length <= 1 && rows.All(row => string.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase));
    }
    private static bool IsActiveView(nint window, nint view)
    {
        // In Win11 the inactive tab's view can still have WS_VISIBLE and overlap
        // the selected view. Resolve the top child at the view's content centre;
        // this is a read-only hit test, independent of focus and the pointer.
        if (!IsWindowVisible(view) || !IsChild(window, view) || !GetWindowRect(view, out var bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return false;
        var point = new NativePoint { X = bounds.Left + (bounds.Right - bounds.Left) / 2, Y = bounds.Top + (bounds.Bottom - bounds.Top) / 2 };
        if (!ScreenToClient(window, ref point)) return false;
        var child = ChildWindowFromPointEx(window, point, 7); // skip invisible, disabled and transparent children
        return child != 0 && child != window && (child == view || IsChild(child, view));
    }
    private static AutomationElement[] Tabs(nint window)
    {
        var strip = TabStrip(window);
        return strip is null ? [] : FolderTabs(strip);
    }
    private static AutomationElement[] FolderTabs(AutomationElement strip)
    {
        var list=FolderList(strip);
        return list is null ? [] : ReadFolderTabs(list);
    }
    private static AutomationElement? FolderList(AutomationElement strip)
    {
        // The container identity is stable for this operation. Tab identities
        // and selection are refreshed together by each direct-child query.
        var cache=new CacheRequest();
        cache.TreeScope=TreeScope.Element;
        cache.Add(AutomationElement.AutomationIdProperty);
        using var scope=cache.Activate();
        var lists = strip.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "TabListView"));
        return lists.Count==1 ? lists[0] : null;
    }
    private static AutomationElement[] ReadFolderTabs(AutomationElement list)
    {
        // Explorer Home has its own Recent/Favorites/Shared TabItems. Only the
        // immediate folder tabs in the known window tab list belong to this operation.
        var cache=new CacheRequest();
        cache.TreeScope=TreeScope.Element;
        cache.Add(AutomationElement.RuntimeIdProperty);
        using var scope=cache.Activate();
        var entries = list.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
        if (entries.Count > 64) throw new InvalidOperationException("Explorer 标签数量超过安全上限。");
        return entries.Cast<AutomationElement>().ToArray();
    }
    private static AutomationElement? SelectedFolderTab(AutomationElement list)
    {
        if((string)list.GetCachedPropertyValue(AutomationElement.AutomationIdProperty)!="TabListView")return null;
        var cache=new CacheRequest();
        cache.TreeScope=TreeScope.Element;
        cache.Add(AutomationElement.RuntimeIdProperty);
        cache.Add(SelectionItemPattern.Pattern);
        cache.Add(SelectionItemPattern.IsSelectedProperty);
        using var scope=cache.Activate();
        // Filter in Explorer's provider before fetching pattern data. Even a
        // large folder tab list only returns the selected item, in one query.
        var selected=list.FindAll(TreeScope.Children,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.TabItem),
            new PropertyCondition(SelectionItemPattern.IsSelectedProperty,true)));
        return selected.Count==1 ? selected[0] : null;
    }
    private static AutomationElement? TabStrip(nint window)
    {
        var strips = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "TabView"));
        return strips.Count == 1 ? strips[0] : null;
    }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Tick; }
    private static uint? InputTick()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) ? input.Tick : null;
    }
    private Func<bool>? Begin(nint window, Func<bool> authorized)
    {
        var tick = _inspectionInput; var foreground = _inspectionForeground;
        var input=_inspectionContinuity;
        bool CurrentInput() => input?.Allows(InputTick(),Pointer(),HoverInputProtection.HasPressedKeys(GetAsyncKeyState))==true;
        bool BeforeActivation() => authorized() && CurrentInput() && (GetForegroundWindow() == foreground || GetForegroundWindow() == window);
        if (!tick.HasValue || !IsWindow(window) || !BeforeActivation() || HoverInputProtection.HasPressedKeys(GetAsyncKeyState)) { LogGuard("before-activation",window,tick,foreground,authorized); return null; }
        if (!windows.Activate(window, BeforeActivation)) { LogGuard("activation",window,tick,foreground,authorized); return null; }
        bool Guard() => authorized() && IsWindow(window) && GetForegroundWindow() == window && CurrentInput();
        bool DiagnosedGuard() { var allowed=Guard();if(!allowed)LogGuard("active-operation",window,tick,foreground,authorized);return allowed; }
        return DiagnosedGuard() ? DiagnosedGuard : null;
    }
    private static void LogGuard(string stage,nint window,uint? initialTick,nint initialForeground,Func<bool> authorized) =>
        Log.Warn($"Explorer guard stage={stage} authorized={authorized()} validWindow={IsWindow(window)} initialInput={initialTick} currentInput={InputTick()} initialForeground=0x{initialForeground:X} target=0x{window:X} currentForeground=0x{GetForegroundWindow():X} pressedInput={HoverInputProtection.HasPressedKeys(GetAsyncKeyState)}");
    public ShellOpenResult SelectExact(ExplorerLocation location, Func<bool> authorized)
    {
        var guard = Begin(location.Window, authorized);
        if (guard is null) return ShellOpenResult.Fail("无法安全前置资源管理器，或用户输入 / 前台已改变。") with { FallbackAllowed = false };
        try
        {
            if (ExactActive(location.Window, location.Path)) return ShellOpenResult.AcceptedRequest("reused", true) with { Window = location.Window };
            foreach (var tab in Tabs(location.Window))
            {
                if (!guard()) return ShellOpenResult.Fail("用户输入或前台已改变，已停止标签选择。", true);
                if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)) continue;
                ((SelectionItemPattern)pattern).Select();
                if (!guard()) return ShellOpenResult.Fail("标签选择后前台或授权已改变。", true);
                if (ExactActive(location.Window, location.Path)) return ShellOpenResult.AcceptedRequest("reused", true) with { Window = location.Window };
            }
            return ShellOpenResult.Fail("无法核验并选中目标目录标签，请手动选择。", true);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        { Log.Warn($"Explorer 标签选择不可用：{ex.GetType().Name}"); return ShellOpenResult.Fail("Explorer 标签选择能力不可用。", true); }
    }

    public ShellOpenResult CreateTab(nint window, string path, Func<bool> authorized)
    {
        var operationTimer=Stopwatch.StartNew();
        var started = false;
        var initialInput = _inspectionInput; var initialForeground = _inspectionForeground;
        var input=_inspectionContinuity;
        bool InputUnchanged() => input?.Allows(InputTick(),Pointer(),HoverInputProtection.HasPressedKeys(GetAsyncKeyState))==true &&
            (GetForegroundWindow() == initialForeground || window != 0 && GetForegroundWindow() == window);
        try
        {
            if (!authorized() || !InputUnchanged()) { LogGuard("create-entry",window,initialInput,initialForeground,authorized); return ShellOpenResult.Fail("操作已取消，或用户输入 / 前台已改变。") with { FallbackAllowed = false }; }
            if (window == 0)
            {
                var before = Inspect().Select(row => row.Window).ToHashSet();
                if (!authorized() || !InputUnchanged()) return ShellOpenResult.Fail("操作已取消，或用户输入 / 前台已改变。") with { FallbackAllowed = false };
                // No safe tab host exists. Request the requested folder directly; opening
                // a blank Explorer first can leave an unverified, unrelated window behind.
                StartExplorer(path); started = true;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 1100 && authorized() && input?.Allows(InputTick(),Pointer(),HoverInputProtection.HasPressedKeys(GetAsyncKeyState))==true)
                {
                    var found = Inspect().FirstOrDefault(row => !before.Contains(row.Window) && string.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase));
                    var foreground = GetForegroundWindow();
                    if (found is not null && (foreground == initialForeground || foreground == found.Window) && ExactActive(found.Window, path))
                        return ShellOpenResult.AcceptedRequest("newWindow", true) with { Window = found.Window };
                    if (foreground != initialForeground && (found is null || foreground != found.Window)) break;
                    Thread.Sleep(40);
                }
                // A request may have reached Explorer without a verifiable Shell identity.
                // Retain its in-flight lease and do not start a second window as fallback.
                return ShellOpenResult.AcceptedRequest();
            }
            var root = TabStrip(window);
            var stripAtMs=operationTimer.ElapsedMilliseconds;
            // Capability detection is based on pattern + stable control identity, never its
            // localized name or folder tab caption. Unknown versions fail closed.
            var button = root?.FindFirst(TreeScope.Descendants, new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "AddButton"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NewTabButton")));
            if (!authorized() || !InputUnchanged()) { LogGuard("after-button-lookup",window,initialInput,initialForeground,authorized); return ShellOpenResult.Fail("操作已取消，或用户输入 / 前台已改变。", started) with { FallbackAllowed = false }; }
            if (button is null || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                return ShellOpenResult.Fail("当前 Explorer 未暴露可用的新标签 UI Automation 控件。", started);
            var guard = Begin(window, authorized);
            if (guard is null) return ShellOpenResult.Fail("无法安全前置资源管理器，或用户输入 / 前台已改变。", started) with { FallbackAllowed = false };
            var folderList=FolderList(root!);
            if(folderList is null)return ShellOpenResult.Fail("无法核验文件夹标签容器。") with {FallbackAllowed=false};
            var oldTabs = ReadFolderTabs(folderList).Select(tab => string.Join(",", (int[])tab.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty))).ToHashSet();
            var oldHosts = ReadHostHandles(window);
            Log.Info($"Explorer new-tab stage=prepared hwnd=0x{window:X} stripAtMs={stripAtMs} elapsedMs={operationTimer.ElapsedMilliseconds} oldTabs={oldTabs.Count}");
            // A partial baseline could later misclassify a recovered old host as
            // newly created. Require one verified child host for every old tab.
            if (oldTabs.Count == 0 || oldHosts.Count != oldTabs.Count) return ShellOpenResult.Fail("无法完整核验当前资源管理器的标签与 Shell 宿主身份。") with { FallbackAllowed = false };
            if (!guard()) return ShellOpenResult.Fail("操作已取消。", started);
            ((InvokePattern)invoke).Invoke(); started = true;
            Log.Info($"Explorer new-tab stage=created hwnd=0x{window:X} elapsedMs={operationTimer.ElapsedMilliseconds}");
            var timer = Stopwatch.StartNew();
            var navigationChecks = 0;
            var navigationReason = "deadline-before-shell-check";
            var selectionChecks=0;
            var lastSelection="none";
            // A provider call can itself take most of the discovery budget and
            // return the pre-create selection. Leave room for a fresh snapshot;
            // the executor's three-second cancellation bound still applies.
            while (timer.ElapsedMilliseconds < 1100)
            {
                if (!guard()) return ShellOpenResult.Fail("新增标签后用户输入或前台已改变，已停止导航。", true);
                // Refresh only the folder list's direct children. Fetch runtime
                // identities and selection in one query, excluding Home content.
                var added=SelectedFolderTab(folderList);
                selectionChecks++;
                lastSelection=added is null ? "none" : oldTabs.Contains(string.Join(",",(int[])added.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty))) ? "old" : "new";
                if (added is not null && !oldTabs.Contains(string.Join(",",(int[])added.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty))) && added.TryGetCachedPattern(SelectionItemPattern.Pattern, out var selected) && ((SelectionItemPattern)selected).Cached.IsSelected)
                {
                    // Navigate the new selected browser host as soon as it registers.
                    // Do not wait for Home to build its folder view before sending the
                    // requested path. No clipboard, address-bar typing or private messages.
                    bool NewTabGuard() => ((SelectionItemPattern)selected).Current.IsSelected && guard();
                    var navigated = false;
                    BrowserRow? navigation=null;
                    var selectedAtMs = timer.ElapsedMilliseconds;
                    // A synchronous UIA discovery may finish after its initial budget.
                    // A ready tab still needs its own bounded navigation/verification
                    // stages; never spend their entire budget discovering the tab.
                    var navigationTimer = Stopwatch.StartNew();
                    try
                    {
                        while (navigationTimer.ElapsedMilliseconds < 700 && guard())
                        {
                            navigationChecks++;
                            if (NavigateNewHost(window, path, oldHosts, NewTabGuard, out navigation, out navigationReason)) { navigated = true; break; }
                            if(navigationReason=="selection-or-input-changed")
                                return ShellOpenResult.Fail("新增标签后选中状态、用户输入或前台已改变，已停止导航。",true) with {FallbackAllowed=false};
                            Thread.Sleep(40); // wait only for the new browser host, never for Home's folder view
                        }
                        if (!navigated)
                        {
                            Log.Warn($"Explorer 新标签导航未核验 hwnd=0x{window:X} selectedAtMs={selectedAtMs} elapsedMs={timer.ElapsedMilliseconds} checks={navigationChecks} reason={navigationReason}");
                            return ShellOpenResult.Fail("新标签已建立，但无法核验其宿主身份并导航。", true);
                        }
                        var verificationTimer = Stopwatch.StartNew();
                        // Navigation was committed to one retained browser under
                        // the full input/foreground/selection guard. Verification
                        // performs no activation or navigation and may finish in
                        // the background, while authorization still must be live.
                        while (verificationTimer.ElapsedMilliseconds < 1100 && authorized())
                        {
                            if (ExactNewHost(window,path,navigation!,authorized))
                            {
                                Log.Info($"Explorer 新标签已核验 route=new-host hwnd=0x{window:X} selectedAtMs={selectedAtMs} elapsedMs={timer.ElapsedMilliseconds} checks={navigationChecks}");
                                return ShellOpenResult.AcceptedRequest("newTab", true) with { Window = window };
                            }
                            Thread.Sleep(40);
                        }
                        return ShellOpenResult.AcceptedRequest();
                    }
                    finally {ReleaseBrowser(navigation?.Browser);}
                }
                Thread.Sleep(40);
            }
            Log.Warn($"Explorer new-tab stage=selection-timeout hwnd=0x{window:X} elapsedMs={timer.ElapsedMilliseconds} checks={selectionChecks} lastSelection={lastSelection}");
            return ShellOpenResult.Fail("新增标签请求已发出，但未核验新标签，禁止重复补开。", true);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or System.ComponentModel.Win32Exception)
        { Log.Warn($"Explorer 新标签不可用：{ex.GetType().Name}"); return ShellOpenResult.Fail("Explorer 新标签能力不可用。", started); }
    }
    private static HashSet<nint> ReadHostHandles(nint window)
    {
        var rows=ReadHostBrowsers(window);
        try { return rows.Select(row=>row.Host).ToHashSet(); }
        finally { foreach(var row in rows)ReleaseBrowser(row.Browser); }
    }
    private static bool NavigateNewHost(nint window, string path, IReadOnlySet<nint> oldHosts, Func<bool> guard, out BrowserRow? navigation, out string reason)
    {
        navigation=null;BrowserRow? retained=null;
        List<BrowserRow> rows;
        try {rows=ReadHostBrowsers(window);}
        catch(IncompleteHostSnapshotException) {reason="incomplete-host-registration";return false;}
        try
        {
            var candidates=rows.Select(row=>(row.Host,Active:GetAncestor(row.Host,2)==window && IsActiveView(window,row.Host))).ToArray();
            // Read selection once after the complete host snapshot and active
            // identity checks. Nothing between this guard and Navigate2 queries
            // another process or changes the foreground.
            if(!guard()){reason="selection-or-input-changed";return false;}
            var host=ResolveNewTabHost(oldHosts,candidates,true);
            reason=$"hosts={rows.Count},newHost=0x{host:X}";
            if(host==0)return false;
            var browser=rows.First(row=>row.Host==host).Browser;
            // Recheck both independent identities immediately before the sole navigation:
            // the new live selected UIA tab, and its new active child browser HWND.
            ((dynamic)browser).Navigate2(path);
            Log.Info($"Explorer new-tab stage=navigation-committed hwnd=0x{window:X} host=0x{host:X}");
            retained=rows.First(row=>row.Host==host);
            navigation=retained;
            reason="new-host-navigation-invoked";
            return true;
        }
        finally { foreach(var row in rows.Where(row=>!ReferenceEquals(row,retained)))ReleaseBrowser(row.Browser); }
    }
    private static bool ExactNewHost(nint window,string path,BrowserRow navigation,Func<bool> guard)
    {
        object? document=null,folder=null,item=null;
        try
        {
            string url=((dynamic)navigation.Browser).LocationURL;
            if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || !uri.IsFile || !string.Equals(WindowsWindowReusePlatform.Normalize(uri.LocalPath),path,StringComparison.OrdinalIgnoreCase))return false;
            // Confirm the actual loaded folder on the same retained browser, not
            // merely its requested URL or a same-caption tab elsewhere.
            document=((dynamic)navigation.Browser).Document;
            folder=((dynamic)document!).Folder;item=((dynamic)folder!).Self;
            string loaded=((dynamic)item!).Path;
            return LoadedFolderMatches(loaded,path) &&
                BrowserHostHandle(navigation.Browser)==navigation.Host && IsWindow(navigation.Host) && IsChild(window,navigation.Host) && GetAncestor(navigation.Host,2)==window && guard();
        }
        catch(Exception ex) when(ex is COMException or InvalidCastException or ArgumentException or IOException or NotSupportedException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) {return false;}
        finally {ReleaseBrowser(item);ReleaseBrowser(folder);ReleaseBrowser(document);}
    }
    internal static bool LoadedFolderMatches(string? loaded,string target)
    {
        if(string.IsNullOrWhiteSpace(loaded) || !Path.IsPathFullyQualified(loaded))return false;
        try {return string.Equals(WindowsWindowReusePlatform.Normalize(loaded),target,StringComparison.OrdinalIgnoreCase);}
        catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException) {return false;}
    }
    private static List<BrowserRow> ReadHostBrowsers(nint window)
    {
        object? shell = null, collection = null;
        var rows=new List<BrowserRow>();var timer=Stopwatch.StartNew();
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!); collection = ((dynamic)shell!).Windows();
            var count = (int)((dynamic)collection).Count;
            if (count > 256) throw new InvalidOperationException("Shell 窗口数量超过安全上限。");
            for (var i = 0; i < count; i++)
            {
                if(timer.ElapsedMilliseconds>1500)throw new InvalidOperationException("Shell 宿主读取超时。");
                object? browser = null;
                var targetRow=false;
                try
                {
                    browser = ((dynamic)collection).Item(i); if (browser is null) continue;
                    if (new nint((long)((dynamic)browser).HWND) != window) continue;
                    targetRow=true;
                    var host=BrowserHostHandle(browser);
                    if(host==0 || !IsWindow(host) || !IsChild(window,host) || GetAncestor(host,2)!=window)throw new IncompleteHostSnapshotException("目标窗口含无法核验身份的浏览器宿主。");
                    rows.Add(new(browser,host));browser=null;
                }
                catch(Exception ex) when(ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {if(targetRow)throw new IncompleteHostSnapshotException("目标窗口浏览器宿主读取不完整。",ex);}
                finally { ReleaseBrowser(browser); }
            }
            return rows;
        }
        catch { foreach(var row in rows)ReleaseBrowser(row.Browser);throw; }
        finally { Release(collection); Release(shell); }
    }
    private static nint BrowserHostHandle(object browser)
    {
        if(browser is not IShellServiceProvider provider)return 0;
        object? host=null;
        try
        {
            var service=new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");var iid=typeof(IShellBrowser).GUID;
            return provider.QueryService(ref service,ref iid,out host)==0 && host is IShellBrowser shellBrowser && shellBrowser.GetWindow(out var hwnd)==0 ? hwnd : 0;
        }
        finally {ReleaseBrowser(host);}
    }
    private static void ReleaseBrowser(object? value) {if(value is not null && Marshal.IsComObject(value))Marshal.ReleaseComObject(value);}
    public ShellOpenResult CreateWindow(string path, Func<bool> authorized)
    {
        if (!authorized()) return ShellOpenResult.Fail("操作已取消。");
        var before = Inspect().Select(row => row.Window).ToHashSet();
        if (!authorized() || _inspectionContinuity?.Allows(InputTick(),Pointer(),HoverInputProtection.HasPressedKeys(GetAsyncKeyState))!=true || GetForegroundWindow() != _inspectionForeground)
        { LogGuard("after-new-window-lookup",0,_inspectionInput,_inspectionForeground,authorized);return ShellOpenResult.Fail("操作已取消，或用户输入 / 前台已改变。"); }
        StartExplorer(path);
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 1000 && authorized())
        {
            var found = Inspect().FirstOrDefault(row => !before.Contains(row.Window) && string.Equals(row.Path, path, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return ShellOpenResult.AcceptedRequest("newWindow", true) with { Window = found.Window };
            Thread.Sleep(40);
        }
        return ShellOpenResult.AcceptedRequest();
    }
    private static void StartExplorer(string? path)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        info.ArgumentList.Add("/n,");
        if (path is not null) info.ArgumentList.Add(path);
        using var process = Process.Start(info);
    }
    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    private static nint ViewHandle(object browser, object? document)
    {
        if (document is IOleWindow direct && direct.GetWindow(out var handle) == 0) return handle;
        if (browser is not IShellServiceProvider provider) return 0;
        object? host = null, view = null;
        try
        {
            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iid = new Guid("000214E2-0000-0000-C000-000000000046");
            if (provider.QueryService(ref service, ref iid, out host) != 0 || host is not IShellBrowser shellBrowser || shellBrowser.QueryActiveShellView(out view) != 0) return 0;
            // Explorer's marshalled IShellView does not necessarily expose its
            // IOleWindow base IID. Call the inherited method through IShellView.
            return view is IShellView shellView && shellView.GetWindow(out var hwnd) == 0 ? hwnd : 0;
        }
        finally { Release(view); Release(host); }
    }
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellServiceProvider
    { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? value); }
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out nint hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        [PreserveSig] int InsertMenusSB(nint menu, nint widths);
        [PreserveSig] int SetMenuSB(nint menu, nint holemenu, nint window);
        [PreserveSig] int RemoveMenusSB(nint menu);
        [PreserveSig] int SetStatusTextSB(nint text);
        [PreserveSig] int EnableModelessSB(bool enable);
        [PreserveSig] int TranslateAcceleratorSB(nint message, ushort id);
        [PreserveSig] int BrowseObject(nint pidl, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out nint stream);
        [PreserveSig] int GetControlWindow(uint id, out nint window);
        [PreserveSig] int SendControlMsg(uint id, uint message, nint wparam, nint lparam, out nint result);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object? view);
    }
    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow { [PreserveSig] int GetWindow(out nint hwnd); [PreserveSig] int ContextSensitiveHelp(bool enter); }
    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView // Only the inherited ABI prefix is used.
    { [PreserveSig] int GetWindow(out nint hwnd); [PreserveSig] int ContextSensitiveHelp(bool enter); }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    private static (int X,int Y)? Pointer() => GetCursorPos(out var point)?(point.X,point.Y):null;
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern nint ChildWindowFromPointEx(nint window, NativePoint point, uint flags);
    [DllImport("user32.dll")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window,uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint window);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
