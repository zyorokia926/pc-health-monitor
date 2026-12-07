# Draws the app icon (gradient tile with a heartbeat line) and writes a multi-size .ico.
param([Parameter(Mandatory = $true)][string]$Out)
Add-Type -AssemblyName System.Drawing

function Draw-Icon([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.Clear([System.Drawing.Color]::Transparent)
  $r = [float]($size * 0.22)
  $pad = [float]([math]::Max(0.5, $size * 0.03))
  $w = [float]($size - 2 * $pad)
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc($pad, $pad, 2 * $r, 2 * $r, 180, 90)
  $path.AddArc($pad + $w - 2 * $r, $pad, 2 * $r, 2 * $r, 270, 90)
  $path.AddArc($pad + $w - 2 * $r, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
  $path.AddArc($pad, $pad + $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
  $path.CloseFigure()
  $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
  $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE)), ([System.Drawing.Color]::FromArgb(255, 0xF4, 0x72, 0xB6)), 45
  $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
  $blend.Colors = @([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE), [System.Drawing.Color]::FromArgb(255, 0x81, 0x8C, 0xF8), [System.Drawing.Color]::FromArgb(255, 0xF4, 0x72, 0xB6))
  $blend.Positions = @([single]0, [single]0.5, [single]1)
  $brush.InterpolationColors = $blend
  $g.FillPath($brush, $path)
  # inner dark plate
  $inset = [float]($size * 0.1)
  $inner = New-Object System.Drawing.Drawing2D.GraphicsPath
  $ir = [float]($r * 0.75)
  $iw = [float]($size - 2 * $inset)
  $inner.AddArc($inset, $inset, 2 * $ir, 2 * $ir, 180, 90)
  $inner.AddArc($inset + $iw - 2 * $ir, $inset, 2 * $ir, 2 * $ir, 270, 90)
  $inner.AddArc($inset + $iw - 2 * $ir, $inset + $iw - 2 * $ir, 2 * $ir, 2 * $ir, 0, 90)
  $inner.AddArc($inset, $inset + $iw - 2 * $ir, 2 * $ir, 2 * $ir, 90, 90)
  $inner.CloseFigure()
  $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(235, 0x0B, 0x10, 0x1C))
  $g.FillPath($dark, $inner)
  # heartbeat line
  $s = [float]$size
  $pts = @(
    (New-Object System.Drawing.PointF ($s * 0.18), ($s * 0.55)),
    (New-Object System.Drawing.PointF ($s * 0.36), ($s * 0.55)),
    (New-Object System.Drawing.PointF ($s * 0.44), ($s * 0.36)),
    (New-Object System.Drawing.PointF ($s * 0.53), ($s * 0.72)),
    (New-Object System.Drawing.PointF ($s * 0.61), ($s * 0.46)),
    (New-Object System.Drawing.PointF ($s * 0.67), ($s * 0.55)),
    (New-Object System.Drawing.PointF ($s * 0.82), ($s * 0.55))
  )
  $lineBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0x34, 0xD3, 0x99)), ([System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xEE)), 0
  $pen = New-Object System.Drawing.Pen $lineBrush, ([float]([math]::Max(1.3, $size * 0.075)))
  $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
  $g.DrawLines($pen, $pts)
  $g.Dispose()
  return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($sz in $sizes) {
  $bmp = Draw-Icon $sz
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $pngs += , $ms.ToArray()
  $bmp.Dispose()
}
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $sz = $sizes[$i]
  $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz }))
  $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz }))
  $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
  $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
Write-Output "wrote $Out"
