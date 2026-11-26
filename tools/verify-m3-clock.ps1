param(
    [string]$ExePath = 'd:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$OutDir = 'd:\Projects\RcsRobotSimulation\docs\07-assets\m3-shots'
)

# 时间基准验证（设计方案 9.4.1）：单格运动耗时必须与运动学理论值一致。
#
# ---- 本脚本能证明什么、不能证明什么（实测结论，务必先读）----
#
# 它**不能**在本机区分「按实测时间补算」与「按常量 33ms 推算」两种实现。
# 2026-11-25 做过反向实验：把循环改回旧实现后重跑，本脚本仍然 ALL PASS，实测均值
# 0.723 s（新实现 0.797 s），相对理论值 0.742 s 只差 3%，落在判据区间内。
# 反推原因：WinForms Timer 走 SetTimer，分辨率受系统时钟 15.6 ms 限制，
# 请求 33 ms 实际被向上取整到 3 × 15.6 ≈ 46.8 ms；而旧实现每轮固定推进 1 tick = 50 ms，
# 两者只差约 6.8%。也就是说**在这台机器上旧的常量推算恰好接近正确**，缺陷被掩盖了。
#
# 缺陷真正发作的场景是「UI 线程被拖慢」：定时器实际间隔一旦拉长到 200 ms，
# 旧实现仍然只推进 50 ms（慢 4 倍），新实现会按实测时间补算（受单轮上限约束）。
# 该场景目前只有单元测试覆盖（SimulationClockTests 的 Advance_LongTick_ClampsToMaxSteps），
# **尚未做窗口级验证**，属未验证项。
#
# 因此本脚本的实际定位是：**运动学一致性的回归守卫**——单格耗时一旦偏离物理值，
# 说明运动推进、步长或时间量纲出了问题。它不承担「证明时钟修复生效」的职责。
#
# ---- 判据 ----
#   前进一格的实际耗时 ≈ 单格 0.55 m 在给定加速度下跑完的时间，是与帧率无关的纯物理量：
#   理论值 v = sqrt(2as) = sqrt(2×2×0.55) ≈ 1.483 m/s（未达 1.5 上限），
#   恒加速走完 s 的时间 t = sqrt(2s/a) = sqrt(1.1/2) ≈ 0.742 s。

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ClockNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
[void][ClockNative]::SetProcessDPIAware()
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $ExePath)) { Write-Host "[FAIL] 找不到可执行文件：$ExePath"; exit 1 }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(15000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host '[FAIL] 无主窗口句柄'; exit 1 }

