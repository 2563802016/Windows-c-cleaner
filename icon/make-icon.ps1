#Requires -Version 5.1
<#
    Build CleanC.ico and docs/icon.png from pure GDI+ vector geometry.

    No external fonts or third-party tools required.
    Renders a stylish emerald-mint gradient squircle with a crisp geometric
    sweeping brush and mint sparkle emblem across 9 standard Windows icon sizes
    (16 to 256 px), packed as uncompressed 32bpp DIB entries in a single .ico.

    Usage:
        powershell -NoProfile -ExecutionPolicy Bypass -File icon\make-icon.ps1 -Preview
#>
param(
    [string]$Out     = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\CleanC.ico'),
    [string]$PngOut  = (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\icon.png'),
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$here = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }

# ---- Stylish Botanical Emerald -> Deep Forest Palette ----
$colTopLeft  = [System.Drawing.Color]::FromArgb(255, 20, 209, 142)   # #14D18E vibrant mint-jade
$colMid      = [System.Drawing.Color]::FromArgb(255,  5, 150, 105)   # #059669 rich emerald
$colBotRight = [System.Drawing.Color]::FromArgb(255,  6,  78,  59)   # #064E3B deep forest
$colWhite    = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
$colMint     = [System.Drawing.Color]::FromArgb(255, 167, 243, 208)  # #A7F3D0 soft mint accent
$colShadow   = [System.Drawing.Color]::FromArgb(42,   2,  44,  34)   # subtle emblem shadow

function New-RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $gp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    if ($d -le 0.5) {
        $gp.AddRectangle((New-Object System.Drawing.RectangleF $x, $y, $w, $h))
        return $gp
    }
    $gp.AddArc($x, $y, $d, $d, 180, 90)
    $gp.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $gp.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $gp.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $gp.CloseFigure()
    return $gp
}

function Add-Sparkle([System.Drawing.Drawing2D.GraphicsPath]$gp, [float]$cx, [float]$cy, [float]$outerR, [float]$innerR) {
    $pts = @(
        [System.Drawing.PointF]::new($cx, $cy - $outerR),
        [System.Drawing.PointF]::new($cx + $innerR, $cy - $innerR),
        [System.Drawing.PointF]::new($cx + $outerR, $cy),
        [System.Drawing.PointF]::new($cx + $innerR, $cy + $innerR),
        [System.Drawing.PointF]::new($cx, $cy + $outerR),
        [System.Drawing.PointF]::new($cx - $innerR, $cy + $innerR),
        [System.Drawing.PointF]::new($cx - $outerR, $cy),
        [System.Drawing.PointF]::new($cx - $innerR, $cy - $innerR)
    )
    $gp.AddClosedCurve($pts, 0.12)
}

