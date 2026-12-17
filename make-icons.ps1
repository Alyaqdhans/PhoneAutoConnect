# Generates PhoneAutoConnect.ico (connected, green) and PhoneAutoConnect-off.ico (not connected, gray).
# Optional: -Preview <png path> renders a preview strip on dark and light backgrounds.
param([string]$Preview)
Add-Type -AssemblyName System.Drawing

$dir = $PSScriptRoot
$sizes = 16, 20, 24, 32, 48, 64, 256

function New-IconBitmap([int]$size, [Drawing.Color]$tile) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.PixelOffsetMode = 'HighQuality'

    # rounded tile
    $r = [Math]::Max(2, $size * 0.22); $pad = [Math]::Max(0, [Math]::Floor($size * 0.03))
    $w = $size - 2 * $pad
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush $tile), $path)

    # phone body (white outline) with a music note on its screen
    $white = [Drawing.Color]::White
    $pw = $size * 0.42; $ph = $size * 0.66
    $px = ($size - $pw) / 2; $py = ($size - $ph) / 2
    $stroke = [Math]::Max(1.3, $size * 0.075)
    $pr = $pw * 0.22
    $phone = New-Object Drawing.Drawing2D.GraphicsPath
    $phone.AddArc($px, $py, 2 * $pr, 2 * $pr, 180, 90)
    $phone.AddArc($px + $pw - 2 * $pr, $py, 2 * $pr, 2 * $pr, 270, 90)
    $phone.AddArc($px + $pw - 2 * $pr, $py + $ph - 2 * $pr, 2 * $pr, 2 * $pr, 0, 90)
    $phone.AddArc($px, $py + $ph - 2 * $pr, 2 * $pr, 2 * $pr, 90, 90)
    $phone.CloseFigure()
    $g.DrawPath((New-Object Drawing.Pen $white, $stroke), $phone)

    # music note: head + stem + flag
    $headW = $pw * 0.36; $headH = $headW * 0.8
    $hx = $px + $pw * 0.24; $hy = $py + $ph * 0.56
    $g.FillEllipse((New-Object Drawing.SolidBrush $white), $hx, $hy, $headW, $headH)
    $stemX = $hx + $headW - [Math]::Max(1, $size * 0.05)
    $stemW = [Math]::Max(1, $size * 0.05)
    $stemTop = $py + $ph * 0.22
    $g.FillRectangle((New-Object Drawing.SolidBrush $white), $stemX, $stemTop, $stemW, ($hy + $headH * 0.5) - $stemTop)
    $g.FillPolygon((New-Object Drawing.SolidBrush $white), @(
        (New-Object Drawing.PointF $stemX, $stemTop),
        (New-Object Drawing.PointF ($stemX + $pw * 0.26), ($stemTop + $ph * 0.08)),
        (New-Object Drawing.PointF ($stemX + $pw * 0.26), ($stemTop + $ph * 0.18)),
        (New-Object Drawing.PointF $stemX, ($stemTop + $ph * 0.10))))
    $g.Dispose()
    $bmp
}

function Save-Ico([string]$file, [Drawing.Color]$tile) {
    $pngs = foreach ($s in $sizes) {
        $b = New-IconBitmap $s $tile; $ms = New-Object IO.MemoryStream
        $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose(); , $ms.ToArray()
    }
    $out = New-Object IO.MemoryStream; $bw = New-Object IO.BinaryWriter $out
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $d = $pngs[$i]
        $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
        $offset += $d.Length
    }
    foreach ($d in $pngs) { $bw.Write($d) }
    [IO.File]::WriteAllBytes($file, $out.ToArray())
}

$green = [Drawing.Color]::FromArgb(255, 22, 163, 74)
$gray  = [Drawing.Color]::FromArgb(255, 120, 120, 120)
Save-Ico (Join-Path $dir 'PhoneAutoConnect.ico') $green
Save-Ico (Join-Path $dir 'PhoneAutoConnect-off.ico') $gray

if ($Preview) {
    $show = 16, 20, 24, 32, 48, 64
    [int]$W = 20 + ($show | Measure-Object -Sum).Sum + 12 * $show.Count
    $strip = [Drawing.Bitmap]::new([int]($W * 2), 160)
    $g = [Drawing.Graphics]::FromImage($strip)
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(32, 32, 32))), 0, 0, $W, 160)
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(240, 240, 240))), $W, 0, $W, 160)
    foreach ($bg in 0, $W) {
        $row = 0
        foreach ($c in $green, $gray) {
            $x = $bg + 10
            foreach ($s in $show) { $b = New-IconBitmap $s $c; $g.DrawImage($b, $x, 10 + $row * 75); $b.Dispose(); $x += $s + 12 }
            $row++
        }
    }
    $g.Dispose(); $strip.Save($Preview, [Drawing.Imaging.ImageFormat]::Png)
}
