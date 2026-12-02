param(
    [string]$ExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$Cell = '1,8'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class DirectEntryNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr param);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
$process = Start-Process `
    -FilePath $ExePath `
    -ArgumentList @('--view', 'monitor', '--test-manual-direct-cell', $Cell) `
    -PassThru `
    -WindowStyle Normal

function GetText([System.Windows.Automation.AutomationElement]$root) {
    $texts = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text))
    return (($texts | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | ')
}

try {
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 200
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw '主窗口未出现' }
    Start-Sleep -Milliseconds 1200
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)

    $directStarted = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        Start-Sleep -Milliseconds 50
        if ((GetText $root) -match '人工直连') {
            $directStarted = $true
            break
        }
    }

    $script:canvas = [IntPtr]::Zero
    $script:largest = 0
    $callback = [DirectEntryNative+EnumProc]{
        param($child, $param)
        $class = New-Object System.Text.StringBuilder 128
        [void][DirectEntryNative]::GetClassName($child, $class, 128)
        if ($class.ToString() -notmatch 'statusbar') {
            $rect = New-Object DirectEntryNative+RECT
            if ([DirectEntryNative]::GetWindowRect($child, [ref]$rect)) {
                $area = ($rect.Right - $rect.Left) * ($rect.Bottom - $rect.Top)
                if ($area -gt $script:largest) {
                    $script:largest = $area
                    $script:canvas = $child
                }
            }
        }
        return $true
    }
    [void][DirectEntryNative]::EnumChildWindows($process.MainWindowHandle, $callback, [IntPtr]::Zero)
    if ($script:canvas -ne [IntPtr]::Zero) {
        [void][DirectEntryNative]::PostMessage($script:canvas, [DirectEntryNative]::WM_KEYDOWN, [IntPtr]0x1B, [IntPtr]0)
        [void][DirectEntryNative]::PostMessage($script:canvas, [DirectEntryNative]::WM_KEYUP, [IntPtr]0x1B, [IntPtr]0)
    }

    $directCancelled = $false
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 50
        $text = GetText $root
        if ($text -match '运行中' -and $text -notmatch '人工直连') {
            $directCancelled = $true
            break
        }
    }

    $process.Refresh()
    $results = [ordered]@{
        '应用内直连入口进入 ManualDirect' = $directStarted
        'Esc 后退出 ManualDirect' = $directCancelled
        '窗口进程存活' = -not $process.HasExited
    }
}
finally {
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
    }
}

Write-Host '=== 人工直连应用内入口验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) { $allPassed = $false }
    Write-Host ("  {0,-34} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) { exit 1 }
Write-Host 'ALL PASS'
