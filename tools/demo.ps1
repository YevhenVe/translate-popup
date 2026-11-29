# Dev helper: restart the built app in --demo mode (translates a sample text at the pointer) and screenshot it.
param([string]$Text = "", [string]$Out = "$PSScriptRoot\..\screen.png")
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
$exe = Join-Path $PSScriptRoot "..\src\TranslatePopup\bin\Release\net10.0-windows10.0.22621.0\TranslatePopup.exe"
$demoArgs = @("--demo"); if ($Text) { $demoArgs += $Text }
Start-Process $exe -ArgumentList $demoArgs
Start-Sleep -Milliseconds 1500
& "$PSScriptRoot\screenshot.ps1" -Out $Out
