$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "app.ico"

Add-Type -AssemblyName System.Drawing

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

function New-ShieldPath([float]$x, [float]$y, [float]$w, [float]$h) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $pts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($x + $w * 0.50, $y),
        [System.Drawing.PointF]::new($x + $w * 0.93, $y + $h * 0.17),
        [System.Drawing.PointF]::new($x + $w * 0.93, $y + $h * 0.44),
        [System.Drawing.PointF]::new($x + $w * 0.50, $y + $h),
        [System.Drawing.PointF]::new($x + $w * 0.07, $y + $h * 0.44),
        [System.Drawing.PointF]::new($x + $w * 0.07, $y + $h * 0.17)
    )
    $p.AddPolygon($pts)
    return $p
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()

foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [Math]::Max(0.0, $s * 0.03)
    $bg = New-RoundedPath $pad $pad ($s - 2 * $pad) ($s - 2 * $pad) ($s * 0.22)
    $bgBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 21, 24, 32))
    $g.FillPath($bgBrush, $bg)

    $sx = $s * 0.15
    $sy = $s * 0.11
    $sw = $s * 0.70
    $sh = $s * 0.78

    $shield = New-ShieldPath $sx $sy $sw $sh
    $c1 = [System.Drawing.Color]::FromArgb(255, 104, 170, 255)
    $c2 = [System.Drawing.Color]::FromArgb(255, 47, 98, 214)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new(0, $sy),
        [System.Drawing.PointF]::new(0, ($sy + $sh)), $c1, $c2)
    $g.FillPath($grad, $shield)

    $bolt = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bpts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($sx + $sw * 0.56, $sy + $sh * 0.24),
        [System.Drawing.PointF]::new($sx + $sw * 0.31, $sy + $sh * 0.54),
        [System.Drawing.PointF]::new($sx + $sw * 0.47, $sy + $sh * 0.54),
        [System.Drawing.PointF]::new($sx + $sw * 0.41, $sy + $sh * 0.78),
        [System.Drawing.PointF]::new($sx + $sw * 0.70, $sy + $sh * 0.43),
        [System.Drawing.PointF]::new($sx + $sw * 0.54, $sy + $sh * 0.43)
    )
    $bolt.AddPolygon($bpts)
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillPath($white, $bolt)

    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $images += @{ Size = $s; Bytes = $ms.ToArray() }
    $ms.Dispose()
    $bmp.Dispose()
}

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter($fs)

$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$images.Count)

$offset = 6 + 16 * $images.Count

foreach ($img in $images) {
    $sz = [int]$img.Size
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$dim)
    $bw.Write([byte]$dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$img.Bytes.Length)
    $bw.Write([UInt32]$offset)
    $offset += $img.Bytes.Length
}

foreach ($img in $images) {
    $bw.Write([byte[]]$img.Bytes)
}

$bw.Close()
$fs.Close()

Write-Host "Icon written: $out"
