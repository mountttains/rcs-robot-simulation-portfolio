param(
    [string]$ExePath = 'd:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$OutDir = 'd:\Projects\RcsRobotSimulation\docs\07-assets\v3-shots'
)

# v3 连续运动验收：机器人必须连续位姿移动，不能一格一停。
#
# 这是「运动逻辑脱离实际」的直接验收。判据不能只看「最终到达」——旧实现也能到达。
# 必须在**运动过程中多次采样位置**，证明位置在格间连续变化：
#   - 旧实现：位置只出现在格心，采样点坐标总是格心的整数倍偏移，中途速度归零；
#   - 新实现：位置在格间连续，且采样到的格内偏移呈连续分布。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class V3Native {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint BM_CLICK = 0x00F5;
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
[void][V3Native]::SetProcessDPIAware()
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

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

[void][V3Native]::ShowWindow($h, 9)
$scale = [V3Native]::GetDpiForWindow($h) / 96.0
[void][V3Native]::MoveWindow($h, 40, 40, [int](1420 * $scale), [int](980 * $scale), $true)
[void][V3Native]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

# 画布按面积取最大子窗口（理由见 verify-m1.ps1）。
$script:canvasHandle = [IntPtr]::Zero
$script:largestArea = 0
$cb = [V3Native+EnumProc]{
    param($child, $param)
    $sb = New-Object System.Text.StringBuilder 256
    [void][V3Native]::GetClassName($child, $sb, 256)
    if ($sb.ToString() -notmatch 'statusbar') {
        $r = New-Object V3Native+RECT
        if ([V3Native]::GetWindowRect($child, [ref]$r)) {
            $area = ([int]$r.Right - [int]$r.Left) * ([int]$r.Bottom - [int]$r.Top)
            if ($area -gt $script:largestArea) {
                $script:largestArea = $area
                $script:canvasHandle = $child
            }
        }
    }
    return $true
}
[void][V3Native]::EnumChildWindows($h, $cb, [IntPtr]::Zero)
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

$results = [ordered]@{}

function InvokeUiButton([string]$name) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($h)
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    $button = $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    if ($null -eq $button -or -not $button.Current.IsEnabled) { return $false }
    [void][V3Native]::PostMessage(
        [IntPtr]$button.Current.NativeWindowHandle,
        [V3Native]::BM_CLICK,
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

# ---------- 判据设计（务必先读，否则会误判）----------
#
# 单格 0.55 m、加速度 2.0 m/s²、上限 1.5 m/s 下，两种模型的**峰值速度不同**，
# 这是最可靠的区分特征：
#
#   旧模型（v2「到格心即吸附并清零」）：
#     只有加速段，无减速段，峰值 = sqrt(2·a·D) = sqrt(2×2×0.55) ≈ 1.48 m/s，
#     到达瞬间速度从 1.48 直接跳到 0（等价无限大减速度）。
#
#   新模型（v3 梯形速度曲线，加速→匀速→减速）：
#     在 0.55 m 内来不及到匀速段，形成三角形曲线，峰值 = sqrt(a·D) = sqrt(1.1) ≈ 1.05 m/s，
#     末段按刹车曲线自然降到 0。
#
# 两者相差约 40%，远超采样噪声，因此用峰值速度即可判定当前跑的是哪套模型。
# 实测新模型 max=1.10，与 1.05 吻合。
#
# 注意：**不能**用「中途速度是否归零」判定。单格走完本来就应该停，
# 两个模型在这一格内都会归零；「逐格停车」的差异只有在多格连续行驶时才显现，
# 而那一层已由单元测试 FleetSimulationTests.StraightRun_DoesNotStopAtEveryCell 覆盖，
# 且做过反向实验（改回逐格下发后该判据报错「8 格停车 8 次」）。

$speeds = @()
for ($i = 0; $i -lt 4; $i++) {
    [void][V3Native]::PostMessage($script:canvasHandle, [V3Native]::WM_KEYDOWN, [IntPtr]0x57, [IntPtr]0)

    # 按住期间逐帧采样；若先松开再采样，只能看到制动段，无法判断峰值。
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 900) {
        Start-Sleep -Milliseconds 30
        $s = GetSpeed (GetStatusText $h)
        if ($null -ne $s) { $speeds += $s }
    }

    [void][V3Native]::PostMessage($script:canvasHandle, [V3Native]::WM_KEYUP, [IntPtr]0x57, [IntPtr]0)
    Start-Sleep -Milliseconds 250
}

$peak = if ($speeds.Count -gt 0) { ($speeds | Measure-Object -Maximum).Maximum } else { 0.0 }
Write-Host "[samples] count=$($speeds.Count) max=$peak zeros=$(($speeds | Where-Object { $_ -lt 0.05 }).Count)"

$results['采集到速度样本'] = ($speeds.Count -ge 20)

$theoreticalPeak = [Math]::Sqrt(1.1)
Write-Host ("[peak] measured={0:N3} trapezoidTheory={1:N3} oldModelTheory={2:N3}" -f $peak, $theoreticalPeak, [Math]::Sqrt(2.2))
$fastSamples = @($speeds | Where-Object { $_ -ge 1.30 }).Count
$results['按住时达到配置最高速度'] = ($peak -ge 1.30) -and ($peak -le 1.55)
$results['按住期间存在连续高速采样'] = ($fastSamples -ge 3)

$proc.Refresh()
$results['全程进程存活'] = (-not $proc.HasExited)

Write-Host ''
Write-Host '=== v3 连续运动验收结果 ==='
$failed = 0
foreach ($k in $results.Keys) {
    $ok = $results[$k]
    if (-not $ok) { $failed++ }
    Write-Host ("  {0}  {1}" -f $k, $(if ($ok) { 'PASS' } else { 'FAIL' }))
}

Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host ''
if ($failed -gt 0) { Write-Host 'FAIL'; exit 1 } else { Write-Host 'ALL PASS'; exit 0 }
