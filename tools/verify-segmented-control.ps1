param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# SegmentedControl 的跨使用点窗口判据：
# - 仿真倍速选项可定位、可切换，状态栏反映倍速；
# - 任务筛选选项可定位，并真实改变任务表可见行。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class SegmentNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));
}
"@

function StartView([string]$view) {
    Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue |
        Stop-Process -Force
    $process = Start-Process `
        -FilePath $ExePath `
        -ArgumentList @('--view', $view) `
        -PassThru `
        -WindowStyle Normal

    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 200
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            Start-Sleep -Milliseconds 800
            return [pscustomobject]@{
                Process = $process
                Root = [System.Windows.Automation.AutomationElement]::FromHandle(
                    $process.MainWindowHandle)
            }
        }
    }

    if (-not $process.HasExited) {
        $process.Kill()
    }
    throw "视图 $view 的主窗口未出现"
}

function StopView($view) {
    if (-not $view.Process.HasExited) {
        $view.Process.Kill()
    }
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
    $button = FindElement $root ([System.Windows.Automation.ControlType]::Button) $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        return $false
    }
    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
    return $true
}

function ClickElement(
    [System.Windows.Automation.AutomationElement]$element) {
    $bounds = $element.Current.BoundingRectangle
    $lParam = [SegmentNative]::MakeLParam(
        [int]($bounds.Width / 2),
        [int]($bounds.Height / 2))
    [void][SegmentNative]::PostMessage(
        [IntPtr]$element.Current.NativeWindowHandle,
        [SegmentNative]::WM_LBUTTONDOWN,
        [IntPtr]1,
        $lParam)
    [void][SegmentNative]::PostMessage(
        [IntPtr]$element.Current.NativeWindowHandle,
        [SegmentNative]::WM_LBUTTONUP,
        [IntPtr]::Zero,
        $lParam)
    Start-Sleep -Milliseconds 400
}

function GetText(
    [System.Windows.Automation.AutomationElement]$root) {
    $parts = @()
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    foreach ($item in $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)) {
        if ($item.Current.Name) {
            $parts += $item.Current.Name
        }
    }
    return ($parts -join ' | ')
}

function WaitForText(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$pattern,
    [int]$timeoutMs = 6000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetText $root) -match $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

function GetVisibleTaskIds(
    [System.Windows.Automation.AutomationElement]$root) {
    $ids = @()
    foreach ($match in [regex]::Matches((GetText $root), '(T\d{4})\s*·')) {
        $ids += $match.Groups[1].Value
    }
    return $ids
}

$results = [ordered]@{}
$monitor = $null
$tasks = $null
try {
    $monitor = StartView 'monitor'
    $one = FindElement $monitor.Root ([System.Windows.Automation.ControlType]::RadioButton) '1×'
    $two = FindElement $monitor.Root ([System.Windows.Automation.ControlType]::RadioButton) '2×'
    $four = FindElement $monitor.Root ([System.Windows.Automation.ControlType]::RadioButton) '4×'
    $results['监控页暴露三个倍速选项'] = (
        $null -ne $one -and $null -ne $two -and $null -ne $four)

    if ($null -ne $two) {
        ClickElement $two
    }
    $results['选择2倍速后状态栏更新'] = WaitForText $monitor.Root '· 2× ·' 3000
    if ($null -ne $four) {
        ClickElement $four
    }
    $results['选择4倍速后状态栏更新'] = WaitForText $monitor.Root '· 4× ·' 3000
    if ($null -ne $one) {
        ClickElement $one
    }
    $results['恢复1倍速'] = WaitForText $monitor.Root '· 1× ·' 3000
    StopView $monitor
    $monitor = $null

    $tasks = StartView 'tasks'
    $started = InvokeButton $tasks.Root '开始仿真'
    $firstCreated = InvokeButton $tasks.Root '派发模拟任务'
    $firstCompleted = WaitForText $tasks.Root 'T0001\s*·\s*已完成' 120000

    $secondCreated = InvokeButton $tasks.Root '派发模拟任务'
    Start-Sleep -Milliseconds 1200
    $results['任务场景准备完成'] = (
        $started -and $firstCreated -and $firstCompleted -and $secondCreated)

    $completedFilter = FindElement $tasks.Root ([System.Windows.Automation.ControlType]::RadioButton) '已完成'
    $activeFilter = FindElement $tasks.Root ([System.Windows.Automation.ControlType]::RadioButton) '执行中'
    $exceptionFilter = FindElement $tasks.Root ([System.Windows.Automation.ControlType]::RadioButton) '异常'
    $allFilter = FindElement $tasks.Root ([System.Windows.Automation.ControlType]::RadioButton) '全部'
    $results['任务页暴露四个筛选选项'] = (
        $null -ne $completedFilter -and
        $null -ne $activeFilter -and
        $null -ne $exceptionFilter -and
        $null -ne $allFilter)

    if ($null -ne $completedFilter) {
        ClickElement $completedFilter
    }
    Start-Sleep -Milliseconds 500
    $completedIds = @(GetVisibleTaskIds $tasks.Root)
    Write-Host "[filter] completed: $($completedIds -join ',')"
    $results['已完成筛选只显示已完成任务'] = (
        $completedIds.Count -eq 1 -and $completedIds[0] -eq 'T0001')

    if ($null -ne $activeFilter) {
        ClickElement $activeFilter
    }
    Start-Sleep -Milliseconds 500
    $activeIds = @(GetVisibleTaskIds $tasks.Root)
    Write-Host "[filter] active: $($activeIds -join ',')"
    $results['执行中筛选只显示执行中任务'] = (
        $activeIds.Count -eq 1 -and $activeIds[0] -eq 'T0002')

    if ($null -ne $exceptionFilter) {
        ClickElement $exceptionFilter
    }
    Start-Sleep -Milliseconds 500
    $exceptionIds = @(GetVisibleTaskIds $tasks.Root)
    Write-Host "[filter] exception: $($exceptionIds -join ',')"
    $results['异常筛选为空'] = ($exceptionIds.Count -eq 0)

    if ($null -ne $allFilter) {
        ClickElement $allFilter
    }
    Start-Sleep -Milliseconds 500
    $allIds = @(GetVisibleTaskIds $tasks.Root)
    Write-Host "[filter] all: $($allIds -join ',')"
    $results['全部筛选恢复两个任务'] = (
        $allIds.Count -eq 2 -and
        $allIds -contains 'T0001' -and
        $allIds -contains 'T0002')
}
finally {
    if ($null -ne $monitor) {
        StopView $monitor
    }
    if ($null -ne $tasks) {
        StopView $tasks
    }
}

Write-Host '=== SegmentedControl 跨使用点验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }
    Write-Host ("  {0,-36} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
