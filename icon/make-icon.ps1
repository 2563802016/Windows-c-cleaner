#Requires -Version 5.1
<#
    Build CleanC.ico and docs/icon.png from pure minimalist WPF vector geometry.

    Minimalist Swiss-style White & Emerald Green icon:
    - Clean vibrant emerald squircle (#10B981 -> #059669)
    - Pure crisp white rounded "C" ring + minimal center disk dot
    - Zero clutter, zero ornaments, razor-sharp at 16..256 px

    Usage:
        powershell -STA -NoProfile -ExecutionPolicy Bypass -File icon\make-icon.ps1 -Preview
#>
param(
    [string]$Out     = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\CleanC.ico'),
    [string]$PngOut  = (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\icon.png'),
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'

if ([System.Threading.Thread]::CurrentThread.ApartmentState -ne [System.Threading.ApartmentState]::STA) {
    $argList = @('-STA', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $MyInvocation.MyCommand.Path, '-Out', $Out, '-PngOut', $PngOut)
    if ($Preview) { $argList += '-Preview' }
    & powershell @argList
    if ($LASTEXITCODE -ne 0) { throw "Icon generation failed with exit code $LASTEXITCODE" }
    return
}

Add-Type -AssemblyName System.Drawing
$fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
Add-Type -Path "$fx\WPF\WindowsBase.dll", "$fx\WPF\PresentationCore.dll", "$fx\WPF\PresentationFramework.dll"

$here = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }

function ColorHex([string]$hex, [byte]$alpha = 255) {
    $c = [System.Windows.Media.ColorConverter]::ConvertFromString($hex)
    $c.A = $alpha
    return $c
}

function New-ArcGeo([double]$cx, [double]$cy, [double]$r, [double]$startDeg, [double]$endDeg) {
    $rad0 = $startDeg * [Math]::PI / 180.0
    $rad1 = $endDeg * [Math]::PI / 180.0
    $large = ([Math]::Abs($endDeg - $startDeg) -gt 180.0)
    $p0 = [System.Windows.Point]::new($cx + $r * [Math]::Cos($rad0), $cy + $r * [Math]::Sin($rad0))
    $p1 = [System.Windows.Point]::new($cx + $r * [Math]::Cos($rad1), $cy + $r * [Math]::Sin($rad1))

    $fig = New-Object System.Windows.Media.PathFigure
    $fig.StartPoint = $p0
    $fig.IsClosed = $false
    $fig.Segments.Add((New-Object System.Windows.Media.ArcSegment $p1, ([System.Windows.Size]::new($r, $r)), 0, $large, ([System.Windows.Media.SweepDirection]::Clockwise), $true))
    $geo = New-Object System.Windows.Media.PathGeometry
    $geo.Figures.Add($fig)
    $geo.Freeze()
    return $geo
}

function Render-IconPng([int]$targetSize) {
    $dim = if ($targetSize -le 24) { 256 } else { 512 }
    $s = $dim / 256.0

    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform $s, $s))

    # 1. Clean Squircle Base
    $pad = if ($targetSize -ge 48) { 6.0 } else { 2.0 }
    $box = 256.0 - 2.0 * $pad
    $rad = $box * 0.225
    $rect = New-Object System.Windows.Rect $pad, $pad, $box, $box
    $clip = New-Object System.Windows.Media.RectangleGeometry $rect, $rad, $rad
    $clip.Freeze()

    $dc.PushClip($clip)

    # Pure, vibrant, clean Emerald Green gradient
    $bgGrad = New-Object System.Windows.Media.LinearGradientBrush
    $bgGrad.StartPoint = [System.Windows.Point]::new(0.15, 0.0)
    $bgGrad.EndPoint   = [System.Windows.Point]::new(0.85, 1.0)
    $bgGrad.GradientStops.Add((New-Object System.Windows.Media.GradientStop (ColorHex '#10B981'), 0.0))
    $bgGrad.GradientStops.Add((New-Object System.Windows.Media.GradientStop (ColorHex '#059669'), 1.0))
    $dc.DrawRectangle($bgGrad, $null, $rect)

    # 2. Pure White Minimalist "C" Ring + Clean Center Dot
    $cx = 128.0; $cy = 128.0
    $ringR = 58.0
    $strokeW = if ($targetSize -le 24) { 29.0 } else { 25.0 }

    $whiteBrush = [System.Windows.Media.Brushes]::White
    $cPen = New-Object System.Windows.Media.Pen $whiteBrush, $strokeW
    $cPen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
    $cPen.EndLineCap   = [System.Windows.Media.PenLineCap]::Round
    $cPen.Freeze()

    # Smooth rounded-terminal "C" arc (opening cleanly on the right)
    $dc.DrawGeometry($null, $cPen, (New-ArcGeo $cx $cy $ringR 44 316))

    # Minimal clean center hub dot
    $dotR = if ($targetSize -le 24) { 17.5 } else { 15.5 }
    $dc.DrawEllipse($whiteBrush, $null, [System.Windows.Point]::new($cx, $cy), $dotR, $dotR)

    $dc.Pop() # Clip
    $dc.Pop() # Scale
    $dc.Close()

    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap $dim, $dim, 96, 96, ([System.Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($dv)

    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))
    $ms = New-Object System.IO.MemoryStream
    $enc.Save($ms)
    $ms.Position = 0
    $hiBmp = New-Object System.Drawing.Bitmap $ms
    $ms.Dispose()

    if ($dim -eq $targetSize) { return $hiBmp }

    $outBmp = New-Object System.Drawing.Bitmap $targetSize, $targetSize, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($outBmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($hiBmp, 0, 0, $targetSize, $targetSize)
    $g.Dispose()
    $hiBmp.Dispose()
    return $outBmp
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
    $b = Render-IconPng $sz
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
if ($PngOut -and (Test-Path $PngOut)) { Write-Host ("png : {0}" -f $PngOut) }

$test = New-Object System.Drawing.Icon $Out
Write-Host ("verified: System.Drawing.Icon loaded {0}x{1}" -f $test.Width, $test.Height)
$test.Dispose()
