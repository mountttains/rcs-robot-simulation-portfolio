param(
    [string]$ExePath,
    [string]$OutDir
)

# M1 补充项运行验证：参数面板（速度/加速度滑块）、自动演示、停止按钮。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class M1UiNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr param);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
}
"@
[void][M1UiNative]::SetProcessDPIAware()
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(15000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host '[FAIL] 无主窗口句柄'; exit 1 }

[void][M1UiNative]::ShowWindow($h, 9)
# 尺寸按 DPI 换算，理由同 verify-m1.ps1：程序内尺寸是设计像素，会随 DPI 放大。
$scale = [M1UiNative]::GetDpiForWindow($h) / 96.0
[void][M1UiNative]::MoveWindow($h, 40, 40, [int](1400 * $scale), [int](980 * $scale), $true)
[void][M1UiNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

$winRect = New-Object M1UiNative+RECT
[void][M1UiNative]::GetWindowRect($h, [ref]$winRect)
$clientRect = New-Object M1UiNative+RECT
[void][M1UiNative]::GetClientRect($h, [ref]$clientRect)
$origin = New-Object M1UiNative+POINT
[void][M1UiNative]::ClientToScreen($h, [ref]$origin)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top

function GetStatusText([IntPtr]$handle) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle) } catch { return '' }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    $parts = @()
    foreach ($t in $texts) { if ($t.Current.Name) { $parts += $t.Current.Name } }
    return ($parts -join ' | ')
}

# 通过 UIA 找按钮与滑块，比硬编码坐标稳健（布局微调不会让脚本失效）
function FindUiElement([IntPtr]$handle, $controlType, [string]$nameLike) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle) } catch { return $null }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($e in $all) {
        if ($e.Current.Name -like $nameLike) { return $e }
    }
    return $null
}

function InvokeElement([IntPtr]$handle, $controlType, [string]$nameLike) {
    $e = FindUiElement $handle $controlType $nameLike
    if ($null -eq $e) { return $false }
    try {
        $pattern = $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        return $true
    } catch {
        try {
            $sel = $e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            $sel.Select()
            return $true
        } catch { return $false }
    }
}

$results = [ordered]@{}

# ---------- 1. 参数面板控件存在 ----------
$speedLabel = FindUiElement $h ([System.Windows.Automation.ControlType]::Text) '速度*'
$accelLabel = FindUiElement $h ([System.Windows.Automation.ControlType]::Text) '加速度*'
$demoButton = FindUiElement $h ([System.Windows.Automation.ControlType]::Button) '自动演示'
$stopButton = FindUiElement $h ([System.Windows.Automation.ControlType]::Button) '停止'
$sliders = @()
try {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Slider)
    $sliders = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
} catch { }

Write-Host "[controls] 速度标签=$($null -ne $speedLabel) 加速度标签=$($null -ne $accelLabel) 演示按钮=$($null -ne $demoButton) 停止按钮=$($null -ne $stopButton) 滑块数=$($sliders.Count)"
$results['参数面板含速度/加速度控件'] = ($null -ne $speedLabel) -and ($null -ne $accelLabel) -and ($sliders.Count -ge 2)
$results['参数面板含演示与停止按钮'] = ($null -ne $demoButton) -and ($null -ne $stopButton)

# ---------- 2. 用键盘调节加速度滑块，验证状态栏跟随 ----------
# WinForms TrackBar 不暴露 UIA RangeValue 模式（实测报「不支持的模式」），
# 因此改为给滑块投递方向键消息：这是 TrackBar 的原生键盘交互路径，
# 与用户手动按方向键完全等价。
function AdjustSliderByKey($slider, [int]$keyCode, [int]$times) {
    if ($null -eq $slider) { return $false }
    $hwnd = [IntPtr]$slider.Current.NativeWindowHandle
    if ($hwnd -eq [IntPtr]::Zero) { return $false }
    try {
        $slider.SetFocus()
        Start-Sleep -Milliseconds 200
    } catch { }
    for ($i = 0; $i -lt $times; $i++) {
        [void][M1UiNative]::PostMessage($hwnd, [M1UiNative]::WM_KEYDOWN, [IntPtr]$keyCode, [IntPtr]0)
        Start-Sleep -Milliseconds 40
        [void][M1UiNative]::PostMessage($hwnd, [M1UiNative]::WM_KEYUP, [IntPtr]$keyCode, [IntPtr]0)
        Start-Sleep -Milliseconds 40
    }
    return $true
}

