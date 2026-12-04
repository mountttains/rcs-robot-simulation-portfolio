param(
    [string]$ExePath,
    [string]$OutDir
)

# 真实程序验证：朝向箭头方向与状态配色。
#
# 判据来自用户反馈「这个箭头是什么鬼」：箭头必须指向车头方向，不能斜挂在机身边缘。
# 走真实窗口 + 真实键盘消息，测的是产品实际画出来的像素。
#
# 已验证的期望值（Pose2D 约定：θ 从 +X 起算、顺时针为正，+Y 向下）：
#   θ=0°   指向右 →
#   θ=90°  指向下 ↓
#   θ=180° 指向左 ←
#   θ=270° 指向上 ↑
# 转动 90° 时车头应朝下，因此按 D（右转）后箭头应变成朝下。
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class ArrowNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder sb, int m);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public struct RECT { public int Left, Top, Right, Bottom; }

    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
}
"@
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

[void][ArrowNative]::SetProcessDPIAware()

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }

$scale = [ArrowNative]::GetDpiForWindow($h) / 96.0
Write-Host "PID=$($proc.Id) dpi scale=$scale"

# 窗口开大一些，机身像素才够多，箭头重心才测得稳。
[void][ArrowNative]::ShowWindow($h, 9)
[void][ArrowNative]::MoveWindow($h, 20, 20, [int](1600 * $scale), [int](1000 * $scale), $true)
[void][ArrowNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 2200

$winRect = New-Object ArrowNative+RECT
[void][ArrowNative]::GetWindowRect($h, [ref]$winRect)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top

# 画布 = 面积最大的非状态栏子窗口。
$canvasHandle = [IntPtr]::Zero
$canvasArea = 0
$enumCb = [ArrowNative+EnumProc]{
    param($hWnd, $lParam)
    $sb = New-Object System.Text.StringBuilder 256
    [void][ArrowNative]::GetClassName($hWnd, $sb, 256)
    if ($sb.ToString() -match 'statusbar') { return $true }
    $r = New-Object ArrowNative+RECT
    if ([ArrowNative]::GetWindowRect($hWnd, [ref]$r)) {
        $area = ($r.Right - $r.Left) * ($r.Bottom - $r.Top)
        if ($area -gt $script:canvasArea) {
            $script:canvasArea = $area
            $script:canvasHandle = $hWnd
        }
    }
    return $true
}
[void][ArrowNative]::EnumChildWindows($h, $enumCb, [IntPtr]::Zero)
if ($canvasHandle -eq [IntPtr]::Zero) { Write-Host 'FAIL: 未找到画布'; $proc.Kill(); exit 1 }

function Capture {
    $bmp = New-Object System.Drawing.Bitmap $winW, $winH
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    [void][ArrowNative]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    return $bmp
}

function PressKey([int]$virtualKey) {
    [void][ArrowNative]::PostMessage($canvasHandle, [ArrowNative]::WM_KEYDOWN, [IntPtr]$virtualKey, [IntPtr]0)
    Start-Sleep -Milliseconds 100
    [void][ArrowNative]::PostMessage($canvasHandle, [ArrowNative]::WM_KEYUP, [IntPtr]$virtualKey, [IntPtr]0)
    Start-Sleep -Milliseconds 700
}

function InvokeButton([string]$name) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($h) } catch { return $false }
    $nameCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty,
        $name)
    $typeCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $andCondition = New-Object System.Windows.Automation.AndCondition($nameCondition, $typeCondition)
    $button = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $andCondition)
    if ($null -eq $button) { return $false }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    return $true
}

# 机身色（六种状态）与白箭头。
function TestBodyColor([int]$r, [int]$g, [int]$b) {
    $colors = @(
        @(58,116,214), @(138,74,196), @(214,160,40),
        @(38,158,92), @(226,118,36), @(196,48,48)
    )
    foreach ($c in $colors) {
        if ([Math]::Abs($r - $c[0]) -le 12 -and [Math]::Abs($g - $c[1]) -le 12 -and [Math]::Abs($b - $c[2]) -le 12) { return $true }
    }
    return $false
}

