param(
    [string]$ExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Release\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$MapPath = 'D:\Projects\RcsRobotSimulation\docs\maps\sorting-showcase.json'
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class MapImportGateNative {
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint BM_CLICK = 0x00F5;
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}
if (-not (Test-Path -LiteralPath $MapPath)) {
    throw "未找到地图文件：$MapPath"
}

$proc = Start-Process -FilePath $ExePath -ArgumentList @(
    '--wes-loopback', '5399',
    '--wes-tcp-events', '5400',
    '--wes-udp-observations', '5401'
) -PassThru

try {
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
    }

    Start-Sleep -Milliseconds 1200
    $root = [System.Windows.Automation.AutomationElement]::FromHandle(
        $proc.MainWindowHandle)

    function FindByName(
        [System.Windows.Automation.AutomationElement]$Scope,
        [string]$Name,
        [System.Windows.Automation.ControlType]$Type
    ) {
        $condition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                $Type),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                $Name))
        return $Scope.FindFirst(
            [System.Windows.Automation.TreeScope]::Descendants,
            $condition)
    }

    function InvokeButton(
        [System.Windows.Automation.AutomationElement]$Button
    ) {
        if ($null -eq $Button -or -not $Button.Current.IsEnabled) {
            return $false
        }

        [void][MapImportGateNative]::PostMessage(
            [IntPtr]$Button.Current.NativeWindowHandle,
            [MapImportGateNative]::BM_CLICK,
            [IntPtr]::Zero,
            [IntPtr]::Zero)
        return $true
    }

    $results = [ordered]@{}
    $results['默认打开地图导入页'] =
        $null -ne (FindByName $root '地图导入与场景' (
            [System.Windows.Automation.ControlType]::Text))
    $importButton = FindByName $root '导入 JSON 地图' (
        [System.Windows.Automation.ControlType]::Button)
    $results['导入按钮可用'] =
        $null -ne $importButton -and $importButton.Current.IsEnabled
    $results['导入前监控地图不可见'] =
        $null -eq (FindByName $root '场地布局' (
            [System.Windows.Automation.ControlType]::Text))

    $openInvoked = InvokeButton $importButton
    Start-Sleep -Milliseconds 800
    $root = [System.Windows.Automation.AutomationElement]::FromHandle(
        $proc.MainWindowHandle)
    $pathEdit = FindByName $root '地图文件路径' (
        [System.Windows.Automation.ControlType]::Edit)
    $pathSet = $null -ne $pathEdit
    if ($pathSet) {
        $value = $pathEdit.GetCurrentPattern(
            [System.Windows.Automation.ValuePattern]::Pattern)
        $value.SetValue($MapPath)
    }
    $confirm = FindByName $root '确定地图文件路径' (
        [System.Windows.Automation.ControlType]::Button)
    $confirmInvoked = InvokeButton $confirm

    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Milliseconds 250
        $root = [System.Windows.Automation.AutomationElement]::FromHandle(
            $proc.MainWindowHandle)
        if ($null -ne (FindByName $root '场地布局' (
                [System.Windows.Automation.ControlType]::Text))) {
            break
        }
    }

    $results['导入成功后自动进入监控页'] = (
        $openInvoked -and
        $pathSet -and
        $confirmInvoked -and
        $null -ne (FindByName $root '场地布局' (
            [System.Windows.Automation.ControlType]::Text)))

    $proc.Refresh()
    $results['导入后进程仍存活'] = -not $proc.HasExited
}
finally {
    if ($null -ne $proc -and -not $proc.HasExited) {
        $proc.CloseMainWindow() | Out-Null
        Start-Sleep -Milliseconds 600
        $proc.Refresh()
        if (-not $proc.HasExited) {
            $proc.Kill()
        }
    }
}

Write-Host '=== 地图导入门禁窗口验收结果 ==='
$allOk = $true
if ($results.Count -ne 5) {
    $allOk = $false
    Write-Host "FAIL: 判据数量为 $($results.Count)，期望 5"
}
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) {
        $allOk = $false
    }
    Write-Host ("  {0,-28} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}

if (-not $allOk) {
    exit 1
}
Write-Host 'ALL PASS'
exit 0
