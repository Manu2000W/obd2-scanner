param([string]$Out = "$PSScriptRoot\..\src\app.ico")
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = [single]($size * 0.18)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $w = [single]($size - 1)
    $path.AddArc(0, 0, $r * 2, $r * 2, 180, 90)
    $path.AddArc($w - $r * 2, 0, $r * 2, $r * 2, 270, 90)
    $path.AddArc($w - $r * 2, $w - $r * 2, $r * 2, $r * 2, 0, 90)
    $path.AddArc(0, $w - $r * 2, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point 0, $size), ([System.Drawing.Color]::FromArgb(0, 132, 230)), ([System.Drawing.Color]::FromArgb(0, 70, 150))
    $g.FillPath($brush, $path)

    # OBD-stekker (trapezium) met pinnen
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single]([Math]::Max(1, $size * 0.06)))
    $pts = @(
        (New-Object System.Drawing.PointF ($size * 0.16), ($size * 0.30)),
        (New-Object System.Drawing.PointF ($size * 0.84), ($size * 0.30)),
        (New-Object System.Drawing.PointF ($size * 0.74), ($size * 0.70)),
        (New-Object System.Drawing.PointF ($size * 0.26), ($size * 0.70))
    )
    $g.DrawPolygon($pen, $pts)
    $dot = [single]([Math]::Max(1, $size * 0.065))
    foreach ($row in 0, 1) {
        $y = $size * (0.42 + 0.16 * $row)
        $n = 4
        for ($i = 0; $i -lt $n; $i++) {
            $x0 = $size * (0.30 + 0.02 * $row)
            $x1 = $size * (0.70 - 0.02 * $row)
            $x = $x0 + ($x1 - $x0) * $i / ($n - 1)
            $g.FillEllipse([System.Drawing.Brushes]::White, [single]($x - $dot / 2), [single]($y - $dot / 2), $dot, $dot)
        }
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($s in $sizes) { , (New-IconPng $s) }

$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$len); $bw.Write([uint32]$offset)
    $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Close()
Write-Output "Icoon gemaakt: $Out"
