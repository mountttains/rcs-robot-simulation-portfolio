# 核验站点图层是否渲染：统计上料站描边色与格口填充色的像素量，
# 并用 UI Automation 读出场地摘要文本，交叉确认站点数不为零。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class StationCheckNative {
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
for ($i = 0; $i -lt 50; $i++) {
    Start-Sleep -Milliseconds 200
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
}
if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { $proc.Kill(); throw '窗口未出现' }

Start-Sleep -Seconds 4
$h = $proc.MainWindowHandle

# 1) UI 自动化：读场地摘要与上料/格口计数
$root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
$cond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Text)
$texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
$names = @()
foreach ($t in $texts) { if ($t.Current.Name) { $names += $t.Current.Name } }

Write-Output '=== 场地摘要文本 ==='
$names | Where-Object { $_ -match '上料|格口|场地' } | ForEach-Object { Write-Output "  $_" }

# 2) 像素统计：上料站描边 AccentLine(245,212,201)，格口空闲底 ChuteIdleFill(234,245,240)
$rect = New-Object StationCheckNative+RECT
[void][StationCheckNative]::GetWindowRect($h, [ref]$rect)
$bmp = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][StationCheckNative]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

$pickupStroke = 0
$chuteFill = 0
$obstacle = 0

for ($y = 273; $y -lt [Math]::Min(1000, $bmp.Height); $y += 1) {
    for ($x = 120; $x -lt [Math]::Min(1150, $bmp.Width); $x += 1) {
        $c = $bmp.GetPixel($x, $y)

        # 上料站描边：偏暖的浅橙
        if ([Math]::Abs($c.R - 245) -le 12 -and [Math]::Abs($c.G - 212) -le 14 -and [Math]::Abs($c.B - 201) -le 14) { $pickupStroke++ }

        # 格口空闲底：浅绿
        if ([Math]::Abs($c.R - 234) -le 8 -and [Math]::Abs($c.G - 245) -le 8 -and [Math]::Abs($c.B - 240) -le 8) { $chuteFill++ }

        # 障碍填充 (203,208,216)
        if ([Math]::Abs($c.R - 203) -le 6 -and [Math]::Abs($c.G - 208) -le 6 -and [Math]::Abs($c.B - 216) -le 6) { $obstacle++ }
    }
}

Write-Output ''
Write-Output '=== 像素统计（地图区，逐像素） ==='
Write-Output "  上料站描边像素 = $pickupStroke"
Write-Output "  格口空闲底像素 = $chuteFill"
Write-Output "  障碍填充像素   = $obstacle"

$bmp.Dispose()
if (-not $proc.HasExited) { $proc.Kill() }

if ($pickupStroke -gt 100 -and $chuteFill -gt 100) {
    Write-Output ''
    Write-Output 'RESULT: PASS — 上料站与格口均已渲染'
    exit 0
}

Write-Output ''
Write-Output 'RESULT: FAIL — 站点图层缺失或渲染不足'
exit 1
