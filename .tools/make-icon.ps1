# 生成 assets/island.ico（深色胶囊 + 两只眼睛，和吉祥物同一套观感）。
# 用法：pwsh -ExecutionPolicy Bypass -File .tools/make-icon.ps1
# 注意：PowerShell 5.1 里 New-Object 传浮点参数会把 [float]~/ 当字符串，统一用 [Type]::new(...)。
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'assets'
New-Item -ItemType Directory -Force $assets | Out-Null
$icoPath = Join-Path $assets 'island.ico'

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = New-Object System.Collections.Generic.List[byte[]]

foreach ($s in $sizes) {
    $bmp = [System.Drawing.Bitmap]::new($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $w = [single]($s * 0.88)
    $h = [single]($s * 0.46)
    $x = [single](($s - $w) / 2.0)
    $y = [single](($s - $h) / 2.0)
    $d = [single]$h

    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc($x, $y, $d, $d, 90, 180)
    $path.AddArc([single]($x + $w - $d), $y, $d, $d, 270, 180)
    $path.CloseFigure()

    $p1 = [System.Drawing.PointF]::new([single]0, $y)
    $p2 = [System.Drawing.PointF]::new([single]0, [single]($y + $h))
    $c1 = [System.Drawing.Color]::FromArgb(255, 0x1A, 0x1A, 0x21)
    $c2 = [System.Drawing.Color]::FromArgb(255, 0x07, 0x07, 0x0A)
    $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($p1, $p2, $c1, $c2)
    $g.FillPath($brush, $path)

    if ($s -ge 32) {
        $penW = [single][math]::Max(1.0, $s / 64.0)
        $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(60, 255, 255, 255), $penW)
        $g.DrawPath($pen, $path)
        $pen.Dispose()
    }

    $eyeW = [single]($s * 0.12)
    $eyeH = [single]($s * 0.15)
    $eyeY = [single](($s - $eyeH) / 2.0)
    foreach ($cx in @(0.40, 0.60)) {
        $ex = [single]($s * $cx - $eyeW / 2.0)
        $white = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0xF6, 0xF6, 0xF9))
        $g.FillEllipse($white, $ex, $eyeY, $eyeW, $eyeH)
        $white.Dispose()

        $pupilW = [single]($eyeW * 0.5)
        $pupilH = [single]($eyeH * 0.5)
        $dark = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0x12, 0x12, 0x18))
        $g.FillEllipse($dark, [single]($ex + ($eyeW - $pupilW) / 2.0), [single]($eyeY + ($eyeH - $pupilH) / 2.0), $pupilW, $pupilH)
        $dark.Dispose()
    }

    $brush.Dispose()
    $path.Dispose()
    $g.Dispose()

    $ms = [System.IO.MemoryStream]::new()
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs.Add($ms.ToArray())
    $ms.Dispose()
    $bmp.Dispose()
}

# 组装 ICO（各尺寸用 PNG 压缩，Vista+ 支持）
$out = [System.IO.MemoryStream]::new()
$bw = [System.IO.BinaryWriter]::new($out)
$bw.Write([UInt16]0)            # reserved
$bw.Write([UInt16]1)            # type = icon
$bw.Write([UInt16]$sizes.Count) # count

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $data = $pngs[$i]
    $dim = 0
    if ($s -lt 256) { $dim = $s }
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]$dim)
    $bw.Write([Byte]0)          # color count
    $bw.Write([Byte]0)          # reserved
    $bw.Write([UInt16]1)        # planes
    $bw.Write([UInt16]32)       # bit count
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
$bw.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $out.ToArray())
$bw.Dispose()
$out.Dispose()

Write-Output ("icon -> {0} ({1} bytes, {2} sizes)" -f $icoPath, (Get-Item $icoPath).Length, $sizes.Count)
