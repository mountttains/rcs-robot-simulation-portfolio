param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 统计页实验导出入口的窗口级判据。
# 这里只验证元数据对话框及运行状态不变；文件选择器和最终落盘由 Core 导出测试覆盖。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class StatExportNative {
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint BM_CLICK = 0x00F5;
}
"@

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', 'stats') -PassThru
for ($i = 0; $i -lt 80; $i++) {
    Start-Sleep -Milliseconds 200
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
}

if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
    $proc.Kill()
    throw '主窗口未出现'
}

Start-Sleep -Milliseconds 1500
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

function FindByTypeAndName($type, [string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            $type),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function InvokeButton([string]$name) {
    $button = FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) { return $false }

    # 模态对话框里的 InvokePattern 会阻塞调用线程，因此投递 BM_CLICK 后立即返回。
    [void][StatExportNative]::PostMessage(
        [IntPtr]$button.Current.NativeWindowHandle,
        [StatExportNative]::BM_CLICK,
        [IntPtr]::Zero,
        [IntPtr]::Zero)
    return $true
}

function GetValue([string]$name) {
    $edit = FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) $name
    if ($null -eq $edit) { return $null }
    $pattern = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    return $pattern.Current.Value
}

function SetValue([string]$name, [string]$value) {
    $edit = FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) $name
    if ($null -eq $edit) { return $false }
    $pattern = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($value)
    return $true
}

$results = [ordered]@{}
$statusBefore = $null
foreach ($text in $root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text))) {
    if ($text.Current.Name -match '^仿真 .+ · .+ · .+$') {
        $statusBefore = $text.Current.Name
        break
    }
}

$opened = InvokeButton '导出实验'
Start-Sleep -Milliseconds 700

$experimentId = GetValue '实验编号'
$adrIds = GetValue '关联 ADR'
$notes = GetValue '备注'
$hasNext = $null -ne (FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) '下一步')
$hasCancel = $null -ne (FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) '取消')

$results['统计页导出按钮可打开元数据对话框'] = $opened -and $null -ne $experimentId
$results['实验编号默认值可追溯'] = $experimentId -eq 'EXP-0002'
$results['关联ADR默认值可追溯'] = $adrIds -eq 'ADR-0002'
$results['备注字段存在'] = $null -ne $notes
$results['下一步与取消按钮存在'] = $hasNext -and $hasCancel

$setExperimentId = SetValue '实验编号' 'EXP-0009'
$setAdrIds = SetValue '关联 ADR' 'ADR-0002, ADR-0008'
$results['实验编号与关联ADR可编辑'] = (
    $setExperimentId -and
    $setAdrIds -and
    (GetValue '实验编号') -eq 'EXP-0009' -and
    (GetValue '关联 ADR') -eq 'ADR-0002, ADR-0008')

$cancelled = InvokeButton '取消'
Start-Sleep -Milliseconds 500
$dialogClosed = $null -eq (FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) '实验编号')

$statusAfter = $null
foreach ($text in $root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text))) {
    if ($text.Current.Name -match '^仿真 .+ · .+ · .+$') {
        $statusAfter = $text.Current.Name
        break
    }
}

$proc.Refresh()
$results['取消不会改变仿真运行状态'] = (
    $cancelled -and
    $dialogClosed -and
    $statusBefore -eq $statusAfter)
$results['取消后进程仍存活'] = -not $proc.HasExited

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 500
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host '=== STAT 实验导出窗口入口验收结果 ==='
$allOk = $true
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-36} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}

if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
