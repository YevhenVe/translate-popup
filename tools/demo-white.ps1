# Dev helper: a white (or -Color) window under the pinned demo popup, then a zoomed shot of the card's top-left corner.
param([string]$Color = "White", [string]$Out = "$PSScriptRoot\..")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System.Runtime.InteropServices;
public static class Dpi3 { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
"@
[Dpi3]::SetProcessDPIAware() | Out-Null
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
$at = [System.Windows.Forms.Cursor]::Position
$form = New-Object System.Windows.Forms.Form
$form.FormBorderStyle = "None"; $form.BackColor = [System.Drawing.Color]::FromName($Color); $form.StartPosition = "Manual"
$form.Location = New-Object System.Drawing.Point ($at.X - 200), ($at.Y - 500); $form.Size = New-Object System.Drawing.Size 1000, 1000
$form.TopMost = $true; $form.Show(); $form.TopMost = $false
[System.Windows.Forms.Application]::DoEvents()
$exe = Join-Path $PSScriptRoot "..\src\TranslatePopup\bin\Release\net10.0-windows10.0.22621.0\TranslatePopup.exe"
Start-Process $exe -ArgumentList @("--demo-result-fast", "`"Short text to check the corners.`"")
for ($i = 0; $i -lt 30; $i++) { Start-Sleep -Milliseconds 50; [System.Windows.Forms.Application]::DoEvents() }
& "$PSScriptRoot\screenshot.ps1" -Out "$Out\screen-white.png" -AtX $at.X -AtY $at.Y -Up 400 -W 800 -H 800
$form.Close()
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
