$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "app.ico"

Add-Type -AssemblyName System.Drawing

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
    # Render the ORBIT symbol at 4x resolution; no wordmark at shortcut sizes.
    $canvas = [System.Drawing.Bitmap]::new($s * 4, $s * 4, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($canvas)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform(($s * 4 / 256.0), ($s * 4 / 256.0))

    $sphereBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.PointF]::new(40, 20), [System.Drawing.PointF]::new(210, 240),
        [System.Drawing.Color]::FromArgb(255, 51, 42, 91), [System.Drawing.Color]::FromArgb(255, 11, 17, 29))
    $g.FillEllipse($sphereBrush, 24, 24, 208, 208)
    $stroke = [float][Math]::Max(4.0, 224.0 / $s)
    $rim = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(255, 151, 115, 245), $stroke)
    $g.DrawEllipse($rim, 24, 24, 208, 208)

    foreach ($orbit in @(
        @{ Angle = -46; Color = [System.Drawing.Color]::FromArgb(255, 99, 218, 241) },
        @{ Angle = 46; Color = [System.Drawing.Color]::FromArgb(255, 80, 218, 179) }
    )) {
        $state = $g.Save()
        $g.TranslateTransform(128, 128)
        $g.RotateTransform($orbit.Angle)
        $pen = [System.Drawing.Pen]::new($orbit.Color, $stroke)
        $g.DrawEllipse($pen, -48, -122, 96, 244)
        $pen.Dispose()
        $g.Restore($state)
    }

    # Split shield from the existing brand mark, with a dark inset and clear seam.
    $shield = New-ShieldPath 77 80 102 112
    $white = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 242, 248, 255))
    $cyan = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 92, 218, 242))
    $dark = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 14, 21, 34))
    $g.FillPath($white, $shield)
    $state = $g.Save()
    $g.SetClip([System.Drawing.Rectangle]::new(128, 75, 60, 125))
    $g.FillPath($cyan, $shield)
    $g.Restore($state)
    $inset = New-ShieldPath 89 94 78 79
    $g.FillPath($dark, $inset)
    $core = New-ShieldPath 99 103 58 56
    $g.FillPath($white, $core)
    $state = $g.Save()
    $g.SetClip([System.Drawing.Rectangle]::new(128, 75, 60, 125))
    $g.FillPath($cyan, $core)
    $g.Restore($state)
    $g.FillRectangle($dark, 124, 77, 8, 118)

    foreach ($resource in @($sphereBrush, $rim, $shield, $inset, $core, $white, $cyan, $dark)) { $resource.Dispose() }
    $g.Dispose()
    $bmp = [System.Drawing.Bitmap]::new($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $scaled = [System.Drawing.Graphics]::FromImage($bmp)
    $scaled.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $scaled.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $scaled.DrawImage($canvas, [System.Drawing.Rectangle]::new(0, 0, $s, $s), 0, 0, $canvas.Width, $canvas.Height, [System.Drawing.GraphicsUnit]::Pixel)
    $scaled.Dispose()
    $canvas.Dispose()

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
