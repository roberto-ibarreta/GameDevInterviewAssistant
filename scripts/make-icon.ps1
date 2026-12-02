<#
.SYNOPSIS
  Regenerates src/InterviewAssistant.App/Resources/AppIcon.ico (original artwork drawn in code: a rounded
  square with a speech bubble and "GD"). PNG-compressed frames at 16-256 px. Windows PowerShell 5.1 or 7.
#>
param([string]$Output = (Join-Path $PSScriptRoot '..\src\InterviewAssistant.App\Resources\AppIcon.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'; $g.Clear([System.Drawing.Color]::Transparent)
    $r = [single]($size * 0.22); $s = [single]($size - 1)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $r, $r, 180, 90); $path.AddArc($s - $r, 0, $r, $r, 270, 90)
    $path.AddArc($s - $r, $s - $r, $r, $r, 0, 90); $path.AddArc(0, $s - $r, $r, $r, 90, 90); $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 37, 99, 235)), ([System.Drawing.Color]::FromArgb(255, 13, 148, 136)), 45.0
    $g.FillPath($brush, $path)
    # Speech-bubble tail (bottom left) for sizes where it stays legible.
    if ($size -ge 32) {
        $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(235, 255, 255, 255))
        $bubble = New-Object System.Drawing.RectangleF ([single]($size * 0.14)), ([single]($size * 0.18)), ([single]($size * 0.72)), ([single]($size * 0.52))
        $g.FillEllipse($white, $bubble)
        $tail = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF ([single]($size * 0.26)), ([single]($size * 0.60))),
            (New-Object System.Drawing.PointF ([single]($size * 0.20)), ([single]($size * 0.84))),
            (New-Object System.Drawing.PointF ([single]($size * 0.44)), ([single]($size * 0.66))))
        $g.FillPolygon($white, $tail)
        $textBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 30, 64, 175))
        $textRect = $bubble
    } else {
        $textBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
        $textRect = $rect
    }
    $font = New-Object System.Drawing.Font 'Segoe UI', ([single]([Math]::Max(6, $size * ($(if ($size -ge 32) { 0.26 } else { 0.42 }))))), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
    $g.DrawString('GD', $font, $textBrush, $textRect, $fmt)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$frames = foreach ($s in $sizes) { ,(New-Frame $s) }
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$frames[$i].Length); $w.Write([UInt32]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $w.Write($f) }
$w.Flush()
$full = [System.IO.Path]::GetFullPath($Output)
[System.IO.File]::WriteAllBytes($full, $out.ToArray())
Write-Host "Wrote $full ($($out.Length) bytes, sizes $($sizes -join ', '))"
