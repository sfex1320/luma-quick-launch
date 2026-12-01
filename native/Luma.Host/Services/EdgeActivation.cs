using System.Windows;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Luma.Host.Bridge;
using Luma.Host.Interop;

namespace Luma.Host.Services;

/// <summary>Per-monitor, event-driven top-edge activation. Only an acknowledged dock starts collapse checks.</summary>
public sealed class EdgeActivation : IDisposable
{
    public const int HotspotHeightPx = 4;
    public static readonly TimeSpan DwellDelay = TimeSpan.FromMilliseconds(350);
    public static readonly TimeSpan CollapseCheckInterval = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan FullscreenCheckInterval = TimeSpan.FromSeconds(1);
    private readonly DispatcherTimer _dwellTimer, _collapseTimer, _fullscreenTimer;
    private readonly ForegroundWindowEvents _foregroundEvents;
    private readonly Dictionary<IntPtr, (NativeHotspotWindow Window, HotspotLayout Layout)> _hotspots = new();
    private readonly Func<IntPtr> _dockHandle;
    private readonly Func<IReadOnlyList<HotspotLayout>> _layoutProvider;
    private readonly Func<bool> _keepOpen;
    private readonly Func<bool> _outsideClickProtected;
    private readonly DockMouseInput _mouseInput;
    private readonly DockCollapsePolicy _collapsePolicy = new();
    private bool _confirmedExpanded, _outsideClickEnabled = true;
    private int _collapseDelayMs = 750;
    private readonly Func<int, int, bool> _dockContainsPoint;
    private readonly HoverReentryGate _hoverReentry = new();
    private readonly HoverDwellIntent _hoverDwell = new();
    private HotspotLayout? _active, _hover;
    private IntPtr _fullscreenMonitor;
    private bool _closing;
    private bool _outsideClickClosing;
    public bool OutsideClickClosing => _closing && _outsideClickClosing;
    private int _closeX, _closeY;
    private bool _closePositionAvailable;
    private uint _mouseTick;
    private int _hoverDelayMs = 350;
    private string _activationMode = "hover";
    private string _collapseMode = "leave";
    private bool _hoverReopensClosing;
    private bool _reducedMotion, _hideIdleLine;
    public void ApplyPreferences(Preferences preferences)
    {
        _collapsePolicy.Reset();
        _collapseDelayMs = Math.Clamp(preferences.CollapseDelayMs ?? 750, 150, 10000);
        _outsideClickEnabled = preferences.CollapseOnOutsideClick ?? true;
        var reset=_activationMode!=(preferences.EdgeActivationMode??"hover") || _hoverDelayMs!=(preferences.HoverDelayMs??350) || _hoverReopensClosing!=(preferences.HoverReopensClosing??false);
        _activationMode = preferences.EdgeActivationMode ?? "hover";
        _hoverDelayMs = preferences.HoverDelayMs ?? 350;
        _collapseMode = preferences.EdgeCollapseMode ?? "leave";
        _hoverReopensClosing = preferences.HoverReopensClosing ?? false;
        _reducedMotion = preferences.ReducedMotion;
        _hideIdleLine = preferences.HideActivationLineWhenIdle??false;
        if(reset){_dwellTimer.Interval = TimeSpan.FromMilliseconds(_hoverDelayMs);ResetDwell();}
        foreach(var pair in _hotspots.Values) pair.Window.SetFeedback(_activationMode, DockVisible && pair.Layout.Monitor == _active?.Monitor, _reducedMotion, _hideIdleLine);
        UpdateMouseInput();
    }
    private void ResetDwell() { _dwellTimer.Stop(); _hover = null; _hoverDwell.Reset(); }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern int GetMessageTime();
    private bool HoverInputAllowed()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        var sampled = GetLastInputInfo(ref input);
        var reason = HoverInputProtection.RejectionReason(sampled, HoverInputProtection.HasPressedKeys(Win32.GetAsyncKeyState), _mouseTick, input.Tick);
        var now = Environment.TickCount64;
        if (Log.Detailed && reason is not null) Log.Info($"驻留输入保护拒绝 mouseTick={_mouseTick} inputTick={input.Tick} dwellAgeMs={_hoverDwell.AgeAt(now)?.ToString() ?? "unarmed"} mouseMessageAgeMs={ActivationDiagnostics.Age(unchecked((uint)now), _mouseTick)} reason={reason}");
        return reason is null;
    }
    private long _graceUntil;
    public Func<System.Runtime.InteropServices.ComTypes.IDataObject,bool>? ActionReference {get;set;}
    public event Action<HotspotLayout>? ShowDockRequested;
    public event Action? Approached;
    public event Action? HideDockRequested;
    public event Action<bool>? FullscreenChanged;
    public bool Paused { get; private set; }
    public bool DockVisible { get; private set; }
    public bool ActiveMonitorBlocked => _fullscreenMonitor!=IntPtr.Zero && _active?.Monitor==_fullscreenMonitor;
    public bool FullscreenAvoiding => _fullscreenMonitor != IntPtr.Zero;
    private bool _autoCollapse = true;
    public bool AutoCollapseEnabled
    {
        get => _autoCollapse;
        set { _autoCollapse = value; UpdateCollapseTimer(); }
    }
    public sealed record HotspotLayout(int X, int Y, int Width, int Height, IntPtr Monitor, Rect WorkArea, double Scale);

    private bool TryHoverHandle(HotspotLayout layout, out IntPtr handle)
    {
        if (_hotspots.TryGetValue(layout.Monitor, out var current) && current.Layout == layout)
        { handle = current.Window.Handle; return true; }
        handle = IntPtr.Zero; return false;
    }
    public EdgeActivation(Func<IntPtr> dockHandle, Func<IReadOnlyList<HotspotLayout>> layoutProvider,
        Func<bool>? keepOpen = null, Func<int, int, bool>? dockContainsPoint = null, Func<bool>? outsideClickProtected = null)
    {
        _dockHandle = dockHandle; _layoutProvider = layoutProvider; _keepOpen = keepOpen ?? (() => false);
        _dockContainsPoint = dockContainsPoint ?? ((_, _) => false);
        _outsideClickProtected = outsideClickProtected ?? (() => false);
        _mouseInput = new DockMouseInput(OnMouseButtons);
        _dwellTimer = new DispatcherTimer { Interval = DwellDelay };
        _dwellTimer.Tick += (_, _) =>
        {
            _dwellTimer.Stop();
            var hover = _hover;
            _hover = null;
            if (Log.Detailed) Log.Info($"热区驻留到期 hover={hover?.Monitor} visible={DockVisible}");
            if (hover is null || Paused || _activationMode != "hover" || !HoverInputAllowed() || !TryHoverHandle(hover, out var hoverHandle)) { _hoverDwell.Reset(); return; }
            var available = Win32.GetCursorPos(out var point);
            var hit = available ? Win32.WindowFromPoint(point) : IntPtr.Zero;
            var pressed = HasPressedInput();
            var allowed = _hoverReentry.AllowsDwellAt(new Rect(hover.X, hover.Y, hover.Width, hover.Height),
                available, point.X, point.Y, hit == hoverHandle, pressed);
            var stable = allowed && _hoverDwell.IsReadyAt(point.X, point.Y, Environment.TickCount64, _hoverDelayMs);
            if (Log.Detailed) Log.Info($"驻留判定 allowed={allowed && stable} spatialAllowed={allowed} stable={stable} dwellAgeMs={_hoverDwell.AgeAt(Environment.TickCount64)?.ToString() ?? "unarmed"} mouseMessageAgeMs={ActivationDiagnostics.Age(unchecked((uint)Environment.TickCount64), _mouseTick)} sampledAvailable={available} sampledCursor={point.X},{point.Y} sampledHit=0x{hit:X} pressed={pressed} expectedRect={hover.X},{hover.Y},{hover.Width},{hover.Height} {ActivationDiagnostics.Capture(hoverHandle)}");
            if (stable)
            {
                RequestShow(hover, "hover-dwell");
            }
            else if (allowed) { _hover = hover; _dwellTimer.Start(); }
            else _hoverDwell.Reset();
        };
        _collapseTimer = new DispatcherTimer { Interval = CollapseCheckInterval };
        _collapseTimer.Tick += (_, _) => CheckCollapse();
        _fullscreenTimer = new DispatcherTimer { Interval = FullscreenCheckInterval };
        _fullscreenTimer.Tick += (_, _) => CheckFullscreen();
        _foregroundEvents = new ForegroundWindowEvents(() => CheckFullscreen());
    }
    public void Start()
    {
        RelocateHotspot();
        CheckFullscreen();
        _fullscreenTimer.Start();
    }
    public void SetPaused(bool paused) { Paused = paused; ResetDwell(); if (paused) RequestHide("paused"); UpdateHotspotVisibility(); }
    public void TriggerFromTray(string reason = "explicit")
    {
        var layouts = _layoutProvider();
        if (layouts.Count == 0) return;
        Win32.GetCursorPos(out var point);
        _graceUntil = Environment.TickCount64 + 3000;
        RequestShow(layouts.FirstOrDefault(x => x.WorkArea.Contains(point.X, point.Y)) ?? layouts[0], reason);
    }
    public void TriggerOnMonitor(IntPtr monitor)
    {
        _graceUntil = Environment.TickCount64 + 3000;
        if (_hotspots.TryGetValue(monitor, out var target)) RequestShow(target.Layout, "layout-ready");
        else TriggerFromTray("layout-ready");
    }
    private void RequestShow(HotspotLayout layout, string reason)
    {
        if (_closing && reason == "hover-dwell" && !AllowsHoverReversal) return;
        if (Log.Detailed) Log.Info($"浮岛唤出请求 monitor=0x{layout.Monitor:X} visible={DockVisible} reason={reason}");
        if (Log.Detailed) Log.Info($"唤出来源 reason={reason} closing={_closing} {ActivationDiagnostics.Capture(_hotspots.TryGetValue(layout.Monitor, out var hotspot) ? hotspot.Window.Handle : IntPtr.Zero)}");
        CheckFullscreen(logTarget: true);
        if (_fullscreenMonitor != IntPtr.Zero && layout.Monitor == _fullscreenMonitor) { Log.Info("浮岛唤出被对应屏全屏应用抑制"); return; }
        if (DockVisible)
        {
            if (_active == layout && !_closing) return;
        }
        _active = layout; DockVisible = true; _closing = false; _confirmedExpanded = false; _collapsePolicy.Reset(); UpdateMouseInput();
        foreach(var pair in _hotspots.Values) pair.Window.SetFeedback(_activationMode, pair.Layout.Monitor == layout.Monitor, _reducedMotion, _hideIdleLine);
        // Explicit click, OLE, tray and activation signals bypass hover suppression.
        // Hover callers have already passed the physical reentry guard.
        _hoverReentry.Clear();
        ShowDockRequested?.Invoke(layout);
    }
    public void NotifyDockShown()
    {
        if (Log.Detailed) Log.Info("浮岛已确认显示，启动离开检测");
        if (DockVisible && !_closing) { _confirmedExpanded = true; UpdateMouseInput(); }
    }
    public void NotifyDockHidden() {
        if (_closing && !AllowsHoverReversal) SuppressHoverAfterFrontendCollapse();
        DockVisible = false; _confirmedExpanded = false; _closing = false; _collapseTimer.Stop(); _collapsePolicy.Reset(); UpdateMouseInput();
        foreach(var pair in _hotspots.Values) pair.Window.SetFeedback(_activationMode, false, _reducedMotion, _hideIdleLine);
    }
    private bool AllowsHoverReversal => _activationMode == "hover" && _hoverReopensClosing;
    public void SuppressHoverAfterFrontendCollapse()
    {
        _dwellTimer.Stop(); _hover = null; _hoverDwell.Reset();
        if (!Win32.GetCursorPos(out var point)) return;
        _hoverReentry.SuppressAt(point.X, point.Y, _hotspots.Values.Select(p => p.Layout).Select(l =>
            new Rect(l.X, l.Y, l.Width, l.Height)));
        if (Log.Detailed && _hoverReentry.IsBlocked) Log.Info($"主动收起后等待鼠标真实离开热区 cursor={point.X},{point.Y}");
    }
    private bool AllowsHoverAtCursor()
    {
        if (!Win32.GetCursorPos(out var point)) return !_hoverReentry.IsBlocked;
        var blocked = _hoverReentry.IsBlocked;
        var allowed = _hoverReentry.AllowsHoverAt(point.X, point.Y);
        if (Log.Detailed && blocked && allowed) Log.Info($"鼠标已真实离开收起热区，恢复悬停唤出 cursor={point.X},{point.Y}");
        return allowed;
    }
    private void BeginHover(HotspotLayout layout)
    {
        _dwellTimer.Stop(); _hover = null; _hoverDwell.Reset();
        if (_activationMode != "hover" || _closing && !AllowsHoverReversal) return;
        _mouseTick = unchecked((uint)GetMessageTime());
        if (!HoverInputAllowed()) return;
        if (!Win32.GetCursorPos(out var point) || !Within(layout, point)) return;
        _hoverDwell.Observe(point.X, point.Y, Environment.TickCount64);
        _hover = layout; _dwellTimer.Start();
        TryHoverHandle(layout,out var handle);
        if (Log.Detailed) Log.Info($"热区有效位移开始驻留 monitor=0x{layout.Monitor:X} anchor={point.X},{point.Y} {ActivationDiagnostics.Capture(handle)}");
    }
    private void ContinueHover(IntPtr monitor)
    {
        if (Paused || _activationMode != "hover" || _closing && !AllowsHoverReversal || (_fullscreenMonitor != IntPtr.Zero && monitor == _fullscreenMonitor)) return;
        if (_hotspots.TryGetValue(monitor, out var moved) && moved.Window.CurrentMoveCanStartHover) _mouseTick = unchecked((uint)GetMessageTime());
        if (!HoverInputAllowed()) { ResetDwell(); return; }
        // Native tracking can survive a layout change or a synthetic enter. A later genuine
        // move may start a fresh dwell without waiting for another WM_MOUSELEAVE/enter pair.
        if (_hover is null && _hotspots.TryGetValue(monitor, out var current) &&
            current.Window.CurrentMoveCanStartHover && AllowsHoverAtCursor())
            BeginHover(current.Layout);
        if (_hover is not { } hover || hover.Monitor != monitor) return;
        if (!Win32.GetCursorPos(out var point) || !Within(hover, point))
        { _dwellTimer.Stop(); _hover = null; _hoverDwell.Reset(); return; }
        if (_hoverDwell.Observe(point.X, point.Y, Environment.TickCount64))
        { _dwellTimer.Stop(); _dwellTimer.Start(); }
    }
    private static bool Within(HotspotLayout layout, Win32.POINT point) =>
        point.X >= layout.X && point.X < (long)layout.X + layout.Width &&
        point.Y >= layout.Y && point.Y < (long)layout.Y + layout.Height;
    public void CancelClose(string reason = "interaction")
    {
        if (_closing && AllowsHoverReversal && _active is { } layout) RequestShow(layout, $"reverse:{reason}");
    }
    private void RequestHide(string reason = "host")
    {
        if (_closing || !DockVisible) return;
        if (Log.Detailed) Log.Info($"原生收起来源 reason={reason}");
        _closing = true;
        _outsideClickClosing = reason == "outside-click";
        _confirmedExpanded = false; UpdateMouseInput(); _collapsePolicy.Reset();
        ResetDwell();
        _closePositionAvailable = Win32.GetCursorPos(out var closePoint);
        _closeX = closePoint.X; _closeY = closePoint.Y;
        HideDockRequested?.Invoke();
    }
    public static bool HasPressedInput() => HasPressedInput(Win32.GetAsyncKeyState);
    internal static bool HasPressedInput(Func<int, short> keyState) => InteractionKeys.Any(key => (keyState(key) & 0x8000) != 0);
    // Mouse buttons + Shift / Ctrl / Alt / both Windows keys; no low-bit historical
    // press flag or keyboard hook. Hidden docks read once at hover dwell expiry;
    // only visible docks perform the existing bounded collapse checks.
    private static readonly int[] InteractionKeys = { 0x01, 0x02, 0x04, 0x05, 0x06, 0x10, 0x11, 0x12, 0x5B, 0x5C };
    // Global input can delay starting auto-hide, but cannot reverse an exit: Alt+Tab,
    // Win+Down and clicks in other apps are not interactions with this dock.
    // Actual dock interaction and the physical pointer reentry checks still reverse it.
    internal static bool InputKeepsDockOpen(bool closing, bool interacting, bool pressedInput) =>
        interacting || (!closing && pressedInput);
    private void CheckCollapse()
    {
        // Pointer hits (including swept animation regions and submenu keep-open) cannot
        // undo an opted-out exit. An explicit hotspot click uses RequestShow directly.
        if (_closing && !AllowsHoverReversal) return;
        if (!_closing && (!_confirmedExpanded || !DockCollapsePolicy.TimedEnabled(AutoCollapseEnabled, _collapseMode))) { _collapsePolicy.Reset(); return; }
        if (InputKeepsDockOpen(_closing, OutsideClickClosing ? _outsideClickProtected() : _keepOpen(), HasPressedInput()) || (!_closing && Environment.TickCount64 < _graceUntil))
        { _collapsePolicy.Reset(); CancelClose("keep-open"); return; }
        if (!Win32.GetCursorPos(out var point)) return;
        // A resized animation sweep under a static pointer is not a physical return.
        if (_closing && (!_closePositionAvailable || !CloseReentryIntent.Allows(point.X, point.Y, _closeX, _closeY, true))) return;
        if (_dockContainsPoint(point.X, point.Y) || _hotspots.Values.Select(x=>x.Layout).Any(x =>
                new Rect(x.X, x.Y, x.Width, x.Height).Contains(point.X, point.Y)))
        { _collapsePolicy.Reset(); CancelClose("physical-region"); return; }
        var hit = Win32.WindowFromPoint(point);
        var dock = _dockHandle();
        var cursor = hit;
        for (var i = 0; cursor != IntPtr.Zero && i < 16; i++, cursor = Win32.GetParent(cursor))
            if (cursor == dock) { _collapsePolicy.Reset(); CancelClose("window-hit"); return; }
        if (_hotspots.Values.Any(x => x.Window.Handle == hit)) { _collapsePolicy.Reset(); CancelClose("hotspot-hit"); return; }
        if (!_collapsePolicy.ObserveLeave(Environment.TickCount64, _collapseDelayMs, true)) return;
        RequestHide("pointer-leave");
    }
    private void UpdateCollapseTimer()
    {
        _collapseTimer.IsEnabled = DockVisible && (_closing ? AllowsHoverReversal :
            _confirmedExpanded && DockCollapsePolicy.TimedEnabled(AutoCollapseEnabled, _collapseMode));
    }
    private void UpdateMouseInput()
    {
        UpdateCollapseTimer();
        _mouseInput.SetActive(_outsideClickEnabled && _confirmedExpanded && DockVisible && !_closing && !Paused && !ActiveMonitorBlocked);
    }
    private void OnMouseButtons(ushort flags)
    {
        if (!_confirmedExpanded || Paused || ActiveMonitorBlocked || _closing) return;
        if (!Win32.GetCursorPos(out var point)) return;
        var inside = _dockContainsPoint(point.X,point.Y) || _hotspots.Values.Select(x=>x.Layout).Any(x=>Within(x,point));
        var dock = _dockHandle();
        var hit = Win32.WindowFromPoint(point);
        for (var i=0; hit!=IntPtr.Zero && i<16; i++,hit=Win32.GetParent(hit))
            if (dock!=IntPtr.Zero && hit==dock) { inside=true; break; }
        if (DockCollapsePolicy.OutsideClick(_outsideClickEnabled, DockVisible, inside, _outsideClickProtected(), flags)) RequestHide("outside-click");
    }
    public static bool IsFullscreenWindow(string className, long style, Rect window, Rect monitor) =>
        className is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") &&
        (style & 0x00C00000) == 0 && window.Left <= monitor.Left && window.Top <= monitor.Top &&
        window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

    private static IntPtr DetectFullscreenMonitor(out string details)
    {
        details = "foreground unavailable";
        var foreground = Win32.GetForegroundWindow();
        if (foreground == IntPtr.Zero || !Win32.GetWindowRect(foreground, out var rect)) return IntPtr.Zero;
        var name = new System.Text.StringBuilder(256);
        Win32.GetClassName(foreground, name, name.Capacity);
        var monitor = Win32.MonitorFromWindow(foreground, Win32.MONITOR_DEFAULTTONEAREST);
        var info = new Win32.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFO>() };
        if (!Win32.GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
        static Rect R(Win32.RECT r) => new(r.Left, r.Top, Math.Max(0, r.Right-r.Left), Math.Max(0, r.Bottom-r.Top));
        details = $"hwnd=0x{foreground:X} class={name} monitor=0x{monitor:X} rect={R(rect)}";
        return IsFullscreenWindow(name.ToString(), Win32.GetWindowLong(foreground, Win32.GWL_STYLE), R(rect), R(info.rcMonitor)) ? monitor : IntPtr.Zero;
    }
    private void CheckFullscreen(bool logTarget = false)
    {
        // Foreground and foreground-window size notifications handle normal transitions.
        // Keep compatibility with windows that omit accessibility notifications, and
        // retain the original fallback cadence if Windows cannot install a listener.
        var interval = _foregroundEvents.ObserveCurrent() ? TimeSpan.FromSeconds(20) : FullscreenCheckInterval;
        if (_fullscreenTimer.Interval != interval) _fullscreenTimer.Interval = interval;
        var monitor = DetectFullscreenMonitor(out var details);
        if (Log.Detailed && logTarget) Log.Info($"唤出前全屏检查 result=0x{monitor:X} {details}");
        if (monitor == _fullscreenMonitor) return;
        Log.Info($"全屏避让变更 old=0x{_fullscreenMonitor:X} new=0x{monitor:X} {details}");
        _fullscreenMonitor = monitor;
        if (DockVisible && _active?.Monitor == monitor) RequestHide("fullscreen");
        UpdateHotspotVisibility(); FullscreenChanged?.Invoke(monitor != IntPtr.Zero);
    }
    private void UpdateHotspotVisibility()
    {
        _dwellTimer.Stop(); _hover = null; _hoverDwell.Reset();
        foreach (var pair in _hotspots)
            if (Paused || (_fullscreenMonitor != IntPtr.Zero && pair.Key == _fullscreenMonitor)) pair.Value.Window.HideWindow();
            else pair.Value.Window.ShowWindowOnly();
    }
    public void RelocateHotspot()
    {
        if (Log.Detailed) Log.Info($"热区重排 begin hovered={_hover?.Monitor} dwell={_dwellTimer.IsEnabled}");
        _dwellTimer.Stop(); _hover = null; _hoverDwell.Reset();
        var layouts = _layoutProvider();
        foreach (var key in _hotspots.Keys.Where(k => !layouts.Any(l => l.Monitor == k)).ToArray())
        { _hotspots[key].Window.Dispose(); _hotspots.Remove(key); }
        foreach (var layout in layouts)
        {
            if (!_hotspots.TryGetValue(layout.Monitor, out var pair))
            {
                var window = new NativeHotspotWindow{ActionReference=data=>ActionReference?.Invoke(data)==true};
                var key = layout.Monitor;
                window.Activated += (_, _) =>
                {
                    if (Paused || _activationMode == "shortcut" || !_hotspots.TryGetValue(key, out var current)) return;
                    _dwellTimer.Stop();
                    if (DockVisible && !_closing && _active?.Monitor == key) { RequestHide("entry-click"); return; }
                    if (Log.Detailed) Log.Info($"热区单击立即唤出 monitor=0x{key:X}");
                    RequestShow(current.Layout, "hotspot-click"); // Re-checks fullscreen for this monitor.
                };
                window.FileDragEntered += (_, _) =>
                {
                    if (Paused || !_hotspots.TryGetValue(key, out var current)) return;
                    _dwellTimer.Stop();
                    if (Log.Detailed) Log.Info($"热区 OLE 文件拖入 monitor=0x{key:X}");
                    RequestShow(current.Layout, "ole-drag");
                };
                window.CursorEnter += (_, _) =>
                {
                    if (Log.Detailed) Log.Info($"热区进入 monitor=0x{key:X} paused={Paused} fullscreen=0x{_fullscreenMonitor:X}");
                    if (Paused || (_fullscreenMonitor != IntPtr.Zero && key == _fullscreenMonitor) || !_hotspots.TryGetValue(key, out var current)) return;
                    if (!current.Window.CurrentMoveCanStartHover) { if (Log.Detailed) Log.Info("忽略无有效鼠标位移来源的热区进入"); return; }
                    if (!AllowsHoverAtCursor()) { if (Log.Detailed) Log.Info("忽略主动收起后的原地热区进入"); return; }
                    if (_activationMode != "shortcut") Approached?.Invoke();
                    BeginHover(current.Layout);
                };
                window.CursorMoved += (_, _) => ContinueHover(key);
                window.CursorLeave += (_, _) =>
                {
                    if (Log.Detailed) Log.Info($"热区离开 monitor=0x{key:X}");
                    // Hide/show can synthesize WM_MOUSELEAVE. Only a physical exit rearms hover.
                    AllowsHoverAtCursor();
                    if (_hover?.Monitor == key) { _hover = null; _dwellTimer.Stop(); _hoverDwell.Reset(); }
                };
                window.Create(layout.X, layout.Y, layout.Width, layout.Height, layout.Scale);
                pair = (window, layout);
            }
            else pair.Window.SetRect(layout.X, layout.Y, layout.Width, layout.Height, layout.Scale);
            _hotspots[layout.Monitor] = (pair.Window, layout);
            pair.Window.SetFeedback(_activationMode, DockVisible && layout.Monitor == _active?.Monitor, _reducedMotion, _hideIdleLine);
        }
        UpdateHotspotVisibility();
        // Relocation alone never starts hover: a stationary pointer may now be covered by
        // the moved HWND. CursorMoved rearms only after a qualifying physical mouse event.
    }
    public void Dispose()
    {
        _foregroundEvents.Dispose();
        _confirmedExpanded = false; _mouseInput.Dispose();
        _dwellTimer.Stop(); _collapseTimer.Stop(); _fullscreenTimer.Stop();
        foreach (var pair in _hotspots.Values) pair.Window.Dispose();
        _hotspots.Clear();
    }
}
