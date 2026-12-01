using System.Runtime.InteropServices;
using System.Windows.Threading;
using Luma.Host.Interop;

namespace Luma.Host.Services;

/// <summary>Watch desktop foreground changes and location changes of that one window.</summary>
internal sealed class ForegroundWindowEvents : IDisposable
{
    private const uint Foreground = 0x0003, LocationChanged = 0x800B;
    private readonly WinEventProc _callback;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private IntPtr _foregroundHook, _locationHook, _window;
    private bool _disposed;

    public ForegroundWindowEvents(Action changed)
    {
        _callback = OnEvent;
        _debounce.Tick += (_, _) => { _debounce.Stop(); changed(); };
        // Out-of-context notifications arrive on this dispatcher's message loop.
        _foregroundHook = SetWinEventHook(Foreground, Foreground, IntPtr.Zero, _callback, 0, 0, 0);
    }

    public bool ObserveCurrent()
    {
        if (_disposed || _foregroundHook == IntPtr.Zero) return false;
        var window = Win32.GetForegroundWindow();
        if (window != _window || window != IntPtr.Zero && _locationHook == IntPtr.Zero)
        {
            Release(ref _locationHook);
            _window = window;
            if (window != IntPtr.Zero)
            {
                var thread = GetWindowThreadProcessId(window, out var process);
                if (thread != 0 && process != 0)
                    _locationHook = SetWinEventHook(LocationChanged, LocationChanged, IntPtr.Zero, _callback, process, thread, 0);
            }
        }
        return window == IntPtr.Zero || _locationHook != IntPtr.Zero;
    }

    private void OnEvent(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time)
    {
        if (_disposed || _debounce.IsEnabled) return;
        if (kind == Foreground || (hook == _locationHook && window == _window && objectId == 0 && childId == 0))
            _debounce.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _debounce.Stop();
        Release(ref _locationHook);
        Release(ref _foregroundHook);
    }

    private static void Release(ref IntPtr hook)
    {
        if (hook == IntPtr.Zero) return;
        UnhookWinEvent(hook);
        hook = IntPtr.Zero;
    }

    private delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
