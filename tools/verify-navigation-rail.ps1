param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# NavigationRail 的跨页面窗口判据：
# - 五个页面项均作为独立 TabItem 暴露；
# - 点击每个 TabItem 后显示对应页面内容。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class NavigationNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue |
    Stop-Process -Force
$proc = Start-Process `
    -FilePath $ExePath `
    -ArgumentList @('--view', 'monitor') `
    -PassThru `
    -WindowStyle Normal

function GetRoot {
    return [System.Windows.Automation.AutomationElement]::FromHandle(
        $proc.MainWindowHandle)
}

function FindTabItem([string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::TabItem),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return (GetRoot).FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
}

function ClickElement(
    [System.Windows.Automation.AutomationElement]$element) {
    $bounds = $element.Current.BoundingRectangle
    $lParam = [NavigationNative]::MakeLParam(
        [int]($bounds.Width / 2),
        [int]($bounds.Height / 2))
    [void][NavigationNative]::PostMessage(
        [IntPtr]$element.Current.NativeWindowHandle,
        [NavigationNative]::WM_LBUTTONDOWN,
        [IntPtr]1,
        $lParam)
    [void][NavigationNative]::PostMessage(
        [IntPtr]$element.Current.NativeWindowHandle,
        [NavigationNative]::WM_LBUTTONUP,
        [IntPtr]::Zero,
        $lParam)
    Start-Sleep -Milliseconds 350
}

function GetText {
    $parts = @()
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    foreach ($item in (GetRoot).FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)) {
        if ($item.Current.Name) {
            $parts += $item.Current.Name
        }
    }
    return ($parts -join ' | ')
}

function WaitForText([string]$pattern, [int]$timeoutMs = 5000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetText) -match $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

$results = [ordered]@{}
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
    Start-Sleep -Milliseconds 700

    $tabs = @{}
    foreach ($name in @('监控', '任务', '统计', 'WES', '设置')) {
        $tabs[$name] = FindTabItem $name
    }
    $results['五个页面项均暴露为TabItem'] = (
        @($tabs.Values | Where-Object { $null -ne $_ }).Count -eq 5)

    $expectations = [ordered]@{
        '监控' = '空格\+左键设目的地'
        '任务' = '派发模拟任务'
        '统计' = '分时产能'
        'WES' = 'WES.*本机.*协议'
        '设置' = '场地切换'
    }
    foreach ($name in $expectations.Keys) {
        $tab = $tabs[$name]
        if ($null -eq $tab) {
            $results["点击${name}显示对应页面"] = $false
            continue
        }

        ClickElement $tab
        $results["点击${name}显示对应页面"] =
            WaitForText $expectations[$name] 3000
    }

    $proc.Refresh()
    $results['全程进程存活'] = -not $proc.HasExited
}
finally {
    if (-not $proc.HasExited) {
        Stop-Process -Id $proc.Id -Force
    }
}

Write-Host '=== NavigationRail 页面项验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }
    Write-Host ("  {0,-34} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
