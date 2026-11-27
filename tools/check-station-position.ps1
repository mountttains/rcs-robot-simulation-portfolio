# 检查站点在地图上的实际位置：上料站应贴左边，格口应贴下边。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class PosCheck {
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
Start-Sleep -Seconds 6

$h = $proc.MainWindowHandle
$rect = New-Object PosCheck+RECT
[void][PosCheck]::GetWindowRect($h, [ref]$rect)
$bmp = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][PosCheck]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

# 先找地图画布边界：底色 (249,250,252)
$mapLeft = 99999; $mapRight = 0; $mapTop = 99999; $mapBottom = 0
for ($y = 200; $y -lt $bmp.Height; $y += 2) {
    for ($x = 60; $x -lt $bmp.Width; $x += 2) {
        $c = $bmp.GetPixel($x, $y)
        if ([Math]::Abs($c.R - 249) -le 2 -and [Math]::Abs($c.G - 250) -le 2 -and [Math]::Abs($c.B - 252) -le 2) {
            if ($x -lt $mapLeft) { $mapLeft = $x }
            if ($x -gt $mapRight) { $mapRight = $x }
            if ($y -lt $mapTop) { $mapTop = $y }
            if ($y -gt $mapBottom) { $mapBottom = $y }
        }
    }
}
Write-Output "画布 bbox: x $mapLeft..$mapRight  y $mapTop..$mapBottom"

# 上料站描边色 (245,212,201)
$pMinX = 99999; $pMaxX = 0; $pMinY = 99999; $pMaxY = 0; $pCount = 0
for ($y = $mapTop; $y -lt $mapBottom; $y++) {
    for ($x = $mapLeft; $x -lt $mapRight; $x++) {
        $c = $bmp.GetPixel($x, $y)
        if ([Math]::Abs($c.R - 245) -le 12 -and [Math]::Abs($c.G - 212) -le 14 -and [Math]::Abs($c.B - 201) -le 14) {
            $pCount++
            if ($x -lt $pMinX) { $pMinX = $x }
            if ($x -gt $pMaxX) { $pMaxX = $x }
            if ($y -lt $pMinY) { $pMinY = $y }
            if ($y -gt $pMaxY) { $pMaxY = $y }
        }
    }
}

# 格口空闲底 (234,245,240)
$cMinX = 99999; $cMaxX = 0; $cMinY = 99999; $cMaxY = 0; $cCount = 0
for ($y = $mapTop; $y -lt $mapBottom; $y++) {
    for ($x = $mapLeft; $x -lt $mapRight; $x++) {
        $c = $bmp.GetPixel($x, $y)
        if ([Math]::Abs($c.R - 234) -le 6 -and [Math]::Abs($c.G - 245) -le 6 -and [Math]::Abs($c.B - 240) -le 6) {
            $cCount++
            if ($x -lt $cMinX) { $cMinX = $x }
            if ($x -gt $cMaxX) { $cMaxX = $x }
            if ($y -lt $cMinY) { $cMinY = $y }
            if ($y -gt $cMaxY) { $cMaxY = $y }
        }
    }
}

$mapW = $mapRight - $mapLeft
$mapH = $mapBottom - $mapTop

Write-Output ''
Write-Output "上料站描边: count=$pCount  bbox x $pMinX..$pMaxX y $pMinY..$pMaxY"
Write-Output "  相对画布左边缘 = $([int](($pMinX - $mapLeft) * 100 / $mapW))%  上边缘 = $([int](($pMinY - $mapTop) * 100 / $mapH))%"
Write-Output "格口空闲底: count=$cCount  bbox x $cMinX..$cMaxX y $cMinY..$cMaxY"
Write-Output "  相对画布左边缘 = $([int](($cMinX - $mapLeft) * 100 / $mapW))%  下边缘 = $([int](($mapBottom - $cMaxY) * 100 / $mapH))%"

$bmp.Dispose()
if (-not $proc.HasExited) { $proc.Kill() }
