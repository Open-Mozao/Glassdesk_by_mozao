# GlassDesk 应用图标生成脚本（只在构建期用，不进运行时）
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
# 输入：Assets\app-1536.png（设计稿，正方形）
# 输出：Assets\app-256.png（设计源图） + Assets\app.ico（16/24/32/48/64/128/256 多尺寸）

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'Assets'
$source = Join-Path $assets 'app-1536.png'
$png256 = Join-Path $assets 'app-256.png'
$icoPath = Join-Path $assets 'app.ico'

if (-not (Test-Path -LiteralPath $source)) {
    throw "Missing design source: $source"
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)

function New-Resized($src, [int]$size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.DrawImage($src, [System.Drawing.Rectangle]::new(0, 0, $size, $size))
    }
    finally {
        $g.Dispose()
    }
    return $bmp
}

$src = [System.Drawing.Image]::FromFile($source)
$entries = New-Object System.Collections.ArrayList

try {
    # 1) design source 256x256
    $b256 = New-Resized $src 256
    $b256.Save($png256, [System.Drawing.Imaging.ImageFormat]::Png)
    $b256.Dispose()

    # 2) per-size PNG payload (ICO entries may contain PNG, supported since Vista)
    foreach ($size in $sizes) {
        $bmp = New-Resized $src $size
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bytes = $ms.ToArray()
        $ms.Dispose()
        $bmp.Dispose()

        $entry = @{ Size = $size; Data = $bytes }
        [void]$entries.Add($entry)
    }
}
finally {
    $src.Dispose()
}

# 3) build ICO: ICONDIR + ICONDIRENTRY[] + PNG payloads
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
try {
    $count = $entries.Count
    $bw.Write([UInt16]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]$count)

    $offset = 6 + 16 * $count
    foreach ($entry in $entries) {
        $size = [int]$entry.Size
        $data = [byte[]]$entry.Data
        $dim = if ($size -ge 256) { 0 } else { $size }

        $bw.Write([Byte]$dim)
        $bw.Write([Byte]$dim)
        $bw.Write([Byte]0)
        $bw.Write([Byte]0)
        $bw.Write([UInt16]1)
        $bw.Write([UInt16]32)
        $bw.Write([UInt32]$data.Length)
        $bw.Write([UInt32]$offset)
        $offset += $data.Length
    }

    foreach ($entry in $entries) {
        $bw.Write([byte[]]$entry.Data)
    }
}
finally {
    $bw.Dispose()
    $fs.Dispose()
}

"OK: $icoPath （{0:N0} bytes）, sizes: {1}" -f (Get-Item $icoPath).Length, ($sizes -join '/')
