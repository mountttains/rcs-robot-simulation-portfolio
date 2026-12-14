param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [string]$OutDir = 'docs/07-assets/manual-interaction'
)

$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ManualNative {
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr param);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int count);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint BM_CLICK = 0x00F5;
    public struct RECT { public int Left, Top, Right, Bottom; }
    public static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));
}
"@

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', 'monitor') -PassThru
try {
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { throw '主窗口未出现' }
    Start-Sleep -Milliseconds 1500

    $h = $proc.MainWindowHandle
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($h)

    function FindButton([string]$name) {
        $condition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                $name))
        return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    }

    function InvokeButton([string]$name) {
        $button = FindButton $name
        if ($null -eq $button -or -not $button.Current.IsEnabled) { return $false }
        $invoke = $button.GetCurrentPattern(
            [System.Windows.Automation.InvokePattern]::Pattern)
        $invoke.Invoke()
        Start-Sleep -Milliseconds 350
        return $true
    }

    function GetStatusText {
        $texts = $root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text))
        return (($texts | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | ')
    }

    function GetHeading {
        $match = [regex]::Match((GetStatusText), '朝向\s+(-?[0-9.]+)°')
        if (-not $match.Success) { return $null }
        return [double]$match.Groups[1].Value
    }

    function GetRobotCell {
        $match = [regex]::Match((GetStatusText), '格\((\d+),\s*(\d+)\)')
        if (-not $match.Success) { return $null }
        return @{
            Row = [int]$match.Groups[1].Value
            Column = [int]$match.Groups[2].Value
        }
    }

    function WaitForStatus([string]$pattern, [int]$timeoutMs = 4000) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
            if ((GetStatusText) -match $pattern) { return $true }
            Start-Sleep -Milliseconds 50
        }
        return $false
    }

    function WaitForStatusToClear([string]$pattern, [int]$timeoutMs = 5000) {
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
            if ((GetStatusText) -notmatch $pattern) { return $true }
            Start-Sleep -Milliseconds 50
        }
        return $false
    }

    $script:canvasHandle = [IntPtr]::Zero
    $script:largestArea = 0
    $script:canvasLeft = 0
    $script:canvasTop = 0
    $callback = [ManualNative+EnumProc]{
        param($child, $param)
        $class = New-Object System.Text.StringBuilder 128
        [void][ManualNative]::GetClassName($child, $class, 128)
        if ($class.ToString() -notmatch 'statusbar') {
            $rect = New-Object ManualNative+RECT
            if ([ManualNative]::GetWindowRect($child, [ref]$rect)) {
                $area = ($rect.Right - $rect.Left) * ($rect.Bottom - $rect.Top)
                if ($area -gt $script:largestArea) {
                    $script:largestArea = $area
                    $script:canvasHandle = $child
                    $script:canvasLeft = $rect.Left
                    $script:canvasTop = $rect.Top
                }
            }
        }
        return $true
    }
    [void][ManualNative]::EnumChildWindows($h, $callback, [IntPtr]::Zero)
    if ($script:canvasHandle -eq [IntPtr]::Zero) { throw '未找到地图画布' }

    $results = [ordered]@{}
    if (-not (InvokeButton '开始仿真')) { throw '无法开始仿真' }
    $results['开始仿真进入运行态'] = WaitForStatus '运行中'

    $headingBefore = GetHeading
    [void][ManualNative]::PostMessage($script:canvasHandle, [ManualNative]::WM_KEYDOWN, [IntPtr]0x44, [IntPtr]0)
    Start-Sleep -Milliseconds 520
    [void][ManualNative]::PostMessage($script:canvasHandle, [ManualNative]::WM_KEYUP, [IntPtr]0x44, [IntPtr]0)
    Start-Sleep -Milliseconds 350
    $headingAfter = GetHeading
    $headingDelta = if ($null -ne $headingBefore -and $null -ne $headingAfter) {
        $d = [Math]::Abs($headingAfter - $headingBefore)
        if ($d -gt 180) { 360 - $d } else { $d }
    } else { -1 }
    $results['按住D连续转向约45度'] = $headingDelta -ge 35 -and $headingDelta -le 55

    $freeModeSwitched = (InvokeButton '操控：格网朝向') -and
        ($null -ne (FindButton '操控：自由朝向'))
    $results['切换为自由朝向模式'] = $freeModeSwitched

    $freeHeadingBefore = GetHeading
    [void][ManualNative]::PostMessage($script:canvasHandle, [ManualNative]::WM_KEYDOWN, [IntPtr]0x44, [IntPtr]0)
    Start-Sleep -Milliseconds 260
    [void][ManualNative]::PostMessage($script:canvasHandle, [ManualNative]::WM_KEYUP, [IntPtr]0x44, [IntPtr]0)
    Start-Sleep -Milliseconds 350
    $freeHeadingAfter = GetHeading
    $freeHeadingDelta = if ($null -ne $freeHeadingBefore -and $null -ne $freeHeadingAfter) {
        $d = [Math]::Abs($freeHeadingAfter - $freeHeadingBefore)
        if ($d -gt 180) { 360 - $d } else { $d }
    } else { -1 }
    $freeSnapError = if ($null -ne $freeHeadingAfter) {
        $nearestGrid = [Math]::Round($freeHeadingAfter / 15) * 15
        [Math]::Abs($freeHeadingAfter - $nearestGrid)
    } else { 0 }
    Write-Host "[rotation] gridDelta=$headingDelta freeBefore=$freeHeadingBefore freeAfter=$freeHeadingAfter freeDelta=$freeHeadingDelta snapError=$freeSnapError"
    $results['自由朝向保留非15度整角'] =
        $freeHeadingDelta -ge 18 -and $freeHeadingDelta -le 30 -and
        $freeSnapError -ge 2

    $proc.Refresh()
    $results['交互后进程仍存活'] = -not $proc.HasExited
}
finally {
    Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
}

Write-Host '=== 连续转向窗口验收结果 ==='
$allOk = $true
if ($results.Count -lt 5) {
    Write-Host "FAIL: 判据数量不完整，实际 $($results.Count) / 期望 5"
    $allOk = $false
}
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-30} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
