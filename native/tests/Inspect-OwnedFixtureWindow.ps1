param([Parameter(Mandatory=$true)][string]$FixturePath,[int]$FixtureProcessId,[long]$WindowHandle,[switch]$CloseOwned,[ValidateSet('restore','minimize')][string]$State)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
if(-not ('OwnedFixtureProbe' -as [type])){Add-Type -TypeDefinition @'
using System;using System.Text;using System.Runtime.InteropServices;using System.Collections.Generic;
public static class OwnedFixtureProbe {
 public delegate bool EnumProc(IntPtr window,IntPtr data);
 [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback,IntPtr data);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window,StringBuilder text,int count);
 [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
 [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int command);
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
 public static bool Matches(IntPtr window,uint expected) {
  uint pid;GetWindowThreadProcessId(window,out pid);var cls=new StringBuilder(256);GetClassName(window,cls,256);
  return pid==expected&&IsWindow(window)&&cls.ToString()=="LumaTaskbarLaunchFixture";
 }
 public static long[] Windows(uint pid) {var found=new List<long>();EnumWindows((h,d)=>{if(Matches(h,pid))found.Add(h.ToInt64());return true;},IntPtr.Zero);return found.ToArray();}
}
'@
}
$resolved=[IO.Path]::GetFullPath($FixturePath)
if($FixtureProcessId -le 0){
 $processes=@(Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($resolved)) -ErrorAction SilentlyContinue | Where-Object {$_.Path -and [string]::Equals([IO.Path]::GetFullPath($_.Path),$resolved,[StringComparison]::OrdinalIgnoreCase)})
 if($CloseOwned){foreach($ownedProcess in $processes){& $PSCommandPath -FixturePath $resolved -FixtureProcessId $ownedProcess.Id -CloseOwned};return}
 if($processes.Count -ne 1){throw 'Expected one live exact owned fixture process.'}
 $FixtureProcessId=$processes[0].Id
}
$process=Get-Process -Id $FixtureProcessId -ErrorAction Stop
if(-not $process.Path -or -not [string]::Equals([IO.Path]::GetFullPath($process.Path),$resolved,[StringComparison]::OrdinalIgnoreCase)){throw 'Exact owned fixture executable mismatch.'}
if($WindowHandle -le 0){$windows=@([OwnedFixtureProbe]::Windows($FixtureProcessId));if($windows.Count -ne 1){throw 'Expected one exact owned fixture window.'};$WindowHandle=$windows[0]}
$window=[IntPtr]$WindowHandle
if(-not [OwnedFixtureProbe]::Matches($window,$FixtureProcessId)){throw 'Exact owned fixture HWND/PID/class changed.'}
if($State){if($CloseOwned){throw 'State transition and cleanup cannot be combined.'};[void][OwnedFixtureProbe]::ShowWindow($window, $(if($State -eq 'restore'){4}else{7}))}
$result=[pscustomobject]@{atUtc=[DateTime]::UtcNow.ToString('o');pid=$FixtureProcessId;hwnd=$WindowHandle;iconic=[OwnedFixtureProbe]::IsIconic($window);visible=[OwnedFixtureProbe]::IsWindowVisible($window);foreground=[OwnedFixtureProbe]::GetForegroundWindow().ToInt64();physicalInputInjected=$false}
if($CloseOwned){if(-not [OwnedFixtureProbe]::PostMessage($window,0x10,[IntPtr]::Zero,[IntPtr]::Zero)){throw 'Owned fixture close post failed.'}}
$result|ConvertTo-Json -Compress
