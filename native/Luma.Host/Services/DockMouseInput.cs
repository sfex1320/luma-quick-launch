using System.Runtime.InteropServices;
using System.Windows.Interop;
namespace Luma.Host.Services;

/// <summary>Temporary mouse-only raw input. Never suppresses legacy messages or registers a keyboard.</summary>
internal sealed class DockMouseInput : IDisposable
{
    private HwndSource? _source;
    private readonly Action<ushort> _onButtons;
    private bool _disposed;
    internal bool Registered { get; private set; }
    internal IntPtr Handle => _source?.Handle ?? IntPtr.Zero;
    internal DockMouseInput(Action<ushort> onButtons) => _onButtons = onButtons;
    internal void SetActive(bool active)
    {
        if (_disposed || active == Registered) return;
        if (active)
        {
            try
            {
                // Raw input has one target per process/device class: never replace another owner.
                if (Registrations().Any(d => d.UsagePage == 1 && d.Usage == 2))
                { Log.Warn("外部点击鼠标监听注册失败：鼠标已有进程内接收者"); return; }
                _source ??= CreateSource();
            }
            catch (Exception ex)
            { Log.Warn($"外部点击鼠标监听初始化失败：{ex.Message}"); return; }
        }
        var device = new Device { UsagePage = 1, Usage = 2, Flags = active ? 0x100u : 1u, Target = active ? Handle : IntPtr.Zero };
        if (!RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<Device>()))
        { Log.Warn($"外部点击鼠标监听{(active ? "注册" : "注销")}失败 error={Marshal.GetLastWin32Error()}"); return; }
        Registered = active;
    }
    private HwndSource CreateSource()
    {
        var source = new HwndSource(new HwndSourceParameters("Luma temporary mouse input") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        source.AddHook(OnMessage);
        return source;
    }
    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Leave handled=false: WPF/DefWindowProc performs foreground WM_INPUT cleanup.
        if (message == 0x00ff && Registered && TryReadButtons(lParam, out var flags) && (flags & 5) != 0)
            _onButtons(flags);
        return IntPtr.Zero;
    }
    internal static bool TryReadButtons(IntPtr input, out ushort flags)
    {
        uint capacity = MousePacket.Capacity;
        var copied = GetRawInputData(input, 0x10000003, out var packet, ref capacity, MousePacket.HeaderSize);
        return packet.TryGetButtons(copied, out flags);
    }

    // One aligned caller-owned buffer replaces the size query and heap allocation on every
    // WM_INPUT, including motion-only reports from high-polling-rate mice.
    [StructLayout(LayoutKind.Sequential, Size = MousePacket.Capacity)]
    internal struct MousePacket
    {
        internal const int Capacity = 1024;
        internal static readonly uint HeaderSize = (uint)(8 + IntPtr.Size * 2);
        internal uint Type, Size;
        private IntPtr _device, _wParam;
        private ushort _mouseFlags;
        internal uint Buttons;

        internal readonly bool TryGetButtons(uint copied, out ushort flags)
        {
            flags = 0;
            if (copied < HeaderSize + 24 || copied > Capacity || Type != 0 || Size != copied) return false;
            flags = (ushort)(Buttons & 0xffff);
            return true;
        }
    }
    internal static Device[] Registrations()
    {
        uint count = 0;
        var size = (uint)Marshal.SizeOf<Device>();
        if (GetRegisteredRawInputDevices(null, ref count, size) == uint.MaxValue) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var devices = new Device[count];
        if (count == 0) return devices;
        var read = GetRegisteredRawInputDevices(devices, ref count, size);
        if (read == uint.MaxValue) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return devices.Take((int)read).ToArray();
    }
    public void Dispose()
    {
        if (_disposed) return;
        SetActive(false);
        _disposed = true;
        _source?.RemoveHook(OnMessage);
        _source?.Dispose(); _source = null;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Device { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(Device[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRegisteredRawInputDevices([Out] Device[]? devices, ref uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputData(IntPtr input, uint command, out MousePacket data, ref uint size, uint headerSize);
}
