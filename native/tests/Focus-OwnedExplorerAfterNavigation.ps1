# Opt-in test: minimize only the owned Explorer after navigation is committed.
param([Parameter(Mandatory=$true)][long]$WindowHandle,[Parameter(Mandatory=$true)][long]$NavigatingWindow,[Parameter(Mandatory=$true)][string]$OwnedRoot)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$tempBase=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
$owned=[IO.Path]::GetFullPath($OwnedRoot).TrimEnd('\')+'\'
if(-not $owned.StartsWith($tempBase,[StringComparison]::OrdinalIgnoreCase) -or (Split-Path $OwnedRoot -Leaf) -notlike 'luma-explorer-tabs-*'){throw 'Invalid owned Explorer root.'}
$shell=New-Object -ComObject Shell.Application
function Assert-Owned([long]$handle) {
    $all=$shell.Windows();$found=$false
    for($i=0;$i -lt $all.Count;$i++) {
        $b=$all.Item($i);if([long]$b.HWND -ne $handle){continue}
        $url=[string]$b.LocationURL
        if($url -and (-not ([uri]$url).IsFile -or -not ([uri]$url).LocalPath.StartsWith($owned,[StringComparison]::OrdinalIgnoreCase))){throw 'Explorer contains an unrelated tab.'}
        if($url){$found=$true}
    }
    if(-not $found){throw 'Owned Explorer identity missing.'}
}
Assert-Owned $WindowHandle
Assert-Owned $NavigatingWindow
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class OwnedPostNavigationFocus {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr h,int command);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
 [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
}
'@
$log=Join-Path $OwnedRoot ('logs\host-'+[DateTime]::Now.ToString('yyyyMMdd')+'.log')
$marker='Explorer new-tab stage=navigation-committed hwnd=0x'+$NavigatingWindow.ToString('X')+' '
$baseline=[IO.File]::ReadAllText($log).Length
[IO.File]::WriteAllText((Join-Path $OwnedRoot 'focus-ready'),[DateTime]::UtcNow.ToString('o'))
$watch=[Diagnostics.Stopwatch]::StartNew();$matched=$false
while($watch.ElapsedMilliseconds -lt 10000) {
    $text=[IO.File]::ReadAllText($log)
    if($text.Length -ge $baseline -and $text.Substring($baseline).Contains($marker)){$matched=$true;break}
    Start-Sleep -Milliseconds 5
}
if(-not $matched){throw 'No committed navigation observed; window left unchanged.'}
$before=[OwnedPostNavigationFocus]::GetForegroundWindow()
if($before.ToInt64() -ne $NavigatingWindow){throw 'Foreground changed independently; stopping the owned focus test.'}
for($key=1;$key -le 254;$key++){if(([int][OwnedPostNavigationFocus]::GetAsyncKeyState($key) -band 0x8000) -ne 0){throw 'Input held; stopping the owned focus test.'}}
Assert-Owned $NavigatingWindow
if([OwnedPostNavigationFocus]::GetForegroundWindow() -ne $before){throw 'Foreground changed; stopping the owned background test.'}
[void][OwnedPostNavigationFocus]::ShowWindowAsync([IntPtr]$NavigatingWindow,6)
$atUtc=$null
$lastAfter=0L
$stable=0
for($attempt=0;$attempt -lt 30;$attempt++) {
    $current=[OwnedPostNavigationFocus]::GetForegroundWindow().ToInt64()
    if([OwnedPostNavigationFocus]::IsIconic([IntPtr]$NavigatingWindow) -and $current -ne $NavigatingWindow){
        if(-not $atUtc){$atUtc=[DateTime]::UtcNow.ToString('o')}
        # Windows can briefly report HWND 0 while transferring foreground after
        # minimizing. Record minimization immediately, but sample the settled
        # nonzero owner before comparing with the later read-only input sample.
        if($current -ne 0 -and $current -eq $lastAfter){$stable++}else{$stable=0}
        $lastAfter=$current
        if($stable -ge 2){break}
    }
    Start-Sleep -Milliseconds 5
}
$after=[OwnedPostNavigationFocus]::GetForegroundWindow().ToInt64()
if(-not [OwnedPostNavigationFocus]::IsIconic([IntPtr]$NavigatingWindow) -or $after -eq 0 -or $after -eq $NavigatingWindow -or $stable -lt 2){throw 'Owned window did not minimize with a settled foreground.'}
@{atUtc=$atUtc;before=$before.ToInt64();after=$after;minimizedWindow=$NavigatingWindow;trigger='navigation-committed';physicalInputInjected=$false;onlyTemporaryOwnedWindow=$true} | ConvertTo-Json -Compress
