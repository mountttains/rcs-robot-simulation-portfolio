param(
    [string]$ExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class UiBlockNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint BM_CLICK = 0x00F5;
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
$process = Start-Process `
    -FilePath $ExePath `
    -ArgumentList @('--view', 'monitor', '--test-ui-block-on-start-ms', '1100') `
    -PassThru `
    -WindowStyle Normal

try {
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 200
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
    }

    if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
    }

    Start-Sleep -Milliseconds 1200
    $root = [System.Windows.Automation.AutomationElement]::FromHandle(
        $process.MainWindowHandle)
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            '开始仿真'))
    $button = $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        throw '无法找到“开始仿真”按钮'
    }

    [void][UiBlockNative]::PostMessage(
        [IntPtr]$button.Current.NativeWindowHandle,
        [UiBlockNative]::BM_CLICK,
        [IntPtr]::Zero,
        [IntPtr]::Zero)

    # UI handler sleeps 1100 ms. Wait longer; host ticks should already be advancing.
    Start-Sleep -Milliseconds 1700
    $texts = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text))
    $status = ($texts | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | '
    $match = [regex]::Match($status, '仿真\s+([0-9.]+)\s+s')
    $seconds = if ($match.Success) { [double]$match.Groups[1].Value } else { -1.0 }

    $process.Refresh()
    $results = [ordered]@{
        'Windows 仿真秒数可读取' = $match.Success
        'UI 阻塞期间宿主继续推进' = $seconds -ge 0.8
        'UI 阻塞后进程仍存活' = -not $process.HasExited
    }
}
finally {
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
    }
}

Write-Host '=== UI 阻塞与 SIM 推进验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }

    Write-Host ("  {0,-30} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
