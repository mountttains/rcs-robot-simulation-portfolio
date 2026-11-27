# 裁剪地图左上角并放大，用于检查区域标签是否被站点方块遮挡。
param(
    [string]$OutFile = 'crop-topleft.png',
    [int]$AppWaitSeconds = 6
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class CropNative {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@ -ErrorAction SilentlyContinue

$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe'

Get-Process -Name 'RobotSim.WinForms' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds $AppWaitSeconds

$h = $proc.MainWindowHandle
$rect = New-Object CropNative+RECT
[void][CropNative]::GetWindowRect($h, [ref]$rect)
$full = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
$g = [System.Drawing.Graphics]::FromImage($full)
$hdc = $g.GetHdc()
[void][CropNative]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

# 找画布左上角：底色 (249,250,252)
$mapLeft = -1; $mapTop = -1
for ($y = 200; $y -lt $full.Height -and $mapTop -lt 0; $y += 1) {
    for ($x = 60; $x -lt $full.Width; $x += 1) {
        $c = $full.GetPixel($x, $y)
        if ([Math]::Abs($c.R - 249) -le 2 -and [Math]::Abs($c.G - 250) -le 2 -and [Math]::Abs($c.B - 252) -le 2) {
            $mapLeft = $x; $mapTop = $y
            break
        }
    }
}
Write-Output "画布左上角 = ($mapLeft, $mapTop)"

# 裁 420×300 覆盖上料区（前 5 列 ≈ 5×格宽）
$cw = 420; $ch = 300
$src = New-Object System.Drawing.Rectangle ($mapLeft - 6), ($mapTop - 6), $cw, $ch
$crop = New-Object System.Drawing.Bitmap ($cw * 2), ($ch * 2)
$g2 = [System.Drawing.Graphics]::FromImage($crop)
$g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
$g2.DrawImage($full, (New-Object System.Drawing.Rectangle 0, 0, ($cw * 2), ($ch * 2)), $src, [System.Drawing.GraphicsUnit]::Pixel)
$g2.Dispose()

$outPath = Join-Path $repo $OutFile
$crop.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$crop.Dispose()
$full.Dispose()

Write-Output "saved $outPath"
if (-not $proc.HasExited) { $proc.Kill() }