$statusBefore = GetStatusText $h
Write-Host "[before] $statusBefore"

if ($sliders.Count -ge 2) {
    # 第二个滑块是加速度。每次方向键步进 SmallChange = 1，即 0.1 m/s²。
    $adjusted = AdjustSliderByKey $sliders[1] 0x27 40   # VK_RIGHT × 40 => +4.0 m/s²
    Write-Host "[accel slider] key adjust dispatched=$adjusted"
    Start-Sleep -Milliseconds 1500
}
$statusAfterAccel = GetStatusText $h
$accelAfter = [regex]::Match($statusAfterAccel, '加速度 ([\d.]+) m/s²')
Write-Host "[after accel] $statusAfterAccel"
$results['滑块调整加速度生效'] = $accelAfter.Success -and ([double]$accelAfter.Groups[1].Value -gt 2.0)

# ---------- 3. 点击「自动演示」，机器人应开始移动 ----------
InvokeElement $h ([System.Windows.Automation.ControlType]::Button) '自动演示' | Out-Null
Start-Sleep -Milliseconds 2500
$statusDemo = GetStatusText $h
Write-Host "[demo] $statusDemo"
$results['自动演示使机器人移动'] = ($statusDemo -match '移动中')

# 演示期间截图留证
$bmp = New-Object System.Drawing.Bitmap $winW, $winH
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [M1UiNative]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save((Join-Path $OutDir 'm1_demo_running.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host "[demo] screenshot saved, PrintWindow=$ok"

# ---------- 4. 点击「停止」，应回到空闲 ----------
InvokeElement $h ([System.Windows.Automation.ControlType]::Button) '停止' | Out-Null
Start-Sleep -Milliseconds 1200
$statusStop = GetStatusText $h
Write-Host "[stop] $statusStop"
$results['停止按钮使机器人空闲'] = ($statusStop -match '空闲') -and ($statusStop -match '速度 0\.00')

# ---------- 5. 图形仍然正常渲染（网格 + 机器人都在） ----------
$bmp2 = New-Object System.Drawing.Bitmap $winW, $winH
$g2 = [System.Drawing.Graphics]::FromImage($bmp2)
$hdc2 = $g2.GetHdc()
[void][M1UiNative]::PrintWindow($h, $hdc2, 2)
$g2.ReleaseHdc($hdc2); $g2.Dispose()
$bmp2.Save((Join-Path $OutDir 'm1_after_stop.png'), [System.Drawing.Imaging.ImageFormat]::Png)

$robotPixels = 0
for ($y = 0; $y -lt $bmp2.Height; $y += 2) {
    for ($x = 0; $x -lt $bmp2.Width; $x += 2) {
        $c = $bmp2.GetPixel($x, $y)
        # 机身色随调度状态变化，必须按全部状态色匹配（详见 SkiaRobotRenderer.BodyPaintFor）。
        $isBody = $false
        foreach ($rgb in @(@(58,116,214), @(138,74,196), @(214,160,40), @(38,158,92), @(226,118,36), @(196,48,48))) {
            if ([Math]::Abs($c.R - $rgb[0]) -le 14 -and [Math]::Abs($c.G - $rgb[1]) -le 14 -and [Math]::Abs($c.B - $rgb[2]) -le 14) {
                $isBody = $true
                break
            }
        }
        if ($isBody) { $robotPixels++ }
    }
}
$bmp2.Dispose()
Write-Host "[render] robot pixels (step=2) = $robotPixels"
$results['停止后仍正常渲染机器人'] = ($robotPixels -gt 20)

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== M1 补充项验证结果 ==='
$allOk = $true
foreach ($k in $results.Keys) {
    $v = $results[$k]
    if (-not $v) { $allOk = $false }
    Write-Host ("  {0,-26} {1}" -f $k, $(if ($v) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
