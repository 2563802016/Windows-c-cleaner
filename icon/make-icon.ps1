#Requires -Version 5.1
<#
    Build CleanC.ico and docs/icon.png from icon/master.png.

    Applies a crisp macOS-style rounded squircle mask with a subtle glass rim,
    high-quality bicubic downsampling across all 9 standard Windows icon sizes
    (16 to 256 px), and packs them as uncompressed 32bpp DIB entries in .ico.

    Usage:
        powershell -NoProfile -ExecutionPolicy Bypass -File icon\make-icon.ps1 -Preview
#>
param(
    [string]$Master  = (Join-Path $PSScriptRoot 'master.png'),
    [string]$Out     = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\CleanC.ico'),
    [string]$PngOut  = (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\icon.png'),
    [switch]$Preview
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $Master)) { throw "master icon not found: $Master" }
$here = if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).Path }
$srcBmp = New-Object System.Drawing.Bitmap $Master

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

function New-Tile([int]$size) {
    # Supersample small sizes at 4x then downsample for razor-sharp anti-aliased edges
    $workSize = if ($size -lt 128) { $size * 4 } else { $size }
    $work = New-Object System.Drawing.Bitmap $workSize, $workSize, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($work)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = if ($size -ge 48) { $workSize * 0.03 } else { 0.0 }
    $box = $workSize - (2.0 * $pad)
    $r   = $box * 0.225
    $clip = New-RoundedRect $pad $pad $box $box $r

    $g.SetClip($clip)

    # Crop 5% outer margin of master.png so the 3D emblem fills the squircle cleanly
    $cropMargin = [int]([Math]::Round($srcBmp.Width * 0.055))
    $srcRect = New-Object System.Drawing.Rectangle $cropMargin, $cropMargin, ($srcBmp.Width - 2 * $cropMargin), ($srcBmp.Height - 2 * $cropMargin)
    $dstRect = New-Object System.Drawing.RectangleF $pad, $pad, $box, $box

    $ia = New-Object System.Drawing.Imaging.ImageAttributes
    $ia.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
    $g.DrawImage($srcBmp, [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($dstRect.Left, $dstRect.Top),
        [System.Drawing.PointF]::new($dstRect.Right, $dstRect.Top),
        [System.Drawing.PointF]::new($dstRect.Left, $dstRect.Bottom)
    ), $srcRect, ([System.Drawing.GraphicsUnit]::Pixel), $ia)
    $ia.Dispose()

    # Crisp subtle glass rim clipped cleanly inside squircle
    $rimPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(48, 167, 243, 208)), ([float]([Math]::Max(1.6, $workSize / 90.0)))
    $g.DrawPath($rimPen, $clip)
    $g.ResetClip()
    $rimPen.Dispose()
    $clip.Dispose()
    $g.Dispose()

    if ($workSize -eq $size) { return $work }

    $final = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gf = [System.Drawing.Graphics]::FromImage($final)
    $gf.SmoothingMode = 'AntiAlias'
    $gf.InterpolationMode = 'HighQualityBicubic'
    $gf.PixelOffsetMode = 'HighQuality'
    $gf.CompositingQuality = 'HighQuality'
    $gf.Clear([System.Drawing.Color]::Transparent)
    $gf.DrawImage($work, 0, 0, $size, $size)
    $gf.Dispose()
    $work.Dispose()
    return $final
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

try {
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
    if ($PngOut -and (Test-Path $PngOut)) { Write-Host ("png : {0}" -f $PngOut) }

    $test = New-Object System.Drawing.Icon $Out
    Write-Host ("verified: System.Drawing.Icon loaded {0}x{1}" -f $test.Width, $test.Height)
    $test.Dispose()
} finally {
    $srcBmp.Dispose()
}
