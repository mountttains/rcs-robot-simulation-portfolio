# 检测「上料区」标签是否真的画出来了：
# 标签色为 TextMuted(154,162,174)，站点方块是白底，若标签被盖住则该区域几乎没有标签色像素。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class LabelCheck {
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
$rect = New-Object LabelCheck+RECT
[void][LabelCheck]::GetWindowRect($h, [ref]$rect)
$bmp = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][LabelCheck]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

# 定位画布
$mapLeft = -1; $mapTop = -1
for ($y = 200; $y -lt $bmp.Height -and $mapTop -lt 0; $y += 1) {
    for ($x = 60; $x -lt $bmp.Width; $x += 1) {
        $c = $bmp.GetPixel($x, $y)
        if ([Math]::Abs($c.R - 249) -le 2 -and [Math]::Abs($c.G - 250) -le 2 -and [Math]::Abs($c.B - 252) -le 2) {
            $mapLeft = $x; $mapTop = $y; break
        }
    }
}

# 上料区在画布左上前 5 列、前若干行：扫 mapTop..mapTop+260, mapLeft..mapLeft+380
$labelPixels = 0
$rows = @{}
for ($y = $mapTop; $y -lt [Math]::Min($mapTop + 260, $bmp.Height); $y++) {
    for ($x = $mapLeft; $x -lt [Math]::Min($mapLeft + 380, $bmp.Width); $x++) {
        $c = $bmp.GetPixel($x, $y)
        # 标签色 (154,162,174)，抗锯齿后会与底色混合，放宽到 ±26
        if ([Math]::Abs($c.R - 154) -le 26 -and [Math]::Abs($c.G - 162) -le 26 -and [Math]::Abs($c.B - 174) -le 26) {
            $labelPixels++
            $rows[$y] = $true
        }
    }
}

Write-Output "画布左上 = ($mapLeft, $mapTop)"
Write-Output "标签色像素 = $labelPixels"
Write-Output "占用的行数 = $($rows.Count)"

$bmp.Dispose()
if (-not $proc.HasExited) { $proc.Kill() }

if ($labelPixels -gt 150) {
    Write-Output 'RESULT: 标签已渲染且面积充分'
} else {
    Write-Output 'RESULT: 标签像素偏少，可能仍被遮挡'
}
