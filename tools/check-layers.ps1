# 分层检测场地语义图层的渲染情况：区域填充 / 区域虚线 / 区域标签 / 站点描边。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class LayerCheck {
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
$rect = New-Object LayerCheck+RECT
[void][LayerCheck]::GetWindowRect($h, [ref]$rect)
$bmp = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][LayerCheck]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

# 只扫左侧面板以前、KPI 以下的画布区
$zoneFill = 0      # 253,247,244
$zoneLine = 0      # 240,211,192
$zoneLabel = 0     # 154,162,174
$stationStroke = 0 # 245,212,201
$chuteFill = 0     # 234,245,240

$minX = 99999; $maxX = 0; $minY = 99999; $maxY = 0
$labelMinX = 99999; $labelMaxX = 0; $labelMinY = 99999; $labelMaxY = 0

for ($y = 250; $y -lt [Math]::Min(1250, $bmp.Height); $y++) {
    for ($x = 60; $x -lt [Math]::Min(1250, $bmp.Width); $x++) {
        $c = $bmp.GetPixel($x, $y)

        if ([Math]::Abs($c.R - 253) -le 2 -and [Math]::Abs($c.G - 247) -le 2 -and [Math]::Abs($c.B - 244) -le 2) { $zoneFill++ }
        if ([Math]::Abs($c.R - 240) -le 3 -and [Math]::Abs($c.G - 211) -le 3 -and [Math]::Abs($c.B - 192) -le 3) { $zoneLine++ }
        if ([Math]::Abs($c.R - 245) -le 3 -and [Math]::Abs($c.G - 212) -le 3 -and [Math]::Abs($c.B - 201) -le 3) {
            $stationStroke++
            if ($x -lt $minX) { $minX = $x }
            if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }
            if ($y -gt $maxY) { $maxY = $y }
        }
        if ([Math]::Abs($c.R - 234) -le 2 -and [Math]::Abs($c.G - 245) -le 2 -and [Math]::Abs($c.B - 240) -le 2) { $chuteFill++ }

        if ([Math]::Abs($c.R - 154) -le 20 -and [Math]::Abs($c.G - 162) -le 20 -and [Math]::Abs($c.B - 174) -le 20) {
            $zoneLabel++
            if ($x -lt $labelMinX) { $labelMinX = $x }
            if ($x -gt $labelMaxX) { $labelMaxX = $x }
            if ($y -lt $labelMinY) { $labelMinY = $y }
            if ($y -gt $labelMaxY) { $labelMaxY = $y }
        }
    }
}

Write-Output "区域填充像素     = $zoneFill"
Write-Output "区域虚线像素     = $zoneLine"
Write-Output "区域标签像素     = $zoneLabel  bbox x $labelMinX..$labelMaxX y $labelMinY..$labelMaxY"
Write-Output "上料站描边像素   = $stationStroke  bbox x $minX..$maxX y $minY..$maxY"
Write-Output "格口空闲底像素   = $chuteFill"

$bmp.Dispose()
if (-not $proc.HasExited) { $proc.Kill() }
