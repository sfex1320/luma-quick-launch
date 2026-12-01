# Inert WinExe: no window, COM, Shell, document changes, or user input.
param([Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
Add-Type -OutputAssembly $OutputPath -OutputType WindowsApplication -TypeDefinition @'
using System;
using System.IO;
public static class LumaActionFixture {
 [STAThread] public static void Main(string[] args) {
  File.AppendAllText(Environment.GetEnvironmentVariable("LUMA_ACTION_FIXTURE_LOG"), DateTime.UtcNow.Ticks + "|" + string.Join("|", args) + Environment.NewLine);
 }
}
'@