# 在整窗里找机身包围盒（取最大的连通块，用采样点近似）。
function FindBodyBox($bmp) {
    $minX = [int]::MaxValue; $minY = [int]::MaxValue; $maxX = -1; $maxY = -1; $n = 0
    for ($y = 0; $y -lt $bmp.Height; $y += 1) {
        for ($x = 0; $x -lt $bmp.Width; $x += 1) {
            $c = $bmp.GetPixel($x, $y)
            if (TestBodyColor $c.R $c.G $c.B) {
                $n++
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    return @{ Count = $n; MinX = $minX; MinY = $minY; MaxX = $maxX; MaxY = $maxY }
}

# 量箭头重心相对机身中心的方向。
function MeasureArrow($bmp, $box) {
    $cx = ($box.MinX + $box.MaxX) / 2.0
    $cy = ($box.MinY + $box.MaxY) / 2.0
    $halfW = ($box.MaxX - $box.MinX) / 2.0
    $halfH = ($box.MaxY - $box.MinY) / 2.0

    $sumX = 0.0; $sumY = 0.0; $white = 0
    # 只在机身包围盒内找白像素，避免把状态栏白字算进来。
    for ($y = [int]$box.MinY; $y -le $box.MaxY; $y++) {
        for ($x = [int]$box.MinX; $x -le $box.MaxX; $x++) {
            $c = $bmp.GetPixel($x, $y)
            if ($c.R -gt 250 -and $c.G -gt 250 -and $c.B -gt 250) {
                $sumX += $x; $sumY += $y; $white++
            }
        }
    }
    if ($white -eq 0) { return @{ Ok = $false; White = 0; Cx = $cx; Cy = $cy } }

    $dx = ($sumX / $white) - $cx
    $dy = ($sumY / $white) - $cy
    $len = [Math]::Sqrt(($dx * $dx) + ($dy * $dy))
    if ($len -lt 0.001) { return @{ Ok = $false; White = $white; Cx = $cx; Cy = $cy } }
    return @{
        Ok = $true; White = $white
        Cx = $cx; Cy = $cy
        Ux = $dx / $len; Uy = $dy / $len
        HalfW = $halfW; HalfH = $halfH
    }
}

$results = [ordered]@{}

# 状态栏读朝向角度，作为「产品自己认为朝哪」的对照。
function GetHeadingDegrees {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($h) } catch { return $null }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($t in $texts) {
        $m = [regex]::Match($t.Current.Name, '朝向\s*(-?[\d.]+)°')
        if ($m.Success) { return [double]$m.Groups[1].Value }
    }
    return $null
}

# 期望单位向量（+X 右、+Y 下）。
function ExpectedUnit([double]$degrees) {
    $rad = $degrees * [Math]::PI / 180.0
    return @{ X = [Math]::Cos($rad); Y = [Math]::Sin($rad) }
}

if (-not (InvokeButton '开始仿真')) {
    Write-Host 'FAIL: 未找到“开始仿真”按钮'
    $proc.Kill()
    exit 1
}

$bmp0 = Capture
$box0 = FindBodyBox $bmp0
$m0 = MeasureArrow $bmp0 $box0
$deg0 = GetHeadingDegrees
Write-Host "[初始] bodyPixels=$($box0.Count) box=($($box0.MinX),$($box0.MinY))-($($box0.MaxX),$($box0.MaxY)) white=$($m0.White) 朝向=$deg0"

$results['画布上找到机器人机身'] = ($box0.Count -gt 100)
$results['机身内找到白色箭头'] = ($m0.White -gt 10)

if ($m0.Ok -and $null -ne $deg0) {
    $e = ExpectedUnit $deg0
    $dot = ($m0.Ux * $e.X) + ($m0.Uy * $e.Y)
    Write-Host ("[初始] 实测方向=({0:0.00},{1:0.00}) 期望=({2:0.00},{3:0.00}) 点积={4:0.000}" -f $m0.Ux, $m0.Uy, $e.X, $e.Y, $dot)
    $results['箭头指向与朝向一致(初始)'] = ($dot -gt 0.85)
} else {
    $results['箭头指向与朝向一致(初始)'] = $false
}
$bmp0.Save((Join-Path $OutDir 'arrow_initial.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp0.Dispose()

# 右转 90°，箭头应跟着转 90°。
PressKey 0x44   # VK_D
$bmp1 = Capture
$box1 = FindBodyBox $bmp1
$m1 = MeasureArrow $bmp1 $box1
$deg1 = GetHeadingDegrees
Write-Host "[右转后] white=$($m1.White) 朝向=$deg1"

$rotated = $false
if ($m1.Ok -and $null -ne $deg1) {
    $e1 = ExpectedUnit $deg1
    $dot1 = ($m1.Ux * $e1.X) + ($m1.Uy * $e1.Y)
    Write-Host ("[右转后] 实测方向=({0:0.00},{1:0.00}) 期望=({2:0.00},{3:0.00}) 点积={4:0.000}" -f $m1.Ux, $m1.Uy, $e1.X, $e1.Y, $dot1)
    $rotated = $dot1 -gt 0.85
}
$results['箭头随右转同步更新'] = $rotated
$bmp1.Save((Join-Path $OutDir 'arrow_turned.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp1.Dispose()

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== 朝向箭头与状态配色验收 ==='
if ($results.Count -eq 0) {
    Write-Host 'FAIL: 未收集到任何判据'
    exit 1
}

$allOk = $true
foreach ($k in $results.Keys) {
    $v = $results[$k]
    if (-not $v) { $allOk = $false }
    Write-Host ("  {0,-30} {1}" -f $k, $(if ($v) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