function New-Tile([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = if ($size -ge 48) { $size * 0.04 } else { 0.0 }
    $box = $size - (2 * $pad)
    $r   = $box * 0.23
    $bg  = New-RoundedRect $pad $pad $box $box $r

    # 3-stop diagonal emerald gradient
    $gradRect = New-Object System.Drawing.RectangleF $pad, $pad, $box, $box
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $gradRect, $colTopLeft, $colBotRight, 45.0
    $cb = New-Object System.Drawing.Drawing2D.ColorBlend 3
    $cb.Colors    = @($colTopLeft, $colMid, $colBotRight)
    $cb.Positions = @(0.0, 0.52, 1.0)
    $bgBrush.InterpolationColors = $cb
    $g.FillPath($bgBrush, $bg)
    $bgBrush.Dispose()

    # Soft diagonal top-left specular sheen (no hard horizontal edge)
    $g.SetClip($bg)
    $hiRect = New-Object System.Drawing.RectangleF $pad, $pad, $box, $box
    $hiBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $hiRect, ([System.Drawing.Color]::White), ([System.Drawing.Color]::Transparent), 45.0
    $hcb = New-Object System.Drawing.Drawing2D.ColorBlend 3
    $hcb.Colors    = @(
        [System.Drawing.Color]::FromArgb(72, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(14, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(0,  255, 255, 255)
    )
    $hcb.Positions = @(0.0, 0.42, 1.0)
    $hiBrush.InterpolationColors = $hcb
    $g.FillPath($hiBrush, $bg)
    $hiBrush.Dispose()

    # Subtle bottom-left ambient mint glow circle
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse([float]($pad - $box * 0.15), [float]($pad + $box * 0.48), [float]($box * 0.8), [float]($box * 0.8))
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush $glowPath
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(45, 110, 231, 183)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 110, 231, 183))
    $g.FillPath($pgb, $glowPath)
    $pgb.Dispose(); $glowPath.Dispose()

    # Scale helper from 0..100 design grid into tile box
    $u = $box / 100.0
    $ox = $pad
    $oy = $pad

    # ---- Emblem: Geometric Sweeping Brush (tilted -34 deg around center) + Mint Sparkles ----
    # Design in local broom coords before rotation around (50, 52)
    $handlePath = New-RoundedRect ($ox + 45.5 * $u) ($oy + 12.0 * $u) (9.0 * $u) (30.0 * $u) (4.5 * $u)
    $collarPath = New-RoundedRect ($ox + 35.0 * $u) ($oy + 38.0 * $u) (30.0 * $u) (9.5 * $u) (4.2 * $u)

    # Flared sweep head polygon with smooth rounded bottom corners
    $headPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $hx1 = $ox + 34.0 * $u; $hx2 = $ox + 66.0 * $u
    $bx1 = $ox + 22.0 * $u; $bx2 = $ox + 78.0 * $u
    $hyTop = $oy + 49.0 * $u; $hyBot = $oy + 79.0 * $u
    $headPts = @(
        [System.Drawing.PointF]::new($hx1, $hyTop),
        [System.Drawing.PointF]::new($hx2, $hyTop),
        [System.Drawing.PointF]::new($bx2, $hyBot - 4 * $u),
        [System.Drawing.PointF]::new($bx2 - 4 * $u, $hyBot),
        [System.Drawing.PointF]::new($bx1 + 4 * $u, $hyBot),
        [System.Drawing.PointF]::new($bx1, $hyBot - 4 * $u)
    )
    $headPath.AddPolygon($headPts)

    # Rotate broom by 33 degrees around (50, 48)
    $rot = New-Object System.Drawing.Drawing2D.Matrix
    $rot.RotateAt(33.0, [System.Drawing.PointF]::new($ox + 50.0 * $u, $oy + 48.0 * $u))
    $handlePath.Transform($rot)
    $collarPath.Transform($rot)
    $headPath.Transform($rot)

    # Subtle drop shadow under emblem at >= 32 px
    if ($size -ge 32) {
        $shMat = New-Object System.Drawing.Drawing2D.Matrix
        $shMat.Translate(0, [float](2.2 * $u))
        $shBrush = New-Object System.Drawing.SolidBrush $colShadow
        foreach ($p in @($handlePath, $collarPath, $headPath)) {
            $clone = $p.Clone()
            $clone.Transform($shMat)
            $g.FillPath($shBrush, $clone)
            $clone.Dispose()
        }
        $shBrush.Dispose(); $shMat.Dispose()
    }

    $whiteBrush = New-Object System.Drawing.SolidBrush $colWhite
    $mintBrush  = New-Object System.Drawing.SolidBrush $colMint

    $g.FillPath($whiteBrush, $handlePath)
    $g.FillPath($mintBrush,  $collarPath)
    $g.FillPath($whiteBrush, $headPath)

    # Clean bristle cut lines clipped neatly inside sweep head (only >= 24px)
    if ($size -ge 24) {
        $g.SetClip($headPath)
        $cutPen = New-Object System.Drawing.Pen $colMid, ([float]([Math]::Max(1.2, 2.7 * $u)))
        $cutPen.StartCap = 'Round'; $cutPen.EndCap = 'Flat'
        $cuts = @(
            @([System.Drawing.PointF]::new($ox + 38.0 * $u, $oy + 63.0 * $u), [System.Drawing.PointF]::new($ox + 34.0 * $u, $oy + 82.0 * $u)),
            @([System.Drawing.PointF]::new($ox + 50.0 * $u, $oy + 61.0 * $u), [System.Drawing.PointF]::new($ox + 50.0 * $u, $oy + 82.0 * $u)),
            @([System.Drawing.PointF]::new($ox + 62.0 * $u, $oy + 63.0 * $u), [System.Drawing.PointF]::new($ox + 66.0 * $u, $oy + 82.0 * $u))
        )
        foreach ($pair in $cuts) {
            $pts = [System.Drawing.PointF[]]@($pair[0], $pair[1])
            $rot.TransformPoints($pts)
            $g.DrawLine($cutPen, $pts[0], $pts[1])
        }
        $cutPen.Dispose()
        $g.SetClip($bg)
    }

    # Sparkle stars (top-left + bottom-right for visual balance)
    $spark1 = New-Object System.Drawing.Drawing2D.GraphicsPath
    Add-Sparkle $spark1 ($ox + 24.5 * $u) ($oy + 27.0 * $u) (10.5 * $u) (3.0 * $u)
    $g.FillPath($mintBrush, $spark1)
    $spark1.Dispose()

    if ($size -ge 24) {
        $spark2 = New-Object System.Drawing.Drawing2D.GraphicsPath
        Add-Sparkle $spark2 ($ox + 77.0 * $u) ($oy + 74.0 * $u) (7.5 * $u) (2.2 * $u)
        $g.FillPath($mintBrush, $spark2)
        $spark2.Dispose()
    }

    $g.ResetClip()

    # Crisp hairline inner rim at >= 32px
    if ($size -ge 32) {
        $rimPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(75, 167, 243, 208)), ([float]([Math]::Max(1.0, $size / 96.0)))
        $g.DrawPath($rimPen, $bg)
        $rimPen.Dispose()
    }

    $whiteBrush.Dispose(); $mintBrush.Dispose()
    $handlePath.Dispose(); $collarPath.Dispose(); $headPath.Dispose(); $rot.Dispose()
    $bg.Dispose(); $g.Dispose()
    return $bmp
}

