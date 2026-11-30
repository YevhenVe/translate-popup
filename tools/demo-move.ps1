# Dev helper: popup sliding back and forth (like a drag); grabs a burst of frames around it.
param([string]$Out = "$PSScriptRoot\..", [int]$Frames = 12)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System.Runtime.InteropServices;
public static class Dpi2 { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
"@
[Dpi2]::SetProcessDPIAware() | Out-Null
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
$at = [System.Windows.Forms.Cursor]::Position
$env:TP_DEMO_MOVE = "1"
$exe = Join-Path $PSScriptRoot "..\src\TranslatePopup\bin\Release\net10.0-windows10.0.22621.0\TranslatePopup.exe"
Start-Process $exe -ArgumentList @("--demo-result-fast", "`"GTA VI players are trying to get rid of Lucia\n\nA mod replacing Lucia with Mandy.`"")
Start-Sleep -Milliseconds 800
$x = [Math]::Max(0, $at.X - 100); $y = [Math]::Max(0, $at.Y - 450)
for ($i = 0; $i -lt $Frames; $i++) {
  $bmp = New-Object System.Drawing.Bitmap 800, 600
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($x, $y, 0, 0, $bmp.Size)
  $bmp.Save("$Out\move$i.png", [System.Drawing.Imaging.ImageFormat]::Png)
  $g.Dispose(); $bmp.Dispose()
  Start-Sleep -Milliseconds 23
}
Get-Process TranslatePopup -ErrorAction SilentlyContinue | Stop-Process -Force
"captured around $($at.X),$($at.Y)"
