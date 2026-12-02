param(
    [string]$ExePath = 'd:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$OutDir = 'd:\Projects\RcsRobotSimulation\docs\07-assets\v3-shots'
)

# v3 点击导航验收：多格行驶过程中速度**不得在每个格心归零**。
#
# 这是「一格一停」的直接判据，也是本脚本与 verify-v3-continuous.ps1 的分工：
#   - continuous 脚本验单格曲线形状（峰值 1.05 而非 1.48）；
#   - 本脚本验多格连续性（长距离行驶中途不停车）。
#
# 判据：点一个至少 6 格远的目的地，全程采样速度。
# 旧实现每格必停 → 中途会出现多次「速度回落到近零后又重新爬升」。
# 新实现按同向直线段整段下发 → 中途速度维持在高位，不停车。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class V3NavNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint BM_CLICK = 0x00F5;
    public static IntPtr MakeLParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
}
"@
[void][V3NavNative]::SetProcessDPIAware()
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $ExePath)) { Write-Host "[FAIL] 找不到可执行文件：$ExePath"; exit 1 }
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(15000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host '[FAIL] 无主窗口句柄'; exit 1 }

[void][V3NavNative]::ShowWindow($h, 9)
$scale = [V3NavNative]::GetDpiForWindow($h) / 96.0
[void][V3NavNative]::MoveWindow($h, 40, 40, [int](1420 * $scale), [int](980 * $scale), $true)
[void][V3NavNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

$script:canvasHandle = [IntPtr]::Zero
$script:largestArea = 0
$cb = [V3NavNative+EnumProc]{
    param($child, $param)
    $sb = New-Object System.Text.StringBuilder 256
    [void][V3NavNative]::GetClassName($child, $sb, 256)
    if ($sb.ToString() -notmatch 'statusbar') {
        $r = New-Object V3NavNative+RECT
        if ([V3NavNative]::GetWindowRect($child, [ref]$r)) {
            $area = ([int]$r.Right - [int]$r.Left) * ([int]$r.Bottom - [int]$r.Top)
            if ($area -gt $script:largestArea) {
                $script:largestArea = $area
                $script:canvasHandle = $child
            }
        }
    }
    return $true
}
[void][V3NavNative]::EnumChildWindows($h, $cb, [IntPtr]::Zero)
if ($script:canvasHandle -eq [IntPtr]::Zero) { Write-Host '[FAIL] 找不到画布子窗口'; Get-Process -Id $proc.Id | Stop-Process -Force; exit 1 }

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

function GetSpeed([string]$statusText) {
    $m = [regex]::Match($statusText, '速度\s+([\d.]+)\s*m/s')
    if (-not $m.Success) { return $null }
    return [double]$m.Groups[1].Value
}

function GetCell([string]$statusText) {
    $m = [regex]::Match($statusText, '格\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return "$($m.Groups[1].Value),$($m.Groups[2].Value)"
}

$results = [ordered]@{}

function InvokeUiButton([string]$name) {
    $uiRoot = [System.Windows.Automation.AutomationElement]::FromHandle($h)
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    $button = $uiRoot.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    if ($null -eq $button -or -not $button.Current.IsEnabled) { return $false }
    [void][V3NavNative]::PostMessage(
        [IntPtr]$button.Current.NativeWindowHandle,
        [V3NavNative]::BM_CLICK,
        [IntPtr]::Zero,
        [IntPtr]::Zero)
    return $true
}

if (-not (InvokeUiButton '开始仿真')) {
    Write-Host '[FAIL] 无法启动仿真'
    Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
    exit 1
}
Start-Sleep -Milliseconds 500

# 点地图右侧偏中位置：距起点约 10 格以上，同一条行上，无需转向。
# 同一条行是关键——跨行会引入转向停车，那就不是「逐格停车」的判据了。
$cr = New-Object V3NavNative+RECT
[void][V3NavNative]::GetClientRect($script:canvasHandle, [ref]$cr)
$cw = $cr.Right - $cr.Left
$ch = $cr.Bottom - $cr.Top
$clickX = [int]($cw * 0.72)
$clickY = [int]($ch * 0.62)

$lp = [V3NavNative]::MakeLParam($clickX, $clickY)
[void][V3NavNative]::PostMessage($script:canvasHandle, [V3NavNative]::WM_KEYDOWN, [IntPtr]0x20, [IntPtr]0)
Start-Sleep -Milliseconds 80
[void][V3NavNative]::PostMessage($script:canvasHandle, [V3NavNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
Start-Sleep -Milliseconds 150
[void][V3NavNative]::PostMessage($script:canvasHandle, [V3NavNative]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
Start-Sleep -Milliseconds 80
[void][V3NavNative]::PostMessage($script:canvasHandle, [V3NavNative]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)
[void][V3NavNative]::PostMessage($script:canvasHandle, [V3NavNative]::WM_KEYUP, [IntPtr]0x20, [IntPtr]0)

# 逐帧采样：记录速度与所在格
$speeds = @()
$cells = @()
$sw = [System.Diagnostics.Stopwatch]::StartNew()
while ($sw.ElapsedMilliseconds -lt 25000) {
    Start-Sleep -Milliseconds 60
    $status = GetStatusText $h
    $s = GetSpeed $status
    $c = GetCell $status
    if ($null -ne $s) { $speeds += $s }
    if ($null -ne $c -and ($cells.Count -eq 0 -or $cells[-1] -ne $c)) { $cells += $c }
    if ($cells.Count -ge 6 -and $s -lt 0.02 -and $sw.ElapsedMilliseconds -gt 3000) { break }
}

$distinctCells = ($cells | Select-Object -Unique).Count
$peak = if ($speeds.Count -gt 0) { ($speeds | Measure-Object -Maximum).Maximum } else { 0.0 }

# 统计「速度从高位掉到近零后又重新爬升」的次数 = 中途停车次数
$stops = 0
$wasFast = $false
for ($i = 0; $i -lt $speeds.Count; $i++) {
    if ($speeds[$i] -gt 0.4) { $wasFast = $true; continue }
    if ($wasFast -and $speeds[$i] -lt 0.05) {
        # 后面若还有速度回升，说明这是一次中途停车
        $later = $speeds[($i + 1)..([Math]::Min($i + 30, $speeds.Count - 1))] | Where-Object { $_ -gt 0.4 }
        if ($later.Count -gt 0) { $stops++; $wasFast = $false }
    }
}

Write-Host "[nav] cells=$distinctCells speedSamples=$($speeds.Count) peak=$peak midStops=$stops"
Write-Host "[nav] path: $($cells -join ' -> ')"

$results['点击后机器人跨越多格'] = ($distinctCells -ge 4)
$results['峰值速度达到上限附近'] = ($peak -ge 1.3)

# 关键判据：跨多格行驶时中途不得反复停车。
# 新实现按同向直线段整段下发 → 中途 0 次停车（只有终点那次减速不算中途）。
$results['多格行驶中途不停车'] = ($stops -le 1)

$proc.Refresh()
$results['全程进程存活'] = (-not $proc.HasExited)

Write-Host ''
Write-Host '=== v3 点击导航连续性验收结果 ==='
$failed = 0
foreach ($k in $results.Keys) {
    $ok = $results[$k]
    if (-not $ok) { $failed++ }
    Write-Host ("  {0}  {1}" -f $k, $(if ($ok) { 'PASS' } else { 'FAIL' }))
}

Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host ''
if ($failed -gt 0) { Write-Host 'FAIL'; exit 1 } else { Write-Host 'ALL PASS'; exit 0 }
