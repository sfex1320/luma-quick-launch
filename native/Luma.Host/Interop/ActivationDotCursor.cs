using System.Runtime.InteropServices;
namespace Luma.Host.Interop;

internal sealed class ActivationDotCursor : IDisposable
{
    public IntPtr Handle { get; }
    public ActivationDotCursor()
    {
        // Transparent outside a 6px black circle with a white outline; hotspot at its centre.
        var andMask = Enumerable.Repeat((byte)255,128).ToArray(); var xorMask = new byte[128];
        for(var y=0;y<32;y++) for(var x=0;x<32;x++) {
            var radius=(x-16)*(x-16)+(y-16)*(y-16);
            if(radius>16) continue;
            var index=y*4+x/8; var bit=(byte)(0x80>>(x%8));
            andMask[index]&=(byte)~bit;
            if(radius>6) xorMask[index]|=bit;
        }
        Handle=CreateCursor(IntPtr.Zero,16,16,32,32,andMask,xorMask);
        if(Handle==IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Apply()=>SetCursor(Handle);
    public void Dispose()=>DestroyCursor(Handle);
    [DllImport("user32.dll",SetLastError=true)] private static extern IntPtr CreateCursor(IntPtr instance,int x,int y,int width,int height,byte[] andMask,byte[] xorMask);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] private static extern bool DestroyCursor(IntPtr cursor);
}
