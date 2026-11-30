# Dev helper: tiles move*.png into one contact sheet (4 columns), scaled down.
param([string]$Dir = "$PSScriptRoot\..", [double]$Scale = 0.5)
Add-Type -AssemblyName System.Drawing
$files = Get-ChildItem "$Dir\move*.png" | Sort-Object { [int]($_.BaseName -replace '\D','') }
$first = [System.Drawing.Image]::FromFile($files[0].FullName)
$w = [int]($first.Width * $Scale); $h = [int]($first.Height * $Scale); $first.Dispose()
$cols = 4; $rows = [Math]::Ceiling($files.Count / $cols)
$sheet = New-Object System.Drawing.Bitmap ($w * $cols), ($h * $rows)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$i = 0
foreach ($f in $files) {
  $img = [System.Drawing.Image]::FromFile($f.FullName)
  $g.DrawImage($img, ($i % $cols) * $w, [Math]::Floor($i / $cols) * $h, $w, $h)
  $img.Dispose(); $i++
}
$sheet.Save("$Dir\sheet.png", [System.Drawing.Imaging.ImageFormat]::Png)
