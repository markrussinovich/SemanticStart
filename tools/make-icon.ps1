# Draws the SemanticStart mark and packs it into a multi-resolution .ico.
#
# The magnifier fills the transparent icon like Windows Search, with a gold sparkle to distinguish
# SemanticStart. Draw each size separately so the ring stays open even in the 16px tray icon.
#
# Usage: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$out = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\src\SemanticStart.App\Assets\SemanticStart.ico'))
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null

# Native frames for 16px tray icons and 24px taskbar icons at common Windows scaling levels.
$sizes = 16, 20, 24, 28, 30, 32, 36, 40, 42, 48, 54, 56, 60, 64, 72, 84, 96, 128, 256

function New-Mark([int]$size) {
    $bmp = New-Object Drawing.Bitmap($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $s = [double]$size
    $radius = $s * 0.30
    $center = $s * 0.405
    $join = $center + $radius * [Math]::Sqrt(0.5)
    $lens = New-Object Drawing.Drawing2D.GraphicsPath
    $lens.AddEllipse($center - $radius, $center - $radius, 2 * $radius, 2 * $radius)
    $lens.StartFigure()
    $lens.AddLine($join, $join, $s * 0.895, $s * 0.895)

    # The shell uses the same icon in both themes. A dark rim keeps the bright stroke visible on
    # light taskbars, and a minimum stroke width keeps the smallest frames crisp.
    $stroke = [Math]::Max(1.85, $s * 0.105)
    $rim = [Math]::Max(0.7, $s * 0.025)
    $gradient = [Drawing.Drawing2D.LinearGradientBrush]::new($g.VisibleClipBounds,
        [Drawing.Color]::Cyan, [Drawing.Color]::Magenta, 45.0)
    $colors = New-Object Drawing.Drawing2D.ColorBlend
    $colors.Positions = [single[]]@(0, 0.28, 0.6, 1)
    $colors.Colors = @(
        [Drawing.Color]::FromArgb(92, 255, 218)
        [Drawing.Color]::FromArgb(31, 210, 255)
        [Drawing.Color]::FromArgb(120, 118, 255)
        [Drawing.Color]::FromArgb(244, 101, 234)
    )
    $gradient.InterpolationColors = $colors
    $outline = [Drawing.Pen]::new([Drawing.Color]::FromArgb(220, 32, 25, 78), $stroke + 2 * $rim)
    $pen = [Drawing.Pen]::new($gradient, $stroke)
    foreach ($p in $outline, $pen) {
        $p.StartCap = [Drawing.Drawing2D.LineCap]::Round
        $p.EndCap = [Drawing.Drawing2D.LineCap]::Round
        $g.DrawPath($p, $lens)
        $p.Dispose()
    }
    $gradient.Dispose(); $lens.Dispose()

    # Centre the sparkle on a pixel and give its arms more weight at tray sizes.
    $sx = [Math]::Floor($s * 0.71) + 0.5
    $sy = $s - $sx
    $sr = [Math]::Min($s * 0.265, $sy - 0.75 * $rim)
    $w = $sr * $(if ($size -lt 32) { 0.40 } else { 0.27 })
    $tips = @(0, -1), @(1, 0), @(0, 1), @(-1, 0)
    $star = New-Object Drawing.Drawing2D.GraphicsPath
    for ($i = 0; $i -lt 4; $i++) {
        $a = $tips[$i]; $b = $tips[($i + 1) % 4]
        $qx = $sx + (($a[0] + $b[0]) * $w); $qy = $sy + (($a[1] + $b[1]) * $w)
        $star.AddBezier($sx + ($a[0] * $sr), $sy + ($a[1] * $sr), $qx, $qy, $qx, $qy, $sx + ($b[0] * $sr), $sy + ($b[1] * $sr))
    }
    $star.CloseFigure()
    $edge = [Drawing.Pen]::new([Drawing.Color]::FromArgb(173, 93, 6), $rim * 1.5)
    $edge.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPath($edge, $star)
    $sparkle = New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(255, 208, 74))
    $g.FillPath($sparkle, $star)

    $sparkle.Dispose(); $edge.Dispose(); $star.Dispose(); $g.Dispose()
    return $bmp
}

