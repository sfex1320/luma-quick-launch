param([string]$Mode = 'guard')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
Add-Type 'using System.Runtime.InteropServices; public static class ClipboardSequence { [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber(); }'
if ($Mode -eq 'sequence') { [ClipboardSequence]::GetClipboardSequenceNumber(); exit }
# Keep the user's original clipboard in memory, never in the test evidence.
$original = [Windows.Clipboard]::GetDataObject()
[Console]::WriteLine('ready')
$expected = [Console]::ReadLine()
if ($expected -match '^\d+$' -and [ClipboardSequence]::GetClipboardSequenceNumber() -eq [uint32]$expected) {
    if ($null -eq $original) { [Windows.Clipboard]::Clear() }
    else { [Windows.Clipboard]::SetDataObject($original, $true) }
    [Console]::WriteLine('restored')
} else { [Console]::WriteLine('changed-by-user-preserved') }
