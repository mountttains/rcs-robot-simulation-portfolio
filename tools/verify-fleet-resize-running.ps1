param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class FleetResizeNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
}
"@

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }

function StopApp([System.Diagnostics.Process]$process) {
    if ($null -eq $process -or $process.HasExited) { return }
    $process.CloseMainWindow() | Out-Null
    if ($process.WaitForExit(2000)) { return }
    $process.Kill()
    $process.WaitForExit(2000) | Out-Null
}

function FindElement(
    [System.Windows.Automation.AutomationElement]$root,
    [System.Windows.Automation.ControlType]$type,
    [string]$name
) {
    return $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                $type),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                $name)))
}

function GetUiText([System.Windows.Automation.AutomationElement]$root) {
    return ($root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text)) |
        ForEach-Object { $_.Current.Name }) -join ' | '
}

function InvokeButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name
) {
    $button = FindElement $root ([System.Windows.Automation.ControlType]::Button) $name
    if ($null -eq $button) { return $false }
    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    return $true
}

$proc = $null
$startedAt = Get-Date
try {
    $proc = Start-Process -FilePath $ExePath -ArgumentList @(
        '--view', 'settings') -PassThru
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 150
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '设置页主窗口未出现'
    }

    $root = $null
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 200
        try {
            $root = [System.Windows.Automation.AutomationElement]::FromHandle(
                $proc.MainWindowHandle)
        }
        catch {
            $root = $null
        }
        if ($null -ne $root) { break }
    }
    if ($null -eq $root) { throw '设置页辅助功能树未就绪' }

    $started = InvokeButton $root '开始仿真'
    $before = GetUiText $root
    $startedRunning =
        $started -and
        $before -match '仿真\s+[0-9.]+\s*s\s*·\s*1×\s*·\s*运行中'

    $countInput = FindElement $root ([System.Windows.Automation.ControlType]::Edit) '车辆数量输入'
    if ($null -eq $countInput) { throw '未找到车辆数量输入' }
    $valuePattern = $countInput.GetCurrentPattern(
        [System.Windows.Automation.ValuePattern]::Pattern)
    $countInput.SetFocus()
    $valuePattern.SetValue('8')
    Start-Sleep -Milliseconds 150
    [void][FleetResizeNative]::PostMessage(
        [IntPtr]$countInput.Current.NativeWindowHandle,
        [FleetResizeNative]::WM_KEYDOWN,
        [IntPtr]0x0D,
        [IntPtr]::Zero)
    [void][FleetResizeNative]::PostMessage(
        [IntPtr]$countInput.Current.NativeWindowHandle,
        [FleetResizeNative]::WM_KEYUP,
        [IntPtr]0x0D,
        [IntPtr]::Zero)

    $after = ''
    for ($i = 0; $i -lt 25; $i++) {
        Start-Sleep -Milliseconds 200
        $after = GetUiText $root
        if ($after -match '机器人 R08\s*·') { break }
    }

    $openedMonitor = InvokeButton $root '前往监控页选择当前操作车辆'
    $monitor = ''
    for ($i = 0; $i -lt 25; $i++) {
        Start-Sleep -Milliseconds 200
        $monitor = GetUiText $root
        if ($monitor -match '业务态势\s*\|\s*8\s*车\s*·') { break }
    }

    $results = [ordered]@{
        '开始前仿真处于运行中' = $startedRunning
        '运行中可设置目标车辆数' =
            $valuePattern.Current.Value -eq '8'
        '运行中调整后当前车辆为R08' =
            $after -match '机器人 R08\s*·'
        '运行中调整不中断仿真' =
            $after -match '仿真\s+[0-9.]+\s*s\s*·\s*1×\s*·\s*运行中'
        '监控页同步显示8车且仍在运行' =
            $openedMonitor -and
            ($monitor -match '业务态势\s*\|\s*8\s*车\s*·') -and
            ($monitor -match '仿真\s+[0-9.]+\s*s\s*·\s*1×\s*·\s*运行中')
        '窗口进程保持响应' = $proc.Responding -and -not $proc.HasExited
    }

    Write-Host "[fleet-resize-running] before: $before"
    Write-Host "[fleet-resize-running] after: $after"
    Write-Host "[fleet-resize-running] monitor: $monitor"
    Write-Host '=== 运行中车队调整验收结果 ==='
    $allOk = $true
    foreach ($key in $results.Keys) {
        $passed = [bool]$results[$key]
        if (-not $passed) { $allOk = $false }
        Write-Host ("  {0,-32} {1}" -f $key, $(if ($passed) { 'PASS' } else { 'FAIL' }))
    }
    if (-not $allOk) { exit 1 }
    Write-Host 'ALL PASS'
}
finally {
    StopApp $proc
    Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue |
        Where-Object { $_.StartTime -ge $startedAt.AddSeconds(-2) } |
        Stop-Process -Force -ErrorAction SilentlyContinue
}

exit 0
