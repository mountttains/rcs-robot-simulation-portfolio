# 抓取指定颜色的机器人球体并裁剪放大，用于视觉评审。
# 用法：pwsh -NoProfile -File tools/capture-ball.ps1 -Color yellow|blue|green|red
param(
    [ValidateSet('blue', 'green', 'yellow', 'red')]
    [string]$Color = 'yellow',
    [int]$MaxSeconds = 90
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class BallNative {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@ -ErrorAction SilentlyContinue

# 各状态的目标色（由 UiTheme 的 Agv* 四色给出），以及「是否命中该颜色」的判定。
$profiles = @{
    blue   = @{ R = 58;  G = 116; B = 214; Name = '空闲蓝' }
    green  = @{ R = 38;  G = 158; B = 92;  Name = '载货绿' }
    yellow = @{ R = 214; G = 160; B = 40;  Name = '卸货黄' }
    red    = @{ R = 196; G = 48;  B = 48;  Name = '死锁红' }
}

$profile = $profiles[$Color]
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

# 画布区域（窗口坐标）。实测地图画布从 y=273 起，右侧面板之前结束于 x≈1150。
$canvasLeft = 120; $canvasTop = 273; $canvasRight = 1150; $canvasBottom = 890

function Test-Target([System.Drawing.Color]$c) {
    # 机身是 86% 不透明的球，实际像素是状态色与地图底的混合，
    # 因此按「相对关系」而不是绝对 RGB 判定：目标通道最突出，其余两通道被背景拉高。
    $dr = [Math]::Abs($c.R - $profile.R)
    $dg = [Math]::Abs($c.G - $profile.G)
    $db = [Math]::Abs($c.B - $profile.B)
    return ($dr -lt 70) -and ($dg -lt 70) -and ($db -lt 70) -and
           ($c.R -gt 30) -and ($c.G -gt 30) -and ($c.B -gt 30)
}

$deadline = (Get-Date).AddSeconds($MaxSeconds)
$found = $false

while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 1200
    if ($proc.HasExited) { break }

    $h = $proc.MainWindowHandle
    $rect = New-Object BallNative+RECT
    [void][BallNative]::GetWindowRect($h, [ref]$rect)
    $bmp = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][BallNative]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $g.Dispose()

    # 逐像素找种子，再用 11×11 邻域密度排除格口边框这类细线。
    for ($py = $canvasTop; $py -lt $canvasBottom -and -not $found; $py += 2) {
        for ($px = $canvasLeft; $px -lt $canvasRight; $px += 2) {
            if (-not (Test-Target $bmp.GetPixel($px, $py))) { continue }

            $hits = 0
            for ($dy = -5; $dy -le 5; $dy += 2) {
                for ($dx = -5; $dx -le 5; $dx += 2) {
                    if (Test-Target $bmp.GetPixel($px + $dx, $py + $dy)) { $hits++ }
                }
            }

            if ($hits -lt 22) { continue }

            Write-Output "命中 $($profile.Name) 球体 @ ($px,$py) 邻域命中=$hits"

            $crop = New-Object System.Drawing.Bitmap 240, 240
            $g2 = [System.Drawing.Graphics]::FromImage($crop)
            $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
            $src = New-Object System.Drawing.Rectangle ($px - 30), ($py - 30), 60, 60
            $dst = New-Object System.Drawing.Rectangle 0, 0, 240, 240
            $g2.DrawImage($bmp, $dst, $src, [System.Drawing.GraphicsUnit]::Pixel)
            $g2.Dispose()

            $outPath = Join-Path $repo "ball-$Color.png"
            $crop.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
            $crop.Dispose()
            Write-Output "saved $outPath"

            $found = $true
            break
        }
    }

    $bmp.Dispose()
}

if (-not $found) { Write-Output "未在 $MaxSeconds 秒内捕获 $($profile.Name)" }

if (-not $proc.HasExited) { $proc.Kill() }
