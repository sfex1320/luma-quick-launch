using System.Diagnostics;

namespace Luma.Host.Desktop;

internal sealed class DesktopCommitRejectedException(string message,Exception? inner=null) : InvalidOperationException(message,inner);

internal static class DesktopObservationGuard
{
    internal static T Submit<T>(Func<T> prepare,Action beforeCommit,Action<T> nativeWrite)
    {
        T prepared;
        try{prepared=prepare();beforeCommit();}
        catch(Exception e){throw new DesktopCommitRejectedException(e.Message,e);}
        // Do not catch native exceptions here: after this boundary submission may be partial.
        nativeWrite(prepared);return prepared;
    }
    // Exactly two metadata-free observations, never a retry loop. The elapsed budget is checked
    // after native calls return; it is not a promise to interrupt an individual COM call.
    internal static DesktopScene ReadStable(Func<DesktopScene> readGeometry, Func<uint>? inputEpoch = null)
    {
        var timer=Stopwatch.StartNew();
        var epoch=inputEpoch?.Invoke();
        var first=readGeometry(); DesktopSceneChecks.Validate(first);
        if(timer.ElapsedMilliseconds>1500)throw new InvalidOperationException("桌面最终观察超出安全时间预算，未提交更改。");
        var second=readGeometry(); DesktopSceneChecks.Validate(second);
        if(timer.ElapsedMilliseconds>1500 || !DesktopSceneChecks.Same(first,second) || epoch!=inputEpoch?.Invoke())
            throw new InvalidOperationException("桌面最终观察期间发生变化或超出时间预算，未提交更改。");
        return second;
    }
}
