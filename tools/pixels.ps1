# Dev helper: prints the gray level of each pixel along a row, from X1 to X2.
param([string]$In, [int]$Y, [int]$X1, [int]$X2)
Add-Type -AssemblyName System.Drawing
$b = [System.Drawing.Bitmap]::FromFile($In)
$line = for ($x = $X1; $x -le $X2; $x++) { $c = $b.GetPixel($x, $Y); "{0}:{1}" -f $x, [int](($c.R + $c.G + $c.B) / 3) }
$line -join "  "
$b.Dispose()
