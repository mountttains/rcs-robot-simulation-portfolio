param(
    [string]$ExePath,
    [string]$OutDir
)

# M1 运行验证：启动程序，捕获窗口，确认网格 + 机器人同时渲染，
# 并通过真实按键消息验证前进/左转/右转。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class M1NativeV2 {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
}
"@
[void][M1NativeV2]::SetProcessDPIAware()
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(15000)
Start-Sleep -Milliseconds 2000
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host '[FAIL] 无主窗口句柄'; exit 1 }
Write-Host "PID=$($proc.Id) title='$($proc.MainWindowTitle)'"

[void][M1NativeV2]::ShowWindow($h, 9)
# 窗口尺寸必须按 DPI 换算：程序内部尺寸是设计像素，在高 DPI 下会被放大，
# 且 MinimumSize 也按同比例放大（144 DPI 下 1040x700 设计尺寸钳制到 1560x1050）。
# 若此处仍按 96 DPI 的物理像素请求，实际窗口会被钳制到更大的最小值，
# 而侧栏、指标条等已按 1.5 倍变宽，画布反而比设计意图更窄，机器人像素数会跌到阈值以下。
$scale = [M1NativeV2]::GetDpiForWindow($h) / 96.0
[void][M1NativeV2]::MoveWindow($h, 60, 60, [int](1400 * $scale), [int](950 * $scale), $true)
[void][M1NativeV2]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

$winRect = New-Object M1NativeV2+RECT
[void][M1NativeV2]::GetWindowRect($h, [ref]$winRect)
$clientRect = New-Object M1NativeV2+RECT
[void][M1NativeV2]::GetClientRect($h, [ref]$clientRect)
$origin = New-Object M1NativeV2+POINT
[void][M1NativeV2]::ClientToScreen($h, [ref]$origin)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top

function Capture([string]$name) {
    $bmp = New-Object System.Drawing.Bitmap $winW, $winH
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [M1NativeV2]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    $bmp.Save((Join-Path $OutDir $name), [System.Drawing.Imaging.ImageFormat]::Png)
    return @{ Bitmap = $bmp; Ok = $ok }
}

function GetStatusText([IntPtr]$handle) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle) } catch { return '' }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    $parts = @()
    foreach ($t in $texts) { if ($t.Current.Name) { $parts += $t.Current.Name } }
    return ($parts -join ' | ')
}

# 找到画布控件句柄。keybd_event 走系统级注入，在无交互桌面/被过滤时会静默失效，
# 因此改用 PostMessage 直接投递 WM_KEYDOWN/WM_KEYUP 给画布，走的是同一套 WinForms 消息处理。
#
# 定位方式：取面积最大的子窗口，而不是 EnumChildWindows 的第一个。
# 早期版本按「非 statusbar 的第一个」取，M1 补充顶部参数面板后该面板排在画布之前，
# 于是把键盘消息投给了面板，导致 W/A/D 全部失效。画布是唯一铺满剩余客户区的控件，
# 按面积取对它既不依赖控件创建顺序，也不会因后续新增面板而再次失效。
$canvasHandle = [IntPtr]::Zero
$largestArea = 0
$enumCallback = [M1NativeV2+EnumProc]{
    param($hWnd, $lParam)
    $sb = New-Object System.Text.StringBuilder 256
    [void][M1NativeV2]::GetClassName($hWnd, $sb, 256)
    # 状态栏类名含 statusbar，明确排除；其余按面积取最大者
    if ($sb.ToString() -notmatch 'statusbar') {
        $r = New-Object M1NativeV2+RECT
        if ([M1NativeV2]::GetWindowRect($hWnd, [ref]$r)) {
            # RECT 字段名是 Left/Top/Right/Bottom，写错访问器会静默得到 0，导致永远选不中画布
            $area = ([int]$r.Right - [int]$r.Left) * ([int]$r.Bottom - [int]$r.Top)
            if ($area -gt $script:largestArea) {
                $script:largestArea = $area
                $script:canvasHandle = $hWnd
            }
        }
    }
    return $true
}
[void][M1NativeV2]::EnumChildWindows($h, $enumCallback, [IntPtr]::Zero)
if ($canvasHandle -eq [IntPtr]::Zero) {
    Write-Host '[FAIL] 未找到画布子窗口，无法投递键盘消息'
    $proc.Kill()
    exit 1
}
Write-Host "canvas hwnd=$canvasHandle (area=$largestArea)"