function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $bd = $bmp.LockBits((New-Object System.Drawing.Rectangle 0, 0, $w, $h),
                        [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
                        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $bd.Stride
    $raw = New-Object byte[] ($stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $raw, 0, $raw.Length)
    $bmp.UnlockBits($bd)

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([int]40); $bw.Write([int]$w); $bw.Write([int]($h * 2))
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]0); $bw.Write([int]($stride * $h))
    $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($y = $h - 1; $y -ge 0; $y--) { $bw.Write($raw, ($y * $stride), $stride) }
    $maskStride = [int]([Math]::Ceiling($w / 32.0) * 4)
    $bw.Write((New-Object byte[] ($maskStride * $h)))
    $bw.Flush()
    $out = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return $out
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()

$outDir = Split-Path -Parent $Out
if ($outDir -and -not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

foreach ($sz in $sizes) {
    $b = New-Tile $sz
    $dib = [byte[]](Get-DibBytes $b)
    $images += , @{ Size = $sz; Data = $dib }
    if ($sz -eq 256 -and $PngOut) {
        $pngDir = Split-Path -Parent $PngOut
        if ($pngDir -and -not (Test-Path $pngDir)) { New-Item -ItemType Directory -Path $pngDir -Force | Out-Null }
        $b.Save($PngOut, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    if ($Preview) {
        $dir = Join-Path $here 'preview'
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        $b.Save((Join-Path $dir ("CleanC-{0}.png" -f $sz)), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    $b.Dispose()
}

$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$images.Count)
$offset = 6 + (16 * $images.Count)
foreach ($img in $images) {
    $sz = $img.Size
    $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz }))
    $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz }))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([int16]1); $bw.Write([int16]32)
    $bw.Write([int]$img.Data.Length)
    $bw.Write([int]$offset)
    $offset += $img.Data.Length
}
foreach ($img in $images) { $bw.Write($img.Data) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

$fi = Get-Item $Out
Write-Host ("icon: {0} ({1:N0} bytes, {2} sizes)" -f $fi.FullName, $fi.Length, $sizes.Count)
if ($PngOut -and (Test-Path $PngOut)) {
    Write-Host ("png : {0}" -f $PngOut)
}

$test = New-Object System.Drawing.Icon $Out
Write-Host ("verified: System.Drawing.Icon loaded {0}x{1}" -f $test.Width, $test.Height)
$test.Dispose()
