param([long]$CloseWindow=0,[string]$OwnedRoot)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$shell=New-Object -ComObject Shell.Application
$browsers=$shell.Windows()
$rows=@()
for($i=0;$i -lt $browsers.Count;$i++) {
    $browser=$browsers.Item($i)
    if([IO.Path]::GetFileName($browser.FullName) -ine 'explorer.exe'){continue}
    $window=[long]$browser.HWND
    $url=[string]$browser.LocationURL
    $path=if($url -and ([uri]$url).IsFile){([uri]$url).LocalPath}else{''}
    $root=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$window)
    $strips=$root.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'TabView'))
    $tabs=@()
    if($strips.Count -eq 1){
        $lists=$strips[0].FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'TabListView'))
        if($lists.Count -eq 1){
            $items=$lists[0].FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::TabItem))
            foreach($tab in $items){$pattern=$tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern);$tabs+=@{name=$tab.Current.Name;id=($tab.GetRuntimeId() -join ',');selected=$pattern.Current.IsSelected}}
        }
    }
    $rows+=@{window=$window;path=$path;tabs=$tabs}
}
if($CloseWindow){
    $tempBase=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    $owned=[IO.Path]::GetFullPath($OwnedRoot).TrimEnd('\')+'\'
    $ownRows=@($rows|Where-Object{$_.window -eq $CloseWindow})
    $ownedName=Split-Path $OwnedRoot -Leaf
    if(-not $owned.StartsWith($tempBase,[StringComparison]::OrdinalIgnoreCase) -or ($ownedName -notlike 'luma-explorer-tabs-*' -and $ownedName -notlike 'luma-native-smoke-*') -or -not ($ownRows|Where-Object{$_.path.StartsWith($owned,[StringComparison]::OrdinalIgnoreCase)}) -or ($ownRows|Where-Object{$_.path -and -not $_.path.StartsWith($owned,[StringComparison]::OrdinalIgnoreCase)})) {throw 'Refusing to close an Explorer outside the isolated test roots.'}
    Add-Type 'using System; using System.Runtime.InteropServices; public static class OwnedExplorerClose { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l); [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h); }'
    for($attempt=0;$attempt -lt 16 -and [OwnedExplorerClose]::IsWindow([IntPtr]$CloseWindow);$attempt++){
        # WM_CLOSE can close just the selected Win11 tab. Revalidate the entire
        # owned host each time before closing the next temporary tab.
        $current=$shell.Windows()
        for($i=0;$i -lt $current.Count;$i++){
            $b=$current.Item($i);if([long]$b.HWND -ne $CloseWindow){continue}
            $u=[string]$b.LocationURL
            if($u -and (-not ([uri]$u).IsFile -or -not ([uri]$u).LocalPath.StartsWith($owned,[StringComparison]::OrdinalIgnoreCase))){throw 'Owned Explorer now contains an unrelated tab; stopping cleanup.'}
        }
        if(-not [OwnedExplorerClose]::PostMessage([IntPtr]$CloseWindow,0x10,[IntPtr]::Zero,[IntPtr]::Zero) -and [OwnedExplorerClose]::IsWindow([IntPtr]$CloseWindow)){throw 'Unable to close the owned Explorer window.'}
        Start-Sleep -Milliseconds 100
    }
    if([OwnedExplorerClose]::IsWindow([IntPtr]$CloseWindow)){throw 'Owned Explorer did not close within the cleanup budget.'}
}
ConvertTo-Json -InputObject @($rows) -Depth 6 -Compress
