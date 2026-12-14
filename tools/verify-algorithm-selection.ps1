param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 路径规划算法窗口判据：
# - 默认选中 A*；
# - Stopped 状态下切换 Dijkstra 会重建场景；
# - Running 状态下算法选项禁用，尝试切换不会改变实际算法。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class AlgorithmSelectionNative
{
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(
        uint flags,
        uint dx,
        uint dy,
        uint data,
        UIntPtr extraInfo);

    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

function FindElement(
    [System.Windows.Automation.AutomationElement]$root,
    [System.Windows.Automation.ControlType]$type,
    [string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            $type),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
}

function InvokeButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name) {
    $button = FindElement `
        $root `
        ([System.Windows.Automation.ControlType]::Button) `
        $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        return $false
    }

    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
    return $true
}

function ClickElement(
    [System.Windows.Automation.AutomationElement]$element,
    [System.Diagnostics.Process]$process) {
    $bounds = $element.Current.BoundingRectangle
    [void][AlgorithmSelectionNative]::SetForegroundWindow(
        $process.MainWindowHandle)
    [void][AlgorithmSelectionNative]::SetCursorPos(
        [int]($bounds.Left + ($bounds.Width / 2)),
        [int]($bounds.Top + ($bounds.Height / 2)))
    Start-Sleep -Milliseconds 100
    [AlgorithmSelectionNative]::mouse_event(
        [AlgorithmSelectionNative]::MOUSEEVENTF_LEFTDOWN,
        0,
        0,
        0,
        [UIntPtr]::Zero)
    [AlgorithmSelectionNative]::mouse_event(
        [AlgorithmSelectionNative]::MOUSEEVENTF_LEFTUP,
        0,
        0,
        0,
        [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 600
}

function GetAccessibleText(
    [System.Windows.Automation.AutomationElement]$root) {
    $parts = [System.Collections.Generic.List[string]]::new()
    foreach ($element in $root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($element.Current.Name) {
            $parts.Add($element.Current.Name)
        }

        try {
            $value = $element.GetCurrentPattern(
                [System.Windows.Automation.ValuePattern]::Pattern)
            if ($value.Current.Value) {
                $parts.Add($value.Current.Value)
            }
        }
        catch {
        }
    }

    return ($parts -join ' | ')
}

function WaitForText(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$pattern,
    [int]$timeoutMs = 8000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetAccessibleText $root) -match $pattern) {
            return $true
        }

        Start-Sleep -Milliseconds 100
    }

    return $false
}

function GetAlgorithmHelpText(
    [System.Windows.Automation.AutomationElement]$root) {
    $label = FindElement `
        $root `
        ([System.Windows.Automation.ControlType]::Text) `
        '当前路径规划算法 ID'
    if ($null -eq $label) {
        return $null
    }

    return $label.Current.HelpText
}

function WaitForAlgorithm(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$algorithmId,
    [int]$timeoutMs = 8000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetAlgorithmHelpText $root) -match $algorithmId) {
            return $true
        }

        Start-Sleep -Milliseconds 100
    }

    return $false
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue |
    Stop-Process -Force
$process = $null
try {
    $process = Start-Process `
        -FilePath $ExePath `
        -ArgumentList @('--view', 'settings') `
        -PassThru `
        -WindowStyle Normal

    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 150
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
    }
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
    }

    Start-Sleep -Milliseconds 800
    $root = [System.Windows.Automation.AutomationElement]::FromHandle(
        $process.MainWindowHandle)
    $aStar = FindElement `
        $root `
        ([System.Windows.Automation.ControlType]::RadioButton) `
        'A*（当前默认）'
    $dijkstra = FindElement `
        $root `
        ([System.Windows.Automation.ControlType]::RadioButton) `
        'Dijkstra（实验候选）'

    $results = [ordered]@{}
    $results['AStar 与 Dijkstra 选项可定位'] = (
        $null -ne $aStar -and $null -ne $dijkstra)
    $results['默认实际算法为 AStar'] = (
        (WaitForAlgorithm $root 'AStar') -and
        $aStar.Current.HelpText -eq '已选中')
    $results['停止态算法选项可用'] = (
        $null -ne $dijkstra -and $dijkstra.Current.IsEnabled)

    if ($null -ne $dijkstra) {
        ClickElement $dijkstra $process
    }
    $results['停止态切换 Dijkstra 并重建'] = (
        (WaitForAlgorithm $root 'Dijkstra') -and
        $dijkstra.Current.HelpText -eq '已选中' -and
        (WaitForText $root '仿真 0\.0 s · 1× · 未运行'))

    $results['开始仿真'] = InvokeButton $root '开始仿真'
    $results['仿真进入运行中'] = WaitForText `
        $root `
        '仿真\s+[0-9.]+\s*s\s*·\s*1×\s*·\s*运行中' `
        10000
    Start-Sleep -Milliseconds 500
    $results['运行中算法选项禁用'] = (
        $null -ne $aStar -and
        $null -ne $dijkstra -and
        -not $aStar.Current.IsEnabled -and
        -not $dijkstra.Current.IsEnabled)

    if ($null -ne $aStar) {
        ClickElement $aStar $process
    }
    Start-Sleep -Milliseconds 500
    $results['运行中切换被拒绝且仍为 Dijkstra'] = (
        (WaitForAlgorithm $root 'Dijkstra') -and
        -not ((GetAlgorithmHelpText $root) -match 'AStar'))
    $process.Refresh()
    $results['全程进程存活'] = -not $process.HasExited
}
finally {
    if ($null -ne $process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
    }
}

Write-Host '=== 路径规划算法选择窗口验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }

    Write-Host ("  {0,-34} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
