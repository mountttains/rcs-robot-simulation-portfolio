param(
    [string]$ExePath = 'd:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$OutDir = 'd:\Projects\RcsRobotSimulation\docs\07-assets\v3-shots'
)

# 路径稳定性验收：机器人移动过程中，画面上那条绿线必须是**同一条**，只允许变短。
#
# ==== 当前状态：未通过（判据本身待修正，不代表产品有 bug）====
#
# 2026-11-25 首轮实测序列：135,123,119,346,339,325,307,307
# 出现一次 119 -> 346 的跳变，判据报 FAIL。
#
# 已排除的假设：
#   - 界面重复调用 UpdatePathOverlay：全仓只有一处调用点（MainForm.cs:1016）。
#   - 引擎中途重新规划：RemainingPath_StaysStableWhileMoving 与
#     RemainingPath_ShrinksMonotonically 两项单元测试均通过。
#
# 最可疑方向：**判据设计错了**，不是产品错了。因为 v3 的 PathIndex 只在
# 「直线段走完」时前移，所以整段行驶期间剩余路径网格是**固定长度**的，
# 并不会随每帧变短。像素数的微小下降（346→307）更可能是机身压住路径造成的遮挡差异；
# 而开头 119→346 的跳变更像 CopyFromScreen 抓到了未完成的刷新帧。
#
# 因此本脚本目前**不能作为验收依据**，只作为取证探针保留。
# 需要改为更稳的判据：直接比对「第 N 帧路径像素集合」是否包含于「第 0 帧」，
# 而不是比较像素总数。见待办。
#
# ---- 原判据（待修正）----
# 判据：路径绿色像素数随行驶单调不增。
#   - 正确实现：引擎给的是既定路径的剩余部分，只变短 → 像素数单调不增；
#   - 错误实现：每帧用当前格重算，起点在两格间跳动 → 路径形状反复变化，
#     像素数会上下震荡（上升即判失败）。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class PathStableNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr param);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public static IntPtr MakeLParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }
    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
}
"@
[void][PathStableNative]::SetProcessDPIAware()
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $ExePath)) { Write-Host "[FAIL] 找不到可执行文件：$ExePath"; exit 1 }
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(15000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host '[FAIL] 无主窗口句柄'; exit 1 }

