# 先定位地图画布，再在画布内分层统计。窗口尺寸每次可能不同，不能用固定坐标。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class CanvasCheck {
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
$rect = New-Object CanvasCheck+RECT
[void][CanvasCheck]::GetWindowRect($h, [ref]$rect)
$bmp = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][CanvasCheck]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

Write-Output "窗口 = $($bmp.Width) x $($bmp.Height)"

# 画布底色 (249,250,252)：找最大连通矩形区域的边界（逐行取最宽连续段）
$bestLeft = 0; $bestRight = 0; $bestTop = 0; $bestBottom = 0; $bestWidth = 0
for ($y = 0; $y -lt $bmp.Height; $y += 1) {
    $runStart = -1
    for ($x = 0; $x -lt $bmp.Width; $x += 1) {
        $c = $bmp.GetPixel($x, $y)
        $isMap = ([Math]::Abs($c.R - 249) -le 2 -and [Math]::Abs($c.G - 250) -le 2 -and [Math]::Abs($c.B - 252) -le 2)
        if ($isMap -and $runStart -lt 0) { $runStart = $x }
        elseif (-not $isMap -and $runStart -ge 0) {
            $w = $x - $runStart
            if ($w -gt $bestWidth) {
                $bestWidth = $w; $bestLeft = $runStart; $bestRight = $x
                $bestTop = $y; $bestBottom = $y
            }
            $runStart = -1
        }
    }
}

# 由最宽那行向上/下扩展，得到画布纵向范围
$mapTop = $bestTop
while ($mapTop -gt 0) {
    $c = $bmp.GetPixel($bestLeft + 10, $mapTop - 1)
    if ([Math]::Abs($c.R - 249) -gt 3 -or [Math]::Abs($c.G - 250) -gt 3 -or [Math]::Abs($c.B - 252) -gt 3) { break }
    $mapTop--
}
$mapBottom = $bestBottom
while ($mapBottom -lt $bmp.Height - 1) {
    $c = $bmp.GetPixel($bestLeft + 10, $mapBottom + 1)
    if ([Math]::Abs($c.R - 249) -gt 3 -or [Math]::Abs($c.G - 250) -gt 3 -or [Math]::Abs($c.B - 252) -gt 3) { break }
    $mapBottom++
}

Write-Output "画布 = x $bestLeft..$bestRight  y $mapTop..$mapBottom  ($($bestRight-$bestLeft) x $($mapBottom-$mapTop))"

# 在画布内分层统计
$counts = @{ zoneFill = 0; zoneLine = 0; zoneLabel = 0; pickupStroke = 0; chuteFill = 0; obstacle = 0; gridLine = 0 }
$labelBox = @{ minX = 99999; maxX = 0; minY = 99999; maxY = 0 }
$pickupBox = @{ minX = 99999; maxX = 0; minY = 99999; maxY = 0 }

for ($y = $mapTop; $y -le $mapBottom; $y++) {
    for ($x = $bestLeft; $x -le $bestRight; $x++) {
        $c = $bmp.GetPixel($x, $y)
        $r = $c.R; $gg = $c.G; $b = $c.B

        if ([Math]::Abs($r - 253) -le 2 -and [Math]::Abs($gg - 247) -le 2 -and [Math]::Abs($b - 244) -le 2) { $counts.zoneFill++ }
        if ([Math]::Abs($r - 240) -le 4 -and [Math]::Abs($gg - 211) -le 4 -and [Math]::Abs($b - 192) -le 4) { $counts.zoneLine++ }
        if ([Math]::Abs($r - 234) -le 2 -and [Math]::Abs($gg - 245) -le 2 -and [Math]::Abs($b - 240) -le 2) { $counts.chuteFill++ }
        if ([Math]::Abs($r - 203) -le 3 -and [Math]::Abs($gg - 208) -le 3 -and [Math]::Abs($b - 216) -le 3) { $counts.obstacle++ }
        if ([Math]::Abs($r - 237) -le 2 -and [Math]::Abs($gg - 239) -le 2 -and [Math]::Abs($b - 243) -le 2) { $counts.gridLine++ }
        if ([Math]::Abs($r - 245) -le 4 -and [Math]::Abs($gg - 212) -le 4 -and [Math]::Abs($b - 201) -le 4) {
            $counts.pickupStroke++
            if ($x -lt $pickupBox.minX) { $pickupBox.minX = $x }
            if ($x -gt $pickupBox.maxX) { $pickupBox.maxX = $x }
            if ($y -lt $pickupBox.minY) { $pickupBox.minY = $y }
            if ($y -gt $pickupBox.maxY) { $pickupBox.maxY = $y }
        }
        # 标签色：TextMuted 与白底的抗锯齿混合区间
        if ($r -ge 150 -and $r -le 185 -and $gg -ge 158 -and $gg -le 192 -and $b -ge 168 -and $b -le 200 -and ($b - $r) -gt 8) {
            $counts.zoneLabel++
            if ($x -lt $labelBox.minX) { $labelBox.minX = $x }
            if ($x -gt $labelBox.maxX) { $labelBox.maxX = $x }
            if ($y -lt $labelBox.minY) { $labelBox.minY = $y }
            if ($y -gt $labelBox.maxY) { $labelBox.maxY = $y }
        }
    }
}

Write-Output ''
Write-Output "区域填充   = $($counts.zoneFill)"
Write-Output "区域虚线   = $($counts.zoneLine)"
Write-Output "区域标签   = $($counts.zoneLabel)  bbox x $($labelBox.minX)..$($labelBox.maxX) y $($labelBox.minY)..$($labelBox.maxY)"
Write-Output "上料站描边 = $($counts.pickupStroke)  bbox x $($pickupBox.minX)..$($pickupBox.maxX) y $($pickupBox.minY)..$($pickupBox.maxY)"
Write-Output "格口空闲底 = $($counts.chuteFill)"
Write-Output "障碍填充   = $($counts.obstacle)"
Write-Output "网格线     = $($counts.gridLine)"

$bmp.Dispose()
if (-not $proc.HasExited) { $proc.Kill() }
