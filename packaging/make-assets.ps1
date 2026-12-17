<#
  Draws Quay's (placeholder, original) logo and writes the Store tile images plus a multi-size app icon.
  Re-run after changing the design:  powershell -File packaging\make-assets.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot 'Assets'
$iconOut = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Quay\Quay.ico'
New-Item -ItemType Directory -Force $assets | Out-Null

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Draws the mark into a square of side $s at ($ox, $oy).
function Draw-Mark($g, [float]$ox, [float]$oy, [float]$s, [bool]$withBackground) {
    if ($withBackground) {
        $bg = New-RoundedPath ($ox + $s * 0.04) ($oy + $s * 0.04) ($s * 0.92) ($s * 0.92) ($s * 0.22)
        $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.PointF($ox, $oy)), (New-Object System.Drawing.PointF(($ox + $s), ($oy + $s))),
            [System.Drawing.Color]::FromArgb(255, 67, 56, 202), [System.Drawing.Color]::FromArgb(255, 20, 184, 166))
        $g.FillPath($grad, $bg)
    }
    # The quay: a glassy platform with three app tiles resting on it.
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 255, 255, 255))
    $glass = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(110, 255, 255, 255))
    $bar = New-RoundedPath ($ox + $s * 0.17) ($oy + $s * 0.60) ($s * 0.66) ($s * 0.17) ($s * 0.07)
    $g.FillPath($glass, $bar)
    $tile = $s * 0.15; $gap = $s * 0.045
    $left = $ox + ($s - (3 * $tile + 2 * $gap)) / 2
    for ($i = 0; $i -lt 3; $i++) {
        $lift = if ($i -eq 1) { $s * 0.07 } else { 0 }   # the middle tile is "magnified"
        $size = if ($i -eq 1) { $tile * 1.25 } else { $tile }
        $x = $left + $i * ($tile + $gap) - ($size - $tile) / 2
        $y = $oy + $s * 0.665 - $size - $lift
        $t = New-RoundedPath $x $y $size $size ($size * 0.26)
        $g.FillPath($white, $t)
    }
}

function New-Canvas([int]$w, [int]$h) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    return @($bmp, $g)
}

function Save-Square([string]$name, [int]$size, [float]$markScale = 1.0) {
    $bmp, $g = New-Canvas $size $size
    $m = $size * $markScale
    Draw-Mark $g (($size - $m) / 2) (($size - $m) / 2) $m $true
    $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

Save-Square 'Square44x44Logo.png' 44
Save-Square 'StoreLogo.png' 50
Save-Square 'Square150x150Logo.png' 150 0.66

$bmp, $g = New-Canvas 310 150
Draw-Mark $g 105 25 100 $true
$bmp.Save((Join-Path $assets 'Wide310x150Logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()

# Multi-size .ico with PNG-compressed entries (supported since Windows Vista).
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $bmp, $g = New-Canvas $s $s
    Draw-Mark $g 0 0 $s $true
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}
$fs = [System.IO.File]::Create($iconOut)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()

Get-ChildItem $assets | Select-Object Name, Length
Get-Item $iconOut | Select-Object Name, Length
