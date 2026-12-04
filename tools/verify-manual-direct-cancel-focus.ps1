param(
    [string]$ExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ManualDirectNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr param);
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint BM_CLICK = 0x00F5;
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
$process = Start-Process `
    -FilePath $ExePath `
    -ArgumentList @('--view', 'monitor') `
    -PassThru `
    -WindowStyle Normal

function GetAllText([System.Windows.Automation.AutomationElement]$root) {
    $texts = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text))
    return (($texts | ForEach-Object { $_.Current.Name } | Where-Object { $_ }) -join ' | ')
}

function FindButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name) {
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

function InvokeButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name) {
    $button = FindButton $root $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        return $false
    }
    [void][ManualDirectNative]::PostMessage(
        [IntPtr]$button.Current.NativeWindowHandle,
        [ManualDirectNative]::BM_CLICK,
        [IntPtr]::Zero,
        [IntPtr]::Zero)
    return $true
}

function WaitForText(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$pattern,
    [int]$timeoutMs = 4000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetAllText $root) -match $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 50
    }
    return $false
}

function WaitForTextToClear(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$pattern,
    [int]$timeoutMs = 4000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetAllText $root) -notmatch $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 50
    }
    return $false
}

function GetSpeed([System.Windows.Automation.AutomationElement]$root) {
    $text = GetAllText $root
    $match = [regex]::Match($text, '速度\s+([0-9.]+)\s*m/s')
    if ($match.Success) {
        return [double]$match.Groups[1].Value
    }
    return -1.0
}

function WaitForSpeedBelow(
    [System.Windows.Automation.AutomationElement]$root,
    [double]$maximum,
    [int]$timeoutMs = 4000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetSpeed $root) -lt $maximum) {
            return $true
        }
        Start-Sleep -Milliseconds 50
    }
    return $false
}

function ClickCanvasCell(
    [IntPtr]$canvas,
    [int]$row,
    [int]$column,
    [bool]$rightButton) {
    $rect = New-Object ManualDirectNative+RECT
    [void][ManualDirectNative]::GetClientRect($canvas, [ref]$rect)
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    $contentMeters = 30 * 0.55
    $padding = 24
    $scale = [Math]::Min(
        ($width - 2 * $padding) / $contentMeters,
        ($height - 2 * $padding) / $contentMeters)
    $offsetX = ($width - $contentMeters * $scale) / 2
    $offsetY = ($height - $contentMeters * $scale) / 2
    $x = [int]($offsetX + ($column + 0.5) * 0.55 * $scale)
    $y = [int]($offsetY + ($row + 0.5) * 0.55 * $scale)
    $lp = [ManualDirectNative]::MakeLParam($x, $y)
    if ($rightButton) {
        [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_RBUTTONDOWN, [IntPtr]2, $lp)
        [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_RBUTTONUP, [IntPtr]::Zero, $lp)
        return
    }

    [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_KEYDOWN, [IntPtr]0x20, [IntPtr]0)
    Start-Sleep -Milliseconds 80
    [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
    [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
    [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)
    [void][ManualDirectNative]::PostMessage($canvas, [ManualDirectNative]::WM_KEYUP, [IntPtr]0x20, [IntPtr]0)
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
    if (-not (InvokeButton $root '开始仿真')) { throw '无法开始仿真' }
    if (-not (WaitForText $root '运行中')) { throw '未进入运行状态' }

    if (-not (InvokeButton $root '目的地：路径导航')) { throw '无法切换目的地模式' }
    $modeSwitched = $false
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        Start-Sleep -Milliseconds 100
        if ($null -ne (FindButton $root '目的地：人工直连')) {
            $modeSwitched = $true
            break
        }
    }
    if (-not $modeSwitched) { throw '人工直连模式未生效' }

    $script:canvas = [IntPtr]::Zero
    $script:largest = 0
    $callback = [ManualDirectNative+EnumProc]{
        param($child, $param)
        $class = New-Object System.Text.StringBuilder 128
        [void][ManualDirectNative]::GetClassName($child, $class, 128)
        if ($class.ToString() -notmatch 'statusbar') {
            $rect = New-Object ManualDirectNative+RECT
            if ([ManualDirectNative]::GetWindowRect($child, [ref]$rect)) {
                $area = ($rect.Right - $rect.Left) * ($rect.Bottom - $rect.Top)
                if ($area -gt $script:largest) {
                    $script:largest = $area
                    $script:canvas = $child
                }
            }
        }
        return $true
    }
    [void][ManualDirectNative]::EnumChildWindows($process.MainWindowHandle, $callback, [IntPtr]::Zero)
    if ($script:canvas -eq [IntPtr]::Zero) { throw '未找到地图画布' }

    # Core 固定判据证明默认场景中 (0,0) 对 R01 存在可达直线。
    ClickCanvasCell $script:canvas 0 0 $false
    Start-Sleep -Milliseconds 200
    $directStarted = WaitForText $root '人工直连' 5000
    if (-not $directStarted) {
        Write-Host "[diagnostic] $(GetAllText $root)"
    }

    [void][ManualDirectNative]::PostMessage($script:canvas, [ManualDirectNative]::WM_KEYDOWN, [IntPtr]0x1B, [IntPtr]0)
    [void][ManualDirectNative]::PostMessage($script:canvas, [ManualDirectNative]::WM_KEYUP, [IntPtr]0x1B, [IntPtr]0)
    $escapeCancelled = $directStarted -and
        (WaitForTextToClear $root '人工直连' 3000)
    [void](WaitForSpeedBelow $root 0.05 3000)

    ClickCanvasCell $script:canvas 0 0 $false
    $secondDirectStarted = WaitForText $root '人工直连' 3000
    if (-not $secondDirectStarted) {
        Write-Host "[diagnostic] second direct did not start: $(GetAllText $root)"
    }
    ClickCanvasCell $script:canvas 0 0 $true
    $rightCancelled = $secondDirectStarted -and
        (WaitForTextToClear $root '人工直连' 3000)
    [void](WaitForSpeedBelow $root 0.05 3000)

    [void][ManualDirectNative]::PostMessage($script:canvas, [ManualDirectNative]::WM_KEYDOWN, [IntPtr]0x57, [IntPtr]0)
    Start-Sleep -Milliseconds 500
    $speedBeforeFocusLoss = GetSpeed $root
    $otherControl = FindButton $root '暂停仿真'
    if ($null -ne $otherControl) {
        $otherControl.SetFocus()
    }
    Start-Sleep -Milliseconds 1800
    $speedAfterFocusLoss = GetSpeed $root
    $focusReleased = $speedBeforeFocusLoss -gt 0.1 -and $speedAfterFocusLoss -lt 0.05

    $process.Refresh()
    $results = [ordered]@{
        '切换为人工直连模式' = $directStarted
        'Esc 形成取消命令' = $escapeCancelled
        '右键形成取消命令' = $rightCancelled
        '失焦后前进停止' = $focusReleased
        '窗口进程存活' = -not $process.HasExited
    }
}
finally {
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
    }
}

Write-Host '=== 人工直连、取消与失焦窗口验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) { $allPassed = $false }
    Write-Host ("  {0,-28} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) { exit 1 }
Write-Host 'ALL PASS'
