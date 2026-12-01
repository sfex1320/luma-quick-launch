using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Luma.Host.Windows;

/// <summary>Owns one Windows notification wait at a time. All policy decisions run on the UI dispatcher.</summary>
internal sealed class DockMemoryPressure : IDisposable
{
    private enum ResourceLevel { Low, High }
    private readonly WaitHandle? _low, _high;
    private readonly Action<Action> _post;
    private readonly Func<bool> _hasWork;
    private readonly Action _release;
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromMinutes(3) };
    private RegisteredWaitHandle? _wait;
    private long _generation;
    private bool _eligible, _idleElapsed, _waitingForWork, _disposed;

    internal DockMemoryPressure(Action<Action> post, Func<bool> hasWork, Action release)
        : this(Open(ResourceLevel.Low), Open(ResourceLevel.High), post, hasWork, release) { }

    internal DockMemoryPressure(WaitHandle? low, WaitHandle? high, Action<Action> post, Func<bool> hasWork, Action release)
    {
        _low = low;
        _high = high;
        _post = post;
        _hasWork = hasWork;
        _release = release;
        _idle.Tick += (_, _) => IdlePeriodElapsed();
    }

    public void PrewarmWhenAvailable(Action warm)
    {
        if (_disposed) return;
        if (LowState() == true)
            WaitOnce(_high, () => PrewarmWhenAvailable(warm));
        else warm();
    }

    public void SetEligible(bool eligible)
    {
        if (_disposed || _eligible == eligible) return;
        Cancel();
        if (_low is not null && eligible)
        {
            _eligible = true;
            _idle.Start();
        }
    }

    public void Approach()
    {
        if (!_eligible) return;
        Cancel();
        SetEligible(true);
    }

    public void Cancel()
    {
        _eligible = _idleElapsed = _waitingForWork = false;
        _idle.Stop();
        CancelWait();
    }

    internal void IdlePeriodElapsed()
    {
        _idle.Stop();
        if (!_eligible || _disposed) return;
        _idleElapsed = true;
        CheckPressure();
    }

    private void CheckPressure()
    {
        if (!_eligible || !_idleElapsed || _disposed || LowState() is not { } low) return;
        if (!low)
        {
            WaitOnce(_low, CheckPressure);
            return;
        }
        // A low notification remains signalled under sustained pressure. Recheck only
        // on actual work completion, never by registering again against the same level.
        if (_hasWork()) { _waitingForWork = true; return; }
        Cancel();
        _release();
    }

    public void WorkFinished()
    {
        if (!_waitingForWork) return;
        _waitingForWork = false;
        var generation = _generation;
        _post(() => { if (generation == _generation) CheckPressure(); });
    }

    private void WaitOnce(WaitHandle? signal, Action notified)
    {
        CancelWait();
        if (_disposed || signal is null) return;
        var generation = _generation;
        try
        {
            _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => _post(() =>
            {
                if (_disposed || generation != _generation) return;
                CancelWait();
                notified();
            }), null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex) { Log.Warn($"系统内存通知注册失败：{ex.Message}"); }
    }

    private bool? LowState()
    {
        try { return _low?.WaitOne(0); }
        catch (Exception ex) { Log.Warn($"系统内存通知状态不可用：{ex.Message}"); return null; }
    }

    private void CancelWait()
    {
        _generation++;
        _wait?.Unregister(null);
        _wait = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cancel();
        _low?.Dispose();
        _high?.Dispose();
    }

    private sealed class ResourceNotification : WaitHandle
    {
        public ResourceNotification(SafeWaitHandle handle) => SafeWaitHandle = handle;
    }

    private static WaitHandle? Open(ResourceLevel kind)
    {
        try
        {
            var handle = CreateMemoryResourceNotification(kind);
            if (!handle.IsInvalid) return new ResourceNotification(handle);
            handle.Dispose();
        }
        catch (Exception ex) { Log.Warn($"系统内存通知不可用：{ex.Message}"); }
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeWaitHandle CreateMemoryResourceNotification(ResourceLevel kind);
}