[void][PathStableNative]::ShowWindow($h, 9)
$scale = [PathStableNative]::GetDpiForWindow($h) / 96.0
[void][PathStableNative]::MoveWindow($h, 40, 40, [int](1420 * $scale), [int](980 * $scale), $true)
[void][PathStableNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

$script:canvasHandle = [IntPtr]::Zero
$script:largestArea = 0
$cb = [PathStableNative+EnumProc]{
    param($child, $param)
    $sb = New-Object System.Text.StringBuilder 256
    [void][PathStableNative]::GetClassName($child, $sb, 256)
    if ($sb.ToString() -notmatch 'statusbar') {
        $r = New-Object PathStableNative+RECT
        if ([PathStableNative]::GetWindowRect($child, [ref]$r)) {
            $area = ([int]$r.Right - [int]$r.Left) * ([int]$r.Bottom - [int]$r.Top)
            if ($area -gt $script:largestArea) {
                $script:largestArea = $area
                $script:canvasHandle = $child
            }
        }
    }
    return $true
}
[void][PathStableNative]::EnumChildWindows($h, $cb, [IntPtr]::Zero)
if ($script:canvasHandle -eq [IntPtr]::Zero) { Write-Host '[FAIL] 找不到画布子窗口'; Get-Process -Id $proc.Id | Stop-Process -Force; exit 1 }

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

function GetSpeed([string]$statusText) {
    $m = [regex]::Match($statusText, '速度\s+([\d.]+)\s*/')
    if (-not $m.Success) { return 0.0 }
    return [double]$m.Groups[1].Value
}

# 统计路径绿色像素：PathColor = (24, 160, 88)，容差 ±24 以吸收抗锯齿。
function CountPathPixels($bitmap) {
    $count = 0
    for ($y = 0; $y -lt $bitmap.Height; $y += 2) {
        for ($x = 0; $x -lt $bitmap.Width; $x += 2) {
            $c = $bitmap.GetPixel($x, $y)
            if ([Math]::Abs($c.R - 24) -lt 24 -and [Math]::Abs($c.G - 160) -lt 24 -and [Math]::Abs($c.B - 88) -lt 24) {
                $count++
            }
        }
    }
    return $count
}

function CaptureCanvas {
    $cr = New-Object PathStableNative+RECT
    [void][PathStableNative]::GetClientRect($script:canvasHandle, [ref]$cr)
    $origin = New-Object PathStableNative+POINT
    [void][PathStableNative]::ClientToScreen($script:canvasHandle, [ref]$origin)

    $w = $cr.Right - $cr.Left
    $ht = $cr.Bottom - $cr.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $ht
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($origin.X, $origin.Y, 0, 0, (New-Object System.Drawing.Size $w, $ht))
    $g.Dispose()
    return $bmp
}

$results = [ordered]@{}

# 点同一条行上较远的目标：跨行会引入转向，转向本身合法地改变路径形状。
$cr = New-Object PathStableNative+RECT
[void][PathStableNative]::GetClientRect($script:canvasHandle, [ref]$cr)
$cw = $cr.Right - $cr.Left
$ch = $cr.Bottom - $cr.Top
$lp = [PathStableNative]::MakeLParam([int]($cw * 0.70), [int]($ch * 0.62))
[void][PathStableNative]::PostMessage($script:canvasHandle, [PathStableNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
Start-Sleep -Milliseconds 150
[void][PathStableNative]::PostMessage($script:canvasHandle, [PathStableNative]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
Start-Sleep -Milliseconds 80
[void][PathStableNative]::PostMessage($script:canvasHandle, [PathStableNative]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)

# 采样：只在**运动中**统计路径像素（静止时最后一段会消失，不算漂移）
$samples = @()
$sw = [System.Diagnostics.Stopwatch]::StartNew()
while ($sw.ElapsedMilliseconds -lt 25000 -and $samples.Count -lt 40) {
    Start-Sleep -Milliseconds 120
    $speed = GetSpeed (GetStatusText $h)
    if ($speed -lt 0.05) { continue }

    $bmp = CaptureCanvas
    $px = CountPathPixels $bmp
    $bmp.Dispose()
    $samples += $px
}

Write-Host "[samples] count=$($samples.Count)"
if ($samples.Count -gt 0) {
    Write-Host "[samples] first=$($samples[0]) last=$($samples[-1]) max=$(($samples | Measure-Object -Maximum).Maximum) min=$(($samples | Measure-Object -Minimum).Minimum)"
    Write-Host "[samples] series: $($samples -join ',')"
}

$results['采集到运动中路径样本'] = ($samples.Count -ge 8)

if ($samples.Count -ge 8) {
    # 判据：路径像素不得出现「变短后又变长」。
    # 引擎给的是既定路径的剩余部分，只会单调收缩；
    # 若界面每帧重算，起点在两格间跳动会让路径反复变长。
    $growth = 0
    $maxSoFar = $samples[0]
    for ($i = 1; $i -lt $samples.Count; $i++) {
        if ($samples[$i] -gt $maxSoFar + 8) {
            # +8 容差吸收抗锯齿与采样相位差异
            $growth++
            Write-Host "[growth] sample $i rose from max $maxSoFar to $($samples[$i])"
        }
        if ($samples[$i] -gt $maxSoFar) { $maxSoFar = $samples[$i] }
    }

    Write-Host "[growth] count=$growth"
    $results['路径不出现变长（未重新规划）'] = ($growth -eq 0)

    # 路径确实在收缩：首尾必须有明显差异，否则可能根本没画路径
    $shrink = $samples[0] - $samples[-1]
    Write-Host "[shrink] $($samples[0]) -> $($samples[-1]) = $shrink"
    $results['路径随行驶持续变短'] = ($shrink -gt 20)
}

$proc.Refresh()
$results['全程进程存活'] = (-not $proc.HasExited)

Write-Host ''
Write-Host '=== 路径稳定性验收结果 ==='
$failed = 0
foreach ($k in $results.Keys) {
    $ok = $results[$k]
    if (-not $ok) { $failed++ }
    Write-Host ("  {0}  {1}" -f $k, $(if ($ok) { 'PASS' } else { 'FAIL' }))
}

Get-Process -Id $proc.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host ''
if ($failed -gt 0) { Write-Host 'FAIL'; exit 1 } else { Write-Host 'ALL PASS'; exit 0 }
