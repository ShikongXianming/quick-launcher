# 生成 app.ico（多尺寸 PNG 压缩 ICO，Vista+ 支持）
# 图形：蓝紫渐变圆角方块 + 3x3 白色应用宫格 + 一个橙色高亮格（“点一下就启动”）
Add-Type -AssemblyName System.Drawing

function New-RoundedPath([int]$x, [int]$y, [int]$w, [int]$h, [int]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    if ($d -gt $w) { $d = $w }
    if ($d -gt $h) { $d = $h }
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $r = [int]([Math]::Max(2, $s * 0.2))
    $bg = New-RoundedPath 0 0 $s $s $r
    $c1 = [System.Drawing.Color]::FromArgb(255, 62, 146, 255)
    $c2 = [System.Drawing.Color]::FromArgb(255, 16, 52, 140)
    $lb = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, 0)),
        (New-Object System.Drawing.Point($s, $s)), $c1, $c2)
    $g.FillPath($lb, $bg)

    $pad = [int]($s * 0.2)
    $inner = $s - 2 * $pad
    $gap = [int]([Math]::Max(1, $s * 0.035))
    $cell = [int](($inner - 2 * $gap) / 3)
    $sq = [int]([Math]::Max(1, $cell * 0.24))

    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
    $orange = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 176, 32))
    for ($row = 0; $row -lt 3; $row++) {
        for ($col = 0; $col -lt 3; $col++) {
            $x = $pad + $col * ($cell + $gap)
            $y = $pad + $row * ($cell + $gap)
            $p = New-RoundedPath $x $y $cell $cell $sq
            $useOrange = ($row -eq 1 -and $col -eq 2)
            $g.FillPath($(if ($useOrange) { $orange } else { $white }), $p)
            $p.Dispose()
        }
    }

    $white.Dispose(); $orange.Dispose(); $lb.Dispose(); $bg.Dispose(); $g.Dispose()
    return $bmp
}

$sizes = 16, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , ($ms.ToArray())
    $ms.Dispose(); $bmp.Dispose()
}

$out = Join-Path $PSScriptRoot 'app.ico'
$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Flush(); $bw.Close(); $fs.Close()

# 校验
$ico = New-Object System.Drawing.Icon($out)
"OK -> $out  ({0} bytes, {1}x{2})" -f (Get-Item $out).Length, $ico.Width, $ico.Height
$ico.Dispose()
