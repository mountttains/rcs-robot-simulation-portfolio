param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 监控页布局回归：业务态势栏默认收起，可通过地图标题栏切换；展开后车辆行可见。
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

$results = [ordered]@{}
$results['右侧栏默认打开'] =
    $null -ne (FindButton '隐藏业务态势侧栏')

InvokeButton '隐藏业务态势侧栏'
Start-Sleep -Milliseconds 500
$results['右侧栏可收起'] =
    $null -ne (FindButton '显示业务态势侧栏')

InvokeButton '显示业务态势侧栏'
Start-Sleep -Milliseconds 300
$results['右侧栏可再次展开'] =
    $null -ne (FindButton '隐藏业务态势侧栏')
$results['展开后显示车辆列表'] = HasText 'R01 · 空闲'

Write-Host '=== 监控页布局窗口回归 ==='
$failed = 0
foreach ($key in $results.Keys) {
    $passed = [bool]$results[$key]
    if (-not $passed) { $failed++ }
    $mark = if ($passed) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1}" -f $mark, $key)
}

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 400
if (-not $proc.HasExited) { $proc.Kill() }
if ($failed -gt 0) { exit 1 }
