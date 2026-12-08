param(
    [string]$ExePath,
    [int]$Steps = 40
)

# 缩放上下限验收：连续滚到极限后，缩放倍数必须停在 MinimumZoom / MaximumZoom 上，
# 再继续滚不得继续变化。判据取自状态栏显示的缩放倍数（产品真实输出）。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ZoomNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public struct POINT { public int X, Y; }
}
"@
[void][ZoomNative]::SetProcessDPIAware()
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 1200
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }

[void][ZoomNative]::ShowWindow($h, 9)
[void][ZoomNative]::MoveWindow($h, 60, 60, 1200, 800, $true)
[void][ZoomNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1200

$origin = New-Object ZoomNative+POINT
[void][ZoomNative]::ClientToScreen($h, [ref]$origin)
[void][ZoomNative]::SetCursorPos($origin.X + 500, $origin.Y + 350)
Start-Sleep -Milliseconds 300

function GetZoomText([IntPtr]$handle) {
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($t in $texts) {
        if ($t.Current.Name -match '缩放\s*([\d.]+)') { return [double]$Matches[1] }
    }
    return -1
}

$initial = GetZoomText $h
Write-Host "initial zoom = $initial"

# 向下滚（正 delta）放大到上限
for ($i = 0; $i -lt $Steps; $i++) {
    [ZoomNative]::mouse_event([ZoomNative]::MOUSEEVENTF_WHEEL, 0, 0, 120, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 35
}
Start-Sleep -Milliseconds 500
$maxZoom = GetZoomText $h
# 再滚 5 次，确认不再增大
for ($i = 0; $i -lt 5; $i++) {
    [ZoomNative]::mouse_event([ZoomNative]::MOUSEEVENTF_WHEEL, 0, 0, 120, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 35
}
Start-Sleep -Milliseconds 400
$maxZoomAfter = GetZoomText $h

# 向上滚（负 delta）缩小到下限
for ($i = 0; $i -lt ($Steps * 2); $i++) {
    [ZoomNative]::mouse_event([ZoomNative]::MOUSEEVENTF_WHEEL, 0, 0, -120, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 30
}
Start-Sleep -Milliseconds 500
$minZoom = GetZoomText $h
for ($i = 0; $i -lt 5; $i++) {
    [ZoomNative]::mouse_event([ZoomNative]::MOUSEEVENTF_WHEEL, 0, 0, -120, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 35
}
Start-Sleep -Milliseconds 400
$minZoomAfter = GetZoomText $h

Write-Host "max zoom = $maxZoom (after extra scroll: $maxZoomAfter)"
Write-Host "min zoom = $minZoom (after extra scroll: $minZoomAfter)"

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 400
if (-not $proc.HasExited) { $proc.Kill() }

# 产品常量：MinimumZoom=0.1 / MaximumZoom=20.0；状态栏保留两位小数。
$maxOk = ([Math]::Abs($maxZoom - 20.0) -le 0.02) -and ($maxZoom -eq $maxZoomAfter)
$minOk = ([Math]::Abs($minZoom - 0.1) -le 0.01) -and ($minZoom -eq $minZoomAfter)
$monotonicOk = ($maxZoom -gt $initial) -and ($minZoom -lt $initial)

Write-Host ''
Write-Host '=== 缩放上下限验收 ==='
Write-Host ("  放大到上限并钳制    {0}" -f $(if ($maxOk) { 'PASS' } else { 'FAIL' }))
Write-Host ("  缩小到下限并钳制    {0}" -f $(if ($minOk) { 'PASS' } else { 'FAIL' }))
Write-Host ("  上限>初始>下限      {0}" -f $(if ($monotonicOk) { 'PASS' } else { 'FAIL' }))

if ($maxOk -and $minOk -and $monotonicOk) { Write-Host 'ALL PASS'; exit 0 }
exit 1
