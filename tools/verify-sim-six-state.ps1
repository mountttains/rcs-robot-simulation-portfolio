param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SimStateNative {
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint BM_CLICK = 0x00F5;
}
"@

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', 'monitor') -PassThru
try {
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }

    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { throw '主窗口未出现' }
    Start-Sleep -Milliseconds 1500
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

    function FindButton([string]$name) {
        $condition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                $name))
        return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    }

    function InvokeButton([string]$name) {
        $button = FindButton $name
        if ($null -eq $button -or -not $button.Current.IsEnabled) { return $false }
        [void][SimStateNative]::PostMessage(
            [IntPtr]$button.Current.NativeWindowHandle,
            [SimStateNative]::BM_CLICK,
            [IntPtr]::Zero,
            [IntPtr]::Zero)
        return $true
    }

    function GetRunStatus {
        $texts = $root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text))
        foreach ($text in $texts) {
            $match = [regex]::Match(
                $text.Current.Name,
                '^仿真\s+([0-9.]+)\s+s\s+·\s+\d+×\s+·\s+(.+)$')
            if ($match.Success) {
                return @{
                    Seconds = [double]$match.Groups[1].Value
                    Text = $match.Groups[2].Value
                }
            }
        }
        return $null
    }

    function WaitStatus([string]$status, [int]$timeoutMs = 4000) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
            $current = GetRunStatus
            if ($null -ne $current -and $current.Text -eq $status) { return $current }
            Start-Sleep -Milliseconds 50
        }
        return $null
    }

    $results = [ordered]@{}
    $initial = GetRunStatus
    $stepInitial = FindButton '单步推进一个固定tick'
    $results['装载后为Stopped且单步禁用'] = (
        $null -ne $initial -and
        $initial.Text -eq '未运行' -and
        $null -ne $stepInitial -and
        -not $stepInitial.Current.IsEnabled)

    $started = InvokeButton '开始仿真'
    $running = WaitStatus '运行中'
    $results['开始仿真进入Running'] = $started -and $null -ne $running

    $pausedInvoked = InvokeButton '暂停仿真'
    $paused = WaitStatus '已暂停'
    $stepPaused = FindButton '单步推进一个固定tick'
    $results['暂停进入Paused并启用单步'] = (
        $pausedInvoked -and
        $null -ne $paused -and
        $null -ne $stepPaused -and
        $stepPaused.Current.IsEnabled)

    $beforeStep = if ($null -ne $paused) { $paused.Seconds } else { $initial.Seconds }
    $stepInvocations = 0
    for ($i = 0; $i -lt 10; $i++) {
        if (InvokeButton '单步推进一个固定tick') { $stepInvocations++ }
        [void](WaitStatus '已暂停', 1500)
    }
    $afterStep = WaitStatus '已暂停'
    $stepDelta = if ($null -ne $afterStep) { $afterStep.Seconds - $beforeStep } else { -1 }
    $results['单步每次推进一个tick并回Paused'] = (
        $stepInvocations -eq 10 -and
        $stepDelta -ge 0.35 -and
        $stepDelta -le 0.65)

    $stopInvoked = InvokeButton '停止'
    $stopped = WaitStatus '未运行'
    $results['停止经屏障回到Stopped'] = $stopInvoked -and $null -ne $stopped

    $restartInvoked = InvokeButton '开始仿真'
    $restarted = WaitStatus '运行中'
    $results['停止后再次开始重建场景'] = (
        $restartInvoked -and
        $null -ne $restarted -and
        $restarted.Seconds -lt 1.0)

    $proc.Refresh()
    $results['状态切换后进程仍存活'] = -not $proc.HasExited
}
finally {
    Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
}

Write-Host '=== SIM 六态与单步窗口验收结果 ==='
$allOk = $true
if ($results.Count -lt 7) {
    Write-Host "FAIL: 判据数量不完整，实际 $($results.Count) / 期望 7"
    $allOk = $false
}
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-34} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}

if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
