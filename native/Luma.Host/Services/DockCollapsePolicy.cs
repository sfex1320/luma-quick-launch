namespace Luma.Host.Services;
internal sealed class DockCollapsePolicy
{
    private long? _leftAt;
    internal void Reset() => _leftAt = null;
    internal bool ObserveLeave(long now, int delay, bool eligible)
    {
        if (!eligible) { Reset(); return false; }
        _leftAt ??= now;
        return now - _leftAt.Value >= delay;
    }
    internal static bool OutsideClick(bool enabled, bool visible, bool inside, bool protectedInteraction, ushort flags) =>
        enabled && visible && !inside && !protectedInteraction && (flags & 0x0005) != 0;
    internal static bool TimedEnabled(bool autoHide, string mode) => autoHide && mode != "click";
}
