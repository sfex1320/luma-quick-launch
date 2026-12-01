# Finite read-only samples for an explicitly approved Explorer scenario.
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class ExplorerInputSample {
 [StructLayout(LayoutKind.Sequential)] public struct Point { public int X,Y; }
 [StructLayout(LayoutKind.Sequential)] public struct Input { public uint Size,Tick; }
 [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
 [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref Input p);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@
$point=[ExplorerInputSample+Point]::new();$input=[ExplorerInputSample+Input]::new();$input.Size=[Runtime.InteropServices.Marshal]::SizeOf($input)
$pointOk=[ExplorerInputSample]::GetCursorPos([ref]$point);$inputOk=[ExplorerInputSample]::GetLastInputInfo([ref]$input)
@{atUtc=[DateTime]::UtcNow.ToString('o');sampled=($pointOk -and $inputOk);x=$point.X;y=$point.Y;tick=$input.Tick;foreground=[ExplorerInputSample]::GetForegroundWindow().ToInt64()}|ConvertTo-Json -Compress