# Shell-sized entries are stored as classic BMP (DIB) and the two large ones as PNG. All-PNG is
# tempting and half the size, but GDI+ cannot decode a PNG entry back into a bitmap, so anything
# loading the icon through System.Drawing - including the tray - fails on it. BMP is universally
# readable; PNG is only used at the sizes where the DIB would cost hundreds of KB.
function ConvertTo-IconEntry([Drawing.Bitmap]$bmp) {
    $size = $bmp.Width
    if ($size -ge 128) {
        $ms = New-Object IO.MemoryStream
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        return ,$ms.ToArray()
    }

    $ms = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter($ms)

    # BITMAPINFOHEADER. The height is doubled because an icon DIB stores the colour bitmap and the
    # AND mask stacked in one image, even when 32bpp alpha makes the mask redundant.
    $w.Write([uint32]40)
    $w.Write([int32]$size)
    $w.Write([int32]($size * 2))
    $w.Write([uint16]1)
    $w.Write([uint16]32)
    $w.Write([uint32]0)             # BI_RGB
    $w.Write([uint32]($size * $size * 4))
    $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)

    $rect = New-Object Drawing.Rectangle(0, 0, $size, $size)
    $data = $bmp.LockBits($rect, [Drawing.Imaging.ImageLockMode]::ReadOnly, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $row = New-Object byte[] ($size * 4)
    try {
        # DIBs are bottom-up.
        for ($y = $size - 1; $y -ge 0; $y--) {
            [Runtime.InteropServices.Marshal]::Copy([IntPtr]($data.Scan0.ToInt64() + ($y * $data.Stride)), $row, 0, $row.Length)
            $w.Write($row)
        }
    }
    finally { $bmp.UnlockBits($data) }

    # AND mask: all zero, meaning "take the colour bitmap everywhere" and let alpha do the shaping.
    $maskStride = [Math]::Ceiling($size / 32.0) * 4
    $w.Write((New-Object byte[] ($maskStride * $size)))

    $w.Flush()
    # The leading comma stops PowerShell unrolling the array into the pipeline, which would hand
    # the caller a collection of individual bytes and, worse, still report the right Length.
    return ,$ms.ToArray()
}

$images = foreach ($size in $sizes) {
    $bmp = New-Mark $size
    $bytes = ConvertTo-IconEntry $bmp
    $bmp.Dispose()
    [pscustomobject]@{ Size = $size; Bytes = $bytes }
}

$fs = [IO.File]::Create($out)
$w = New-Object IO.BinaryWriter($fs)
$w.Write([uint16]0)                 # reserved
$w.Write([uint16]1)                 # type: icon
$w.Write([uint16]$images.Count)

$offset = 6 + (16 * $images.Count)
foreach ($img in $images) {
    $dim = [byte]$(if ($img.Size -ge 256) { 0 } else { $img.Size })   # 0 means 256
    $w.Write($dim)                  # width
    $w.Write($dim)                  # height
    $w.Write([byte]0)               # palette entries
    $w.Write([byte]0)               # reserved
    $w.Write([uint16]1)             # colour planes
    $w.Write([uint16]32)            # bits per pixel
    $w.Write([uint32]$img.Bytes.Length)
    $w.Write([uint32]$offset)
    $offset += $img.Bytes.Length
}
foreach ($img in $images) { $w.Write([byte[]]$img.Bytes) }
$w.Dispose(); $fs.Dispose()

Write-Host "wrote $out ($((Get-Item $out).Length) bytes)"
foreach ($img in $images) { Write-Host ("  {0,3}px  {1,7} bytes" -f $img.Size, $img.Bytes.Length) }
