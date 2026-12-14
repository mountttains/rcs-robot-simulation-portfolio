param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$SourceMapPath
)

$ErrorActionPreference = 'Stop'

# MAP 文件 UI 的最小端到端判据：
# 打开真实 JSON → 场景切换 → 另存当前地图 → 读回文件检查 v2 与场景名称。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class MapFileUiNative {
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string className, string windowName);
    [DllImport("user32.dll")]
    public static extern IntPtr GetDlgItem(IntPtr hDlg, int nIDDlgItem);
    [DllImport("user32.dll")]
    public static extern IntPtr GetLastActivePopup(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);
    public const uint BM_CLICK = 0x00F5;
}
"@

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }
if (-not (Test-Path $SourceMapPath)) { throw "未找到源地图：$SourceMapPath" }

$target = Join-Path ([System.IO.Path]::GetTempPath()) ("rcs-map-ui-{0}.json" -f ([guid]::NewGuid().ToString('N')))
$badTarget = Join-Path ([System.IO.Path]::GetTempPath()) ("rcs-map-ui-bad-{0}.json" -f ([guid]::NewGuid().ToString('N')))
if (Test-Path $target) { Remove-Item -LiteralPath $target -Force }
if (Test-Path $badTarget) { Remove-Item -LiteralPath $badTarget -Force }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', 'settings') -PassThru
try {
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }

    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { throw '主窗口未出现' }
    Start-Sleep -Milliseconds 1500
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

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
        [void][MapFileUiNative]::PostMessage(
            [IntPtr]$button.Current.NativeWindowHandle,
            [MapFileUiNative]::BM_CLICK,
            [IntPtr]::Zero,
            [IntPtr]::Zero)
        return $true
    }

    function HasText([string]$name) {
        $condition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                $name))
        return $null -ne $root.FindFirst(
            [System.Windows.Automation.TreeScope]::Descendants,
            $condition)
    }

    function SetPath([string]$path) {
        $condition = [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Edit),
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                '地图文件路径'))
        $edit = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $edit) { return $false }
        $value = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $value.SetValue($path)
        return $true
    }

    $results = [ordered]@{}
    $results['设置页显示打开地图按钮'] = $null -ne (FindButton '打开地图文件')
    $results['设置页显示保存地图按钮'] = $null -ne (FindButton '保存当前地图文件')

    $openInvoked = InvokeButton '打开地图文件'
    Start-Sleep -Milliseconds 800
    $openPathSet = SetPath $SourceMapPath
    $openConfirmed = InvokeButton '确定地图文件路径'

    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
        if ($root.Current.Name -match '分拣示例场地') { break }
    }

    $results['打开地图后切换到文件场景'] = (
        $openInvoked -and
        $openPathSet -and
        $openConfirmed -and
        ($root.Current.Name -match '分拣示例场地'))

    [System.IO.File]::WriteAllText($badTarget, '{ not valid json')
    $badOpenInvoked = InvokeButton '打开地图文件'
    Start-Sleep -Milliseconds 700
    $badPathSet = SetPath $badTarget
    $badConfirmed = InvokeButton '确定地图文件路径'
    Start-Sleep -Milliseconds 1200
    $popup = [MapFileUiNative]::GetLastActivePopup($proc.MainWindowHandle)
    $popupTitle = New-Object System.Text.StringBuilder 256
    [void][MapFileUiNative]::GetWindowText($popup, $popupTitle, $popupTitle.Capacity)
    $warningTitle = $popupTitle.ToString()
    $warning = if ($warningTitle -eq '地图文件未加载') { $popup } else { [IntPtr]::Zero }
    Write-Host "[map-ui] badPathSet=$badPathSet badConfirmed=$badConfirmed popup='$warningTitle'"
    if ($warning -ne [IntPtr]::Zero) {
        $ok = [MapFileUiNative]::GetDlgItem($warning, 1)
        [void][MapFileUiNative]::PostMessage(
            $ok,
            [MapFileUiNative]::BM_CLICK,
            [IntPtr]::Zero,
            [IntPtr]::Zero)
        Start-Sleep -Milliseconds 400
    }

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
    $results['坏地图被拒绝且保留当前场景'] = (
        $badOpenInvoked -and
        $badPathSet -and
        $badConfirmed -and
        $warningTitle -eq '地图文件未加载' -and
        $root.Current.Name -match '分拣示例场地')

    $saveInvoked = InvokeButton '保存当前地图文件'
    Start-Sleep -Milliseconds 800
    $savePathSet = SetPath $target
    $saveConfirmed = InvokeButton '确定地图文件路径'

    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        if (Test-Path $target) { break }
    }

    $saved = Test-Path $target
    $results['保存地图写出文件'] = (
        $saveInvoked -and
        $savePathSet -and
        $saveConfirmed -and
        $saved)

    $roundTripOk = $false
    if ($saved) {
        try {
            $json = Get-Content -LiteralPath $target -Raw | ConvertFrom-Json
            $roundTripOk = (
                $json.schemaVersion -eq 2 -and
                $json.name -eq '分拣示例场地' -and
                $json.stations.Count -eq 12 -and
                $json.zones.Count -eq 2)
        } catch {
            $roundTripOk = $false
        }
    }
    $results['保存文件可读且保留名称/站点/区域'] = $roundTripOk

    $proc.Refresh()
    $results['文件操作后进程仍存活'] = -not $proc.HasExited
}
finally {
    Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
    if (Test-Path $target) { Remove-Item -LiteralPath $target -Force }
    if (Test-Path $badTarget) { Remove-Item -LiteralPath $badTarget -Force }
}

Write-Host '=== MAP 文件 UI 闭环验收结果 ==='
$allOk = $true
if ($results.Count -lt 7) {
    Write-Host "FAIL: 判据数量不完整，实际 $($results.Count) / 期望 7"
    $allOk = $false
}
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-38} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}

if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
