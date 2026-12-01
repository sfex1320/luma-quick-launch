# Only for an explicitly approved short foreground test, never production activation.
param([Parameter(Mandatory=$true)][long]$WindowHandle,[Parameter(Mandatory=$true)][string]$OwnedRoot)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$tempBase=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
$owned=[IO.Path]::GetFullPath($OwnedRoot).TrimEnd('\')+'\'
if(-not $owned.StartsWith($tempBase,[StringComparison]::OrdinalIgnoreCase) -or (Split-Path $OwnedRoot -Leaf) -notlike 'luma-explorer-tabs-*'){throw 'Invalid owned Explorer root.'}
$shell=New-Object -ComObject Shell.Application
$all=$shell.Windows();$found=$false
for($i=0;$i -lt $all.Count;$i++){$b=$all.Item($i);if([long]$b.HWND -ne $WindowHandle){continue};$u=[uri]$b.LocationURL;if(-not $u.IsFile -or -not $u.LocalPath.StartsWith($owned,[StringComparison]::OrdinalIgnoreCase)){throw 'Explorer contains an unrelated tab.'};$found=$true}
if(-not $found){throw 'Owned Explorer identity missing.'}
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class OwnedExplorerFocus {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
 [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
 [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a,uint b,bool attach);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
}
'@
for($key=1;$key -le 254;$key++){if(([int][OwnedExplorerFocus]::GetAsyncKeyState($key) -band 0x8000) -ne 0){throw 'A key or mouse button is held; stopping the approved focus test.'}}
$before=[OwnedExplorerFocus]::GetForegroundWindow();[uint32]$pidForFocus=0
$foregroundThread=[OwnedExplorerFocus]::GetWindowThreadProcessId($before,[ref]$pidForFocus)
$targetThread=[OwnedExplorerFocus]::GetWindowThreadProcessId([IntPtr]$WindowHandle,[ref]$pidForFocus)
$currentThread=[OwnedExplorerFocus]::GetCurrentThreadId()
$attached=@()
$activation=$false
try{
    if([OwnedExplorerFocus]::GetForegroundWindow() -ne $before){throw 'Foreground changed; stopping the approved focus test.'}
    foreach($thread in @($foregroundThread,$targetThread)|Select-Object -Unique){
        if($thread -eq $currentThread){continue}
        if(-not [OwnedExplorerFocus]::AttachThreadInput($currentThread,$thread,$true)){throw 'Cannot establish approved temporary focus scope.'}
        $attached+= $thread
    }
    $activation=[OwnedExplorerFocus]::SetForegroundWindow([IntPtr]$WindowHandle)
}finally{foreach($thread in $attached){[void][OwnedExplorerFocus]::AttachThreadInput($currentThread,$thread,$false)}}
# SetForegroundWindow can post activation across queues; inspect the settled
# foreground without injecting any input or changing Windows focus settings.
for($attempt=0;$attempt -lt 10 -and [OwnedExplorerFocus]::GetForegroundWindow().ToInt64() -ne $WindowHandle;$attempt++){Start-Sleep -Milliseconds 20}
if([OwnedExplorerFocus]::GetForegroundWindow().ToInt64() -ne $WindowHandle){throw "Windows denied focus for the owned test window (activation=$activation, before=$before, currentThread=$currentThread, foregroundThread=$foregroundThread, targetThread=$targetThread)."}
@{before=$before.ToInt64();after=$WindowHandle;physicalInputInjected=$false;onlyTemporaryOwnedWindow=$true;activation=$activation} | ConvertTo-Json -Compress
