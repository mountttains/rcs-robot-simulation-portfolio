param(
    [string]$ExePath = 'd:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$OutDir = 'd:\Projects\RcsRobotSimulation\docs\07-assets\m3-shots'
)

# M3 验收演示一键化验证：点「验收演示」按钮，验证四步自动推进全部落地。
#
# 本脚本验证的是「演示入口本身」，不重复验证 M0/M1/M3 的能力细节
# （那些分别由 verify-m0*、verify-m1*、verify-m3-navigation 覆盖）。
# 判据只有三条：按钮存在且可点、演示把机器人开到另一个格、演示结束后按钮回到可再点状态。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ShowcaseNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
[void][ShowcaseNative]::SetProcessDPIAware()
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

if (-not (Test-Path $ExePath)) {
    Write-Host "[FAIL] 找不到可执行文件：$ExePath"
    exit 1
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(15000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host '[FAIL] 无主窗口句柄'; exit 1 }

[void][ShowcaseNative]::ShowWindow($h, 9)
$scale = [ShowcaseNative]::GetDpiForWindow($h) / 96.0
[void][ShowcaseNative]::MoveWindow($h, 40, 40, [int](1420 * $scale), [int](980 * $scale), $true)
[void][ShowcaseNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

function GetStatusText([IntPtr]$handle) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle) } catch { return '' }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    $parts = @()
    foreach ($t in $texts) { if ($t.Current.Name) { $parts += $t.Current.Name } }
    return ($parts -join ' | ')
}

function FindUiElement([IntPtr]$handle, $controlType, [string]$nameLike) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle) } catch { return $null }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($e in $all) {
        if ($e.Current.Name -like $nameLike) { return $e }
    }
    return $null
}

function InvokeByName([IntPtr]$handle, [string]$nameLike) {
    $e = FindUiElement $handle ([System.Windows.Automation.ControlType]::Button) $nameLike
    if ($null -eq $e) { return $false }
    try {
        $pattern = $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $pattern.Invoke()
        return $true
    } catch { return $false }
}

function GetRobotCell([string]$statusText) {
    $m = [regex]::Match($statusText, '格\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return "$($m.Groups[1].Value),$($m.Groups[2].Value)"
}

$results = [ordered]@{}

# ---------- 1. 演示按钮存在 ----------
$showcaseButton = FindUiElement $h ([System.Windows.Automation.ControlType]::Button) '验收演示'
Write-Host "[control] 验收演示按钮=$($null -ne $showcaseButton)"
$results['顶部存在「验收演示」入口'] = ($null -ne $showcaseButton)
if ($null -eq $showcaseButton) {
    Write-Host ''
    Write-Host '断言汇总：'
    foreach ($k in $results.Keys) { Write-Host ("  [{0}] {1}" -f ($(if ($results[$k]) { 'PASS' } else { 'FAIL' })), $k) }
    Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
    exit 1
}

# ---------- 2. 记录起点，按下演示 ----------
$statusBefore = GetStatusText $h
$cellBefore = GetRobotCell $statusBefore
Write-Host "[before] cell=$cellBefore"

$invoked = InvokeByName $h '验收演示'
Write-Host "[action] 触发验收演示=$invoked"
$results['验收演示可被触发'] = $invoked

# 演示包含一次跨图导航，按默认 1.5 m/s、0.55 m 单格估算约需十余秒；
# 再叠上 30×30 全图最远角点，给 60 秒观察窗。
$deadline = (Get-Date).AddSeconds(60)
$cellAfter = $null
$stateSeen = @()
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 700
    $status = GetStatusText $h
    $state = [regex]::Match($status, '机器人 R\d+ · (\S+)').Groups[1].Value
    if ($state) { $stateSeen += $state }
    $cellAfter = GetRobotCell $status
    if ($cellAfter -and $cellAfter -ne $cellBefore -and $state -eq '空闲') {
        # 已到达并回到空闲，再等一步键控收尾
        Start-Sleep -Milliseconds 2500
        $status = GetStatusText $h
        $cellAfter = GetRobotCell $status
        break
    }
}

Write-Host "[after] cell=$cellAfter states=$($stateSeen -join ',')"
$results['演示使机器人离开起点格'] = ($null -ne $cellAfter) -and ($cellAfter -ne $cellBefore)
$results['演示过程中出现过移动状态'] = ($stateSeen -contains '移动中')

# ---------- 3. 演示结束后按钮恢复为「验收演示」 ----------
Start-Sleep -Milliseconds 1500
$buttonAfter = FindUiElement $h ([System.Windows.Automation.ControlType]::Button) '验收演示'
$results['演示结束后按钮恢复可再点'] = ($null -ne $buttonAfter)

# ---------- 4. 演示期间程序未崩溃 ----------
$proc.Refresh()
$results['演示全程进程存活'] = (-not $proc.HasExited)

Write-Host ''
Write-Host '断言汇总：'
$failed = 0
foreach ($k in $results.Keys) {
    $ok = $results[$k]
    if (-not $ok) { $failed++ }
    Write-Host ("  [{0}] {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $k)
}

Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host ''
Write-Host "结果：$($results.Count - $failed)/$($results.Count) 通过"
if ($failed -gt 0) { exit 1 } else { exit 0 }
