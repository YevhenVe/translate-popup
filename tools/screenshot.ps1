# Captures the area around the mouse pointer (where the popup appears) to a PNG. Dev helper.
param([string]$Out = "$PSScriptRoot\..\screen.png", [int]$W = 900, [int]$H = 600, [int]$Up = 150, [int]$AtX = -1, [int]$AtY = -1)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System.Runtime.InteropServices;
public static class Dpi { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }
"@
[Dpi]::SetProcessDPIAware() | Out-Null
$p = [System.Windows.Forms.Cursor]::Position
if ($AtX -ge 0) { $p = New-Object System.Drawing.Point $AtX, $AtY }
$x = [Math]::Max(0, $p.X - 150); $y = [Math]::Max(0, $p.Y - $Up)
$bmp = New-Object System.Drawing.Bitmap $W, $H
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($x, $y, 0, 0, $bmp.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
"cursor $($p.X),$($p.Y)"
