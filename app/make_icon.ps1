# Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
# Draws the BrainUp icon (an amber lightning bolt on a dark background): app\logo.png and app\BrainUp.ico.
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$Size) {
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    $k = $Size / 256.0
    $r = 58 * $k; $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90); $path.AddArc($Size - 2 * $r - 1, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($Size - 2 * $r - 1, $Size - 2 * $r - 1, 2 * $r, 2 * $r, 0, 90); $path.AddArc(0, $Size - 2 * $r - 1, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0x1C, 0x16, 0x12))), $path)
    $pts = @(@(152, 26), @(66, 142), @(120, 142), @(100, 230), @(192, 108), @(138, 108), @(166, 26)) |
        ForEach-Object { New-Object System.Drawing.PointF ($_[0] * $k), ($_[1] * $k) }
    $g.FillPolygon((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 0xF0, 0xB2, 0x4A))), [System.Drawing.PointF[]]$pts)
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
'Icon created'
