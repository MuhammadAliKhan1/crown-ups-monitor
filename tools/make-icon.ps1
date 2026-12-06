# Generates assets/app.ico (16-256 px, PNG-compressed entries) for the app, service and installer.
# Run from the repository root: powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'assets\app.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-IconPng([int]$size) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.Clear([System.Drawing.Color]::Transparent)
  $s = $size / 256.0

  # Rounded blue tile
  $r = 56 * $s; $pad = 8 * $s; $w = $size - 2 * $pad
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $path.AddArc($pad, $pad, $r, $r, 180, 90)
  $path.AddArc($pad + $w - $r, $pad, $r, $r, 270, 90)
  $path.AddArc($pad + $w - $r, $pad + $w - $r, $r, $r, 0, 90)
  $path.AddArc($pad, $pad + $w - $r, $r, $r, 90, 90)
  $path.CloseFigure()
  $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 37, 125, 224))), $path)

  # White battery outline with terminal
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([Math]::Max(1.5, 14 * $s))
  $pen.LineJoin = 'Round'
  $g.DrawRectangle($pen, [float](52 * $s), [float](80 * $s), [float](136 * $s), [float](96 * $s))
  $g.FillRectangle([System.Drawing.Brushes]::White, [float](188 * $s), [float](108 * $s), [float](18 * $s), [float](40 * $s))

  # Lightning bolt
  $bolt = @(
    (New-Object System.Drawing.PointF (132 * $s), (90 * $s)),
    (New-Object System.Drawing.PointF (92 * $s), (134 * $s)),
    (New-Object System.Drawing.PointF (118 * $s), (134 * $s)),
    (New-Object System.Drawing.PointF (104 * $s), (168 * $s)),
    (New-Object System.Drawing.PointF (150 * $s), (120 * $s)),
    (New-Object System.Drawing.PointF (123 * $s), (120 * $s)),
    (New-Object System.Drawing.PointF (138 * $s), (90 * $s))
  )
  $g.FillPolygon((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 251, 179, 21))), [System.Drawing.PointF[]]$bolt)
  $g.Dispose()

  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($sz in $sizes) { ,(New-IconPng $sz) }

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $sz = $sizes[$i]; $data = $images[$i]
  $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
  $bw.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
  $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([UInt16]1); $bw.Write([UInt16]32)
  $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
  $offset += $data.Length
}
foreach ($data in $images) { $bw.Write($data) }
$bw.Close()
Write-Host "Wrote $out"

# PNG logo for the README
$png = Join-Path $root 'assets\logo.png'
[System.IO.File]::WriteAllBytes($png, (New-IconPng 256))
Write-Host "Wrote $png"
