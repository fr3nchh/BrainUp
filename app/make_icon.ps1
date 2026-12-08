# Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
# Builds the BrainUp icon (the digit-brain, rounded corners) from app\brain-logo.png: app\logo.png and app\BrainUp.ico.
# brain-logo.png is a square snapshot of the app's 3D digit-brain (BrainUp.exe --brainshot, then center-cropped).
Add-Type -AssemblyName System.Drawing

$srcImg = [System.Drawing.Image]::FromFile("$PSScriptRoot\brain-logo.png")

function New-IconPng([int]$Size) {
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.Clear([System.Drawing.Color]::Transparent)
    $k = $Size / 256.0
    $r = 58 * $k; $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90); $path.AddArc($Size - 2 * $r - 1, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($Size - 2 * $r - 1, $Size - 2 * $r - 1, 2 * $r, 2 * $r, 0, 90); $path.AddArc(0, $Size - 2 * $r - 1, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $g.SetClip($path)
    $g.DrawImage($srcImg, 0, 0, $Size, $Size)   # digit-brain fills the rounded square (its dark background shows in the corners)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}

[IO.File]::WriteAllBytes("$PSScriptRoot\logo.png", (New-IconPng 256))

# .ico with PNG images inside (format accepted since Windows Vista)
$sizes = 256, 48, 32, 24, 16
$pngs = $sizes | ForEach-Object { , (New-IconPng $_) }
$ms = New-Object System.IO.MemoryStream; $w = New-Object System.IO.BinaryWriter $ms
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i] % 256
    $w.Write([byte]$s); $w.Write([byte]$s); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush(); [IO.File]::WriteAllBytes("$PSScriptRoot\BrainUp.ico", $ms.ToArray())
$srcImg.Dispose()
'Icon created'
