param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 真实窗口验证：单车急停只锁定选中车辆，不暂停其他车辆；恢复后解除锁定。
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
InvokeButton '开始仿真'
Start-Sleep -Milliseconds 2000
$results['仿真进入运行态'] = HasText '运行中'
$results['单车急停入口存在'] = $null -ne (FindButton '急停机器人 R01')

InvokeButton '急停机器人 R01'
Start-Sleep -Milliseconds 1200
$results['目标车进入急停锁定'] = HasText '急停锁定'
$results['其他仿真仍运行'] = HasText '运行中'
$results['恢复入口出现'] =
    $null -ne (FindButton '解除机器人 R01 的急停锁定')

InvokeButton '解除机器人 R01 的急停锁定'
Start-Sleep -Milliseconds 1200
$results['解除后退出急停锁定'] = -not (HasText '急停锁定')

Write-Host '=== 单车急停窗口回归 ==='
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
