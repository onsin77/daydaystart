# generate daydaystart app icon (sunrise badge, multi-size BMP ICO)
try { Add-Type -AssemblyName System.Drawing -ErrorAction Stop } catch { }
if (-not ([System.Drawing.Bitmap] -as [type])) {
    [System.Reflection.Assembly]::LoadWithPartialName('System.Drawing') | Out-Null
}
if (-not ([System.Drawing.Bitmap] -as [type])) {
    $gac = Get-ChildItem "$env:WINDIR\Microsoft.Net\assembly\GAC_64\System.Drawing" -Recurse -Filter System.Drawing.dll -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($gac) { Add-Type -Path $gac.FullName }
}
if (-not ([System.Drawing.Bitmap] -as [type])) {
    throw "无法加载 System.Drawing 程序集"
}

function Draw-Sunrise([System.Drawing.Graphics]$g, [int]$size) {
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $w = $size

    # rounded badge background
    $r = [Math]::Max(2, [int]($w * 0.24))
    $d = 2 * $r
    $edge = $w - 1
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($edge - $d, 0, $d, $d, 270, 90)
    $path.AddArc($edge - $d, $edge - $d, $d, $d, 0, 90)
    $path.AddArc(0, $edge - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $w)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, `
        [System.Drawing.Color]::FromArgb(32, 44, 70), [System.Drawing.Color]::FromArgb(18, 26, 44), 90)
    $g.FillPath($bg, $path)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(72, 94, 132), [Math]::Max(1, $w / 64))
    $g.DrawPath($pen, $path)

    $cx = $w / 2.0
    $sunR = $w * 0.17
    $horizon = $w * 0.72
    $sunCy = $horizon - $sunR * 0.28

    # rising sun clipped above horizon
    $clipRect = New-Object System.Drawing.Rectangle(0, 0, $w, [int]$horizon)
    $g.Clip = New-Object System.Drawing.Region($clipRect)
    $sunRect = New-Object System.Drawing.RectangleF(($cx - $sunR), ($sunCy - $sunR), (2 * $sunR), (2 * $sunR))
    $sun = New-Object System.Drawing.Drawing2D.LinearGradientBrush($sunRect, `
        [System.Drawing.Color]::FromArgb(255, 200, 92), [System.Drawing.Color]::FromArgb(247, 130, 62), 90)
    $g.FillEllipse($sun, $sunRect)
    $g.ResetClip()

    # rays
    $rayPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(235, 168, 76), [Math]::Max(1.4, $w * 0.035))
    $rayPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $rayPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $r1 = $sunR * 1.55; $r2 = $sunR * 1.95
    foreach ($ang in 210, 240, 270, 300, 330) {
        $rad = $ang * [Math]::PI / 180.0
        $x1 = $cx + [Math]::Cos($rad) * $r1; $y1 = $sunCy + [Math]::Sin($rad) * $r1
        $x2 = $cx + [Math]::Cos($rad) * $r2; $y2 = $sunCy + [Math]::Sin($rad) * $r2
        $g.DrawLine($rayPen, $x1, $y1, $x2, $y2)
    }

    # horizon line
    $hPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(120, 148, 190), [Math]::Max(1.4, $w * 0.03))
    $hPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $hPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $lw = ($w - 2 * $w * 0.2) * 0.5
    $g.DrawLine($hPen, $cx - $lw / 2, $horizon, $cx + $lw / 2, $horizon)
}

function Bmp-IcoEntry([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([uint32]40); $bw.Write([int32]$w); $bw.Write([int32]($h * 2))
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]0); $bw.Write([uint32]($w * $h * 4))
    $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $row = New-Object byte[] ($w * 4)
    for ($y = $h - 1; $y -ge 0; $y--) {
        [System.Runtime.InteropServices.Marshal]::Copy([IntPtr]($data.Scan0.ToInt64() + $y * $data.Stride), $row, 0, $w * 4)
        $bw.Write($row)
    }
    $bmp.UnlockBits($data)
    $maskRow = [int][Math]::Ceiling($w / 32.0) * 4
    $bw.Write((New-Object byte[] ($maskRow * $h)))
    $bw.Flush()
    , $ms.ToArray()
}

$sizes = 256, 48, 32, 16
$images = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    Draw-Sunrise $g $s
    $g.Dispose()
    $images += ,(Bmp-IcoEntry $bmp)
    $bmp.Dispose()
}

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([byte]($(if ($s -eq 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -eq 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$images[$i].Length)
    $bw.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Flush()

New-Item -ItemType Directory -Force -Path "D:\fornow\daydaystart\assets" | Out-Null
[System.IO.File]::WriteAllBytes("D:\fornow\daydaystart\assets\icon.ico", $ms.ToArray())
Write-Output ("icon.ico written: " + $ms.Length + " bytes")
