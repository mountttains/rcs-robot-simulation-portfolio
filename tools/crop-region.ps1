# 按像素区域裁剪截图，用于局部放大检查（看字有没有被裁）。
param(
    [Parameter(Mandatory = $true)][string]$InFile,
    [Parameter(Mandatory = $true)][string]$OutFile,
    [Parameter(Mandatory = $true)][int]$X,
    [Parameter(Mandatory = $true)][int]$Y,
    [Parameter(Mandatory = $true)][int]$W,
    [Parameter(Mandatory = $true)][int]$H,
    [int]$Zoom = 2
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = Split-Path -Parent $PSScriptRoot
$src = Join-Path $repo $InFile
if (-not (Test-Path $src)) { throw "未找到截图：$src" }

$img = [System.Drawing.Image]::FromFile($src)
try {
    $rect = New-Object System.Drawing.Rectangle $X, $Y, $W, $H
    $crop = New-Object System.Drawing.Bitmap $W, $H
    $g1 = [System.Drawing.Graphics]::FromImage($crop)
    $g1.DrawImage($img, (New-Object System.Drawing.Rectangle 0, 0, $W, $H), $rect, [System.Drawing.GraphicsUnit]::Pixel)
    $g1.Dispose()

    $out = New-Object System.Drawing.Bitmap ($W * $Zoom), ($H * $Zoom)
    $g2 = [System.Drawing.Graphics]::FromImage($out)
    $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $g2.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $g2.DrawImage($crop, 0, 0, $W * $Zoom, $H * $Zoom)
    $g2.Dispose()
    $crop.Dispose()

    $dest = Join-Path $repo $OutFile
    $out.Save($dest, [System.Drawing.Imaging.ImageFormat]::Png)
    $out.Dispose()
    Write-Host "crop=$dest size=$($W * $Zoom)x$($H * $Zoom)"
}
finally {
    $img.Dispose()
}
