param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [string]$OutDir,
    [ValidateSet('rejected', 'timedout', 'disconnected', 'unresponsive')]
    [string]$FailureMode = 'rejected',
    [ValidateRange(-1, 1000000)][long]$FailureCount = -1
)

$ErrorActionPreference = 'Stop'

# Debug 窗口验收：注入指定设备故障后，手动 W 不得造成移动，
# 且同一失败事实必须同时出现在事件流和当前机器人状态行中。
$expectedDeviceCode = switch ($FailureMode) {
    'rejected' { 'DEVICE_REJECTED' }
    'timedout' { 'DEVICE_TIMED_OUT' }
    'disconnected' { 'DEVICE_DISCONNECTED' }
    'unresponsive' { 'DEVICE_UNRESPONSIVE' }
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class DeviceFailureNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder sb, int m);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const int VK_W = 0x57;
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

function FindButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name
) {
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

function GetUiText([System.Windows.Automation.AutomationElement]$root) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    return ($root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition) | ForEach-Object { $_.Current.Name }) -join ' | '
}

function FindCanvas([IntPtr]$windowHandle) {
    $script:deviceCanvasHandle = [IntPtr]::Zero
    $script:deviceCanvasArea = 0
    $callback = [DeviceFailureNative+EnumProc]{
        param($childHandle, $state)
        $className = New-Object System.Text.StringBuilder 256
        [void][DeviceFailureNative]::GetClassName($childHandle, $className, 256)
        if ($className.ToString() -match 'statusbar') { return $true }
        $rect = New-Object DeviceFailureNative+RECT
        if ([DeviceFailureNative]::GetWindowRect($childHandle, [ref]$rect)) {
            $area = ($rect.Right - $rect.Left) * ($rect.Bottom - $rect.Top)
            if ($area -gt $script:deviceCanvasArea) {
                $script:deviceCanvasArea = $area
                $script:deviceCanvasHandle = $childHandle
            }
        }
        return $true
    }
    [void][DeviceFailureNative]::EnumChildWindows(
        $windowHandle,
        $callback,
        [IntPtr]::Zero)
    return $script:deviceCanvasHandle
}

function CaptureWindow([IntPtr]$windowHandle) {
    $rect = New-Object DeviceFailureNative+RECT
    [void][DeviceFailureNative]::GetWindowRect($windowHandle, [ref]$rect)
    $bitmap = [System.Drawing.Bitmap]::new(
        $rect.Right - $rect.Left,
        $rect.Bottom - $rect.Top)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $deviceContext = $graphics.GetHdc()
    try {
        [void][DeviceFailureNative]::PrintWindow(
            $windowHandle,
            $deviceContext,
            2)
    }
    finally {
        $graphics.ReleaseHdc($deviceContext)
        $graphics.Dispose()
    }
    return $bitmap
}

$proc = $null
try {
    $startArguments = @(
        '--view', 'monitor',
        '--test-device-failure',
        $FailureMode)
    if ($FailureCount -ge 0) {
        $startArguments += @(
            '--test-device-failure-count',
            $FailureCount.ToString(
                [System.Globalization.CultureInfo]::InvariantCulture))
    }

    $proc = Start-Process -FilePath $ExePath `
        -ArgumentList $startArguments `
        -PassThru
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 150
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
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
    if ($null -eq $root) { throw '主窗口辅助功能树未就绪' }
    $runButton = FindButton $root '开始仿真'
    if ($null -eq $runButton) { throw '未找到开始仿真按钮' }
    $runButton.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 700

    $canvas = FindCanvas $proc.MainWindowHandle
    if ($canvas -eq [IntPtr]::Zero) { throw '未找到画布' }
    $before = GetUiText $root
    $cellMatch = [regex]::Match(
        $before,
        '机器人 R01\s*·.*?格\((\d+),\s*(\d+)\)')
    $beforeCell = if ($cellMatch.Success) {
        "$($cellMatch.Groups[1].Value),$($cellMatch.Groups[2].Value)"
    }
    else {
        ''
    }

    [void][DeviceFailureNative]::PostMessage(
        $canvas,
        [DeviceFailureNative]::WM_KEYDOWN,
        [IntPtr][DeviceFailureNative]::VK_W,
        [IntPtr]::Zero)
    Start-Sleep -Milliseconds 150
    [void][DeviceFailureNative]::PostMessage(
        $canvas,
        [DeviceFailureNative]::WM_KEYUP,
        [IntPtr][DeviceFailureNative]::VK_W,
        [IntPtr]::Zero)

    $after = ''
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 150
        $after = GetUiText $root
        if (([regex]::Matches(
                    $after,
                    [regex]::Escape($expectedDeviceCode))).Count -ge 2) { break }
    }

    $afterCellMatch = [regex]::Match(
        $after,
        '机器人 R01\s*·.*?格\((\d+),\s*(\d+)\)')
    $afterCell = if ($afterCellMatch.Success) {
        "$($afterCellMatch.Groups[1].Value),$($afterCellMatch.Groups[2].Value)"
    }
    else {
        ''
    }
    $rejectionCount = ([regex]::Matches(
            $after,
            [regex]::Escape($expectedDeviceCode))).Count
    $results = [ordered]@{
        '仿真已开始运行' = $after -match '仿真\s+[0-9.]+\s*s\s*·\s*1×\s*·\s*运行中'
        "状态行显示 $expectedDeviceCode" =
            $after -match (
                '机器人 R01\s*·[^|]*指令被拒绝 ' +
                [regex]::Escape($expectedDeviceCode))
        '拒绝后机器人仍为空闲' =
            $after -match '机器人 R01\s*·\s*空闲'
        '拒绝后机器人未移动' =
            -not [string]::IsNullOrWhiteSpace($beforeCell) -and
            $beforeCell -eq $afterCell
        '窗口进程保持响应' = $proc.Responding -and -not $proc.HasExited
    }

    Write-Host "[device-failure] mode=$FailureMode before cell=$beforeCell after cell=$afterCell codeCount=$rejectionCount"
    Write-Host "[device-failure] status: $after"
    if (-not [string]::IsNullOrWhiteSpace($OutDir)) {
        if (-not (Test-Path $OutDir)) {
            New-Item -ItemType Directory -Path $OutDir | Out-Null
        }
        $screenshot = CaptureWindow $proc.MainWindowHandle
        $screenshot.Save(
            (Join-Path $OutDir 'device_failure_ui.png'),
            [System.Drawing.Imaging.ImageFormat]::Png)
        $screenshot.Dispose()
    }
    Write-Host '=== 设备失败桌面可观测验收结果 ==='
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
}

exit 0