function SendKey([int]$virtualKey) {
    [void][M1NativeV2]::PostMessage($canvasHandle, [M1NativeV2]::WM_KEYDOWN, [IntPtr]$virtualKey, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 80
    [void][M1NativeV2]::PostMessage($canvasHandle, [M1NativeV2]::WM_KEYUP, [IntPtr]$virtualKey, [IntPtr]::Zero)
}

# 机器人机身色按调度状态不同（渲染层 BodyPaintFor）：
#   空闲 (58,116,214) / 执行中 (138,74,196) / 等待 (214,160,40)
#   已到达 (38,158,92) / 恢复中 (226,118,36) / 恢复失败 (196,48,48)
# 脚本必须认得全部状态色：只认蓝色的话，机器人一跑起来变成紫色，
# 判据就会误报「找不到机器人」。容差收紧到 14，避免把状态栏文字抗锯齿纳入。
function TestRobotBodyColor([int]$r, [int]$g, [int]$b, [int]$tol) {
    $colors = @(
        @(58, 116, 214), @(138, 74, 196), @(214, 160, 40),
        @(38, 158, 92), @(226, 118, 36), @(196, 48, 48)
    )
    foreach ($c in $colors) {
        if ([Math]::Abs($r - $c[0]) -le $tol -and [Math]::Abs($g - $c[1]) -le $tol -and [Math]::Abs($b - $c[2]) -le $tol) {
            return $true
        }
    }
    return $false
}

function FindRobotPixels($bmp) {
    $count = 0; $sumX = 0; $sumY = 0
    for ($y = 0; $y -lt $bmp.Height; $y++) {
        for ($x = 0; $x -lt $bmp.Width; $x++) {
            $c = $bmp.GetPixel($x, $y)
            if (TestRobotBodyColor $c.R $c.G $c.B 14) {
                $count++; $sumX += $x; $sumY += $y
            }
        }
    }
    if ($count -eq 0) { return @{ Count = 0; X = 0; Y = 0 } }
    return @{ Count = $count; X = [int]($sumX / $count); Y = [int]($sumY / $count) }
}

$results = [ordered]@{}

# ---------- 1. 启动即渲染网格 + 机器人 ----------
$shot = Capture 'm1_initial.png'
$bmp = $shot.Bitmap
$robot = FindRobotPixels $bmp
$statusInitial = GetStatusText $h
Write-Host "[initial] robotPixels=$($robot.Count) centroid=($($robot.X),$($robot.Y))"
Write-Host "[initial] status: $statusInitial"
$results['启动后渲染机器人'] = ($robot.Count -gt 50)
$results['状态栏显示机器人'] = ($statusInitial -match '机器人 R01')
$bmp.Dispose()

# ---------- 2. 按 W 前进一格 ----------
SendKey 0x57                                               # W
Start-Sleep -Milliseconds 3000

$shot2 = Capture 'm1_after_forward.png'
$bmp2 = $shot2.Bitmap
$robot2 = FindRobotPixels $bmp2
$statusAfterForward = GetStatusText $h
Write-Host "[forward] robotPixels=$($robot2.Count) centroid=($($robot2.X),$($robot2.Y))"
Write-Host "[forward] status: $statusAfterForward"
# 初始在 (15,15) 朝北，前进后应为 (14,15)：重心应上移约一个格距（当前缩放约 27px）。
# 用「上移超过 10px」作为判据，既排除抗锯齿抖动，也不依赖精确格距。
$movedUp = ($robot2.Y -lt $robot.Y - 10)
Write-Host "[forward] centroid shift: dY=$($robot2.Y - $robot.Y) px (expect about -27)"
# 初始朝北，前进后行号应减 1、列号不变。基准从状态栏实测的初始格取，
# 不写死具体坐标：机器人起点会随默认地图（是否带障碍）调整，
# 把期望值写成 (14,15) 会让脚本在地图一改就误报，掩盖真实回归。
$cellInitial = [regex]::Match($statusInitial, '格\((\d+),\s*(\d+)\)')
$results['W 键前进（位置改变）'] = ($robot2.Count -gt 50) -and $movedUp
$cellAfterForward = [regex]::Match($statusAfterForward, '格\((\d+),\s*(\d+)\)')
$results['前进后格坐标正确'] = $cellInitial.Success -and $cellAfterForward.Success -and
    ([int]$cellAfterForward.Groups[1].Value -eq ([int]$cellInitial.Groups[1].Value - 1)) -and
    ([int]$cellAfterForward.Groups[2].Value -eq [int]$cellInitial.Groups[2].Value)
$bmp2.Dispose()

# ---------- 3. 按 D 右转 ----------
$headingBefore = [regex]::Match($statusAfterForward, '朝向(\S)')
SendKey 0x44                                              # D
Start-Sleep -Milliseconds 1000

$statusAfterTurn = GetStatusText $h
$headingAfter = [regex]::Match($statusAfterTurn, '朝向(\S)')
Write-Host "[turn right] status: $statusAfterTurn"
Write-Host "[turn right] heading $($headingBefore.Groups[1].Value) -> $($headingAfter.Groups[1].Value)"
# 朝北右转应为东
$results['D 键右转（北→东）'] = $headingAfter.Success -and $headingAfter.Groups[1].Value -eq '东'

$shot3 = Capture 'm1_after_turn.png'
$shot3.Bitmap.Dispose()

# ---------- 4. 按 A 左转回北 ----------
SendKey 0x41                                              # A
Start-Sleep -Milliseconds 1000

$statusAfterLeft = GetStatusText $h
$headingLeft = [regex]::Match($statusAfterLeft, '朝向(\S)')
Write-Host "[turn left] status: $statusAfterLeft"
$results['A 键左转（东→北）'] = $headingLeft.Success -and $headingLeft.Groups[1].Value -eq '北'

# ---------- 5. 速度与加速度显示 ----------
$results['状态栏显示速度/加速度'] = ($statusAfterLeft -match '速度 \d+\.\d\d / 1\.50 m/s') -and
    ($statusAfterLeft -match '加速度 2\.0 m/s²')

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== M1 运行验证结果 ==='
$allOk = $true
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-24} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