[void][ClockNative]::ShowWindow($h, 9)
$scale = [ClockNative]::GetDpiForWindow($h) / 96.0
[void][ClockNative]::MoveWindow($h, 40, 40, [int](1420 * $scale), [int](980 * $scale), $true)
[void][ClockNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

# 画布定位：按面积取最大的子窗口。类名不可靠（SKControl 在运行期不暴露该字样），
# 而按「面积最大」取既不依赖控件创建顺序，也不会因后续新增面板而失效——同 verify-m1.ps1。
$script:canvasHandle = [IntPtr]::Zero
$script:largestArea = 0
$cb = [ClockNative+EnumProc]{
    param($child, $param)
    $sb = New-Object System.Text.StringBuilder 256
    [void][ClockNative]::GetClassName($child, $sb, 256)
    if ($sb.ToString() -notmatch 'statusbar') {
        $r = New-Object ClockNative+RECT
        if ([ClockNative]::GetWindowRect($child, [ref]$r)) {
            $area = ([int]$r.Right - [int]$r.Left) * ([int]$r.Bottom - [int]$r.Top)
            if ($area -gt $script:largestArea) {
                $script:largestArea = $area
                $script:canvasHandle = $child
            }
        }
    }
    return $true
}
[void][ClockNative]::EnumChildWindows($h, $cb, [IntPtr]::Zero)
if ($script:canvasHandle -eq [IntPtr]::Zero) { Write-Host '[FAIL] 找不到画布子窗口'; Get-Process -Id $proc.Id | Stop-Process -Force; exit 1 }
Write-Host "canvas hwnd=$($script:canvasHandle) area=$($script:largestArea)"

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

function GetRobotCell([string]$statusText) {
    $m = [regex]::Match($statusText, '格\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return "$($m.Groups[1].Value),$($m.Groups[2].Value)"
}

function GetRobotState([string]$statusText) {
    $m = [regex]::Match($statusText, '机器人 R\d+ · (\S+)')
    if (-not $m.Success) { return '' }
    return $m.Groups[1].Value
}

# 一次「前进一格」的耗时：从投递 W 到状态回到空闲。
# 用空闲回落而不是「位置变化」作终点：位置在起步第一帧就变了，那只能测到调度延迟。
function MeasureSingleStep([IntPtr]$canvas) {
    [void][ClockNative]::PostMessage($canvas, [ClockNative]::WM_KEYDOWN, [IntPtr]0x57, [IntPtr]0)
    Start-Sleep -Milliseconds 30
    [void][ClockNative]::PostMessage($canvas, [ClockNative]::WM_KEYUP, [IntPtr]0x57, [IntPtr]0)

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $sawMoving = $false
    while ($sw.ElapsedMilliseconds -lt 8000) {
        Start-Sleep -Milliseconds 20
        $state = GetRobotState (GetStatusText $h)
        if ($state -eq '移动中') { $sawMoving = $true }
        if ($sawMoving -and $state -eq '空闲') {
            $sw.Stop()
            return [pscustomobject]@{ Seconds = $sw.Elapsed.TotalSeconds; Moving = $true }
        }
    }
    $sw.Stop()
    return [pscustomobject]@{ Seconds = $sw.Elapsed.TotalSeconds; Moving = $sawMoving }
}

$results = [ordered]@{}

# 起步朝向固定为北，连按多次 W 应连续向北走格，每次都是完整一格。
#
# 次数上限由地图决定：起点在第 20 行，默认地图第 15 行是整行墙，
# 因此最多向北走 4 格（20 → 16），第 5 次会被障碍拒绝并进入「被阻挡」状态，
# 那不是时间基准的问题。取 4 次既贴着上限，又留一格余量。
#
# 为什么不用 2 次就够：单次测量的调度开销（数毫秒）在单次里占比可观，
# 而「常量推算」造成的系统性速率偏差会随次数线性放大，多测几次才能把它从噪声里分出来。
$samples = @()
for ($i = 0; $i -lt 4; $i++) {
    $sample = MeasureSingleStep $script:canvasHandle
    Write-Host ("[sample {0}] moving={1} elapsed={2:N3}s" -f ($i + 1), $sample.Moving, $sample.Seconds)
    $samples += $sample
}

$validSamples = @($samples | Where-Object { $_.Moving })
$results['四次前进均完成一格'] = ($validSamples.Count -eq 4)

if ($validSamples.Count -eq 4) {
    $times = $validSamples | ForEach-Object { $_.Seconds }
    $mean = ($times | Measure-Object -Average).Average

    # 理论耗时 sqrt(2s/a) = sqrt(2×0.55/2) ≈ 0.742 s。
    #
    # 区间定在 [0.85, 1.25] 倍。这不是为了区分两种时钟实现（那件事本脚本做不到，见文件头），
    # 而是守卫运动学正确性：量纲错（把 0.55 当像素）、步长错、加速度没生效，
    # 都会把耗时推出这个区间。实测新实现比值 1.07、旧实现 0.97，两者都应通过。
    $theoretical = 0.742
    $ratio = $mean / $theoretical
    $lowerBound = $theoretical * 0.85
    $upperBound = $theoretical * 1.25

    Write-Host ("[timing] theoretical={0:N3}s mean={1:N3}s ratio={2:N2} bounds=[{3:N3}, {4:N3}]" -f $theoretical, $mean, $ratio, $lowerBound, $upperBound)

    $results['单格耗时与运动学理论值一致'] = ($mean -ge $lowerBound) -and ($mean -le $upperBound)

    # 重复动作的离散度。离散主要来自调度与测量开销，不是时钟实现差异；
    # 超过 0.35 s 说明有一轮明显变慢，通常是 UI 线程被拖拽或分辨率恶化，需要单独排查。
    $spread = ($times | Measure-Object -Maximum).Maximum -
              ($times | Measure-Object -Minimum).Minimum
    Write-Host ("[timing] spread={0:N3}s" -f $spread)
    $results['重复动作耗时不发散'] = ($spread -le 0.35)
}
else {
    $results['单格耗时与运动学理论值一致'] = $false
    $results['重复动作耗时不发散'] = $false
}

$proc.Refresh()
$results['全程进程存活'] = (-not $proc.HasExited)

Write-Host ''
Write-Host '=== 时间基准（运动学一致性）验收结果 ==='
$failed = 0
foreach ($k in $results.Keys) {
    $ok = $results[$k]
    if (-not $ok) { $failed++ }
    Write-Host ("  {0}  {1}" -f $k, $(if ($ok) { 'PASS' } else { 'FAIL' }))
}

Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host ''
if ($failed -gt 0) { Write-Host 'FAIL'; exit 1 } else { Write-Host 'ALL PASS'; exit 0 }
