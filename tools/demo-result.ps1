# Dev helper: show a fixed multi-paragraph "translation" (no Google), pinned, and take timed screenshots.
param([string]$Out = "$PSScriptRoot\..")
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
$exe = Join-Path $PSScriptRoot "..\src\TranslatePopup\bin\Release\net10.0-windows10.0.22621.0\TranslatePopup.exe"
$text = "GTA VI players are trying to get rid of Lucia\n\nA mod replacing Lucia with Mandy in the PC version will become the most popular mod. One more sentence so the text is long enough to wrap onto several lines."
if ($args -contains "-long") { $text = (1..14 | ForEach-Object { "Paragraph $_. A mod replacing Lucia with Mandy in the PC version will become the most popular mod of the year." }) -join "\n\n" }
$mode = if ($args -contains "-fast") { "--demo-result-fast" } else { "--demo-result" }
Add-Type -AssemblyName System.Windows.Forms
$at = [System.Windows.Forms.Cursor]::Position
Start-Process $exe -ArgumentList @($mode, "`"$text`"")
Start-Sleep -Milliseconds 300; & "$PSScriptRoot\screenshot.ps1" -Out "$Out\screen1.png" -Up 250 -H 600 -AtX $at.X -AtY $at.Y
Start-Sleep -Milliseconds 650; & "$PSScriptRoot\screenshot.ps1" -Out "$Out\screen2.png" -Up 250 -H 600 -AtX $at.X -AtY $at.Y
Start-Sleep -Milliseconds 1500; & "$PSScriptRoot\screenshot.ps1" -Out "$Out\screen3.png" -Up 250 -H 600 -AtX $at.X -AtY $at.Y
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
