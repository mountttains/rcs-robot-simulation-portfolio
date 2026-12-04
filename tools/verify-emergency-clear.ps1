param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 真实窗口验证：急停必须从运行态进入暂停态；清屏只清事件视图，不重建主窗口或仿真场景。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 150
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
}

if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
    $proc.Kill()
    throw '主窗口未出现。'
}

$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

function FindButton([string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
}

function InvokeButton([string]$name) {
    $button = FindButton $name
    if ($null -eq $button) { throw "未找到按钮：$name" }
    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function HasText([string]$value) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    foreach ($element in $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)) {
        if ($element.Current.Name.Contains($value, [StringComparison]::Ordinal)) {
            return $true
        }
    }
    return $false
}

function FindEventLog {
    foreach ($element in $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($element.Current.Name.StartsWith(
            '事件流',
            [StringComparison]::Ordinal)) {
            return $element
        }
    }
    return $null
}

$results = [ordered]@{}
$results['急停按钮存在'] = $null -ne (FindButton '急停全部车辆')
$results['清屏按钮存在'] = $null -ne (FindButton '清空运行记录')

InvokeButton '开始仿真'
Start-Sleep -Milliseconds 2500
$results['开始后进入运行态'] = HasText '运行中'

InvokeButton '急停全部车辆'
Start-Sleep -Milliseconds 2000
$results['急停后进入暂停态'] = HasText '已暂停'

$beforeClear = $root.Current.Name
InvokeButton '清空运行记录'
Start-Sleep -Milliseconds 500
$results['清屏后仿真仍暂停'] = HasText '已暂停'
$results['清屏不替换主窗口'] =
    $root.Current.Name -eq $beforeClear
$eventLog = FindEventLog
$results['清屏恢复空记录提示'] =
    $null -ne $eventLog -and
    $eventLog.Current.Name.Contains('当前 0 条')

Write-Host '=== 急停与清屏窗口回归 ==='
$failed = 0
foreach ($key in $results.Keys) {
    $passed = [bool]$results[$key]
    if (-not $passed) { $failed++ }
    $mark = if ($passed) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1}" -f $mark, $key)
}

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 500
if (-not $proc.HasExited) { $proc.Kill() }
if ($failed -gt 0) { exit 1 }
