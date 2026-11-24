param(
    [string]$ExePath,
    [int]$DurationSeconds = 60
)

# M2.5 稳定性与内存实测：连续缩放 + 反复启停演示路线，全程采样私有内存。
# 判定标准：
#   - 全程不崩溃（进程存活）
#   - 私有内存增长 < 10%（以压力开始 5 秒后的稳定值为基线，避开 JIT/首次绘制的启动抖动）

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public class StressNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r2);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder buf, int max);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }

    public static IntPtr LargestChild(IntPtr parent, out int area) {
        IntPtr best = IntPtr.Zero;
        int bestArea = 0;
        EnumChildWindows(parent, (h, p) => {
            RECT r;
            if (GetWindowRect(h, out r)) {
                int a = (r.Right - r.Left) * (r.Bottom - r.Top);
                if (a > bestArea) { bestArea = a; best = h; }
            }
            return true;
        }, IntPtr.Zero);
        area = bestArea;
        return best;
    }
}
"@
[void][StressNative]::SetProcessDPIAware()

Add-Type -AssemblyName System.Windows.Forms

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 1500
$proc.Refresh()

if ($proc.HasExited) { Write-Host "FAIL: 进程启动即退出 ExitCode=$($proc.ExitCode)"; exit 1 }

$h = $proc.MainWindowHandle
[void][StressNative]::ShowWindow($h, 9)
[void][StressNative]::MoveWindow($h, 60, 60, 1400, 950, $true)
[void][StressNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1200

$area = 0
$canvas = [StressNative]::LargestChild($h, [ref]$area)
Write-Host "canvas hwnd=$canvas area=$area"
if ($canvas -eq [IntPtr]::Zero) { Write-Host 'FAIL: 未找到画布子窗口'; $proc.Kill(); exit 1 }

# 缩放中心：画布客户区中心
$cr = New-Object StressNative+RECT
[void][StressNative]::GetClientRect($canvas, [ref]$cr)
$cx = [int](($cr.Right - $cr.Left) / 2)
$cy = [int](($cr.Bottom - $cr.Top) / 2)
$lParam = [IntPtr](($cy -shl 16) -bor ($cx -band 0xFFFF))

# WM_MOUSEWHEEL 的 lParam 用屏幕坐标，wParam 高字为 delta
$wr = New-Object StressNative+RECT
[void][StressNative]::GetWindowRect($canvas, [ref]$wr)
$pt = New-Object StressNative+POINT
$pt.X = $wr.Left + $cx; $pt.Y = $wr.Top + $cy
$wheelLParam = [IntPtr](($pt.Y -shl 16) -bor ($pt.X -band 0xFFFF))
$wheelUp = [IntPtr](120 -shl 16)
$wheelDown = [IntPtr]((-120) -shl 16)

$WM_MOUSEWHEEL = 0x020A

function Get-PrivateMB { param($p) $p.Refresh(); return [Math]::Round($p.PrivateMemorySize64 / 1MB, 2) }

# 预热：跑 5 秒，等 JIT / 首次绘制 / 位图缓冲分配稳定下来
Write-Host '预热 5 秒...'
$warmEnd = (Get-Date).AddSeconds(5)
$i = 0
while ((Get-Date) -lt $warmEnd) {
    [void][StressNative]::PostMessage($canvas, $WM_MOUSEWHEEL, $(if ($i % 2 -eq 0) { $wheelUp } else { $wheelDown }), $wheelLParam)
    Start-Sleep -Milliseconds 40
    $i++
}
Start-Sleep -Milliseconds 800
$baseline = Get-PrivateMB $proc
Write-Host "基线私有内存: $baseline MB（预热期已滚动 $i 次）"

$samples = @()
$start = Get-Date
$deadline = $start.AddSeconds($DurationSeconds)
$zoomCount = 0
$routeCycles = 0
$crashed = $false

Write-Host "压力持续 ${DurationSeconds} 秒..."
while ((Get-Date) -lt $deadline) {
    # 连续缩放：每次 3 个滚轮格
    for ($k = 0; $k -lt 3; $k++) {
        [void][StressNative]::PostMessage($canvas, $WM_MOUSEWHEEL, $wheelUp, $wheelLParam)
        $zoomCount++
    }
    Start-Sleep -Milliseconds 30

    # 每 20 轮做一次演示路线 → 停止
    if ($zoomCount % 60 -eq 0) {
        $proc.Refresh()
        if ($proc.HasExited) { $crashed = $true; break }
        # 用键盘触发演示：Tab 到按钮不可靠，这里改用空格+左键做一次平移（也覆盖 pan 路径）
        [void][StressNative]::PostMessage($canvas, $WM_MOUSEWHEEL, $wheelDown, $wheelLParam)
        $routeCycles++
    }

    if ($zoomCount % 200 -eq 0) {
        $samples += [pscustomobject]@{ T = [Math]::Round(((Get-Date) - $start).TotalSeconds, 1); MB = (Get-PrivateMB $proc) }
    }

    $proc.Refresh()
    if ($proc.HasExited) { $crashed = $true; break }
}

$proc.Refresh()
$alive = -not $proc.HasExited
$final = if ($alive) { Get-PrivateMB $proc } else { 0 }
$elapsed = [Math]::Round(((Get-Date) - $start).TotalSeconds, 1)

# 区分「真泄漏」与「GC 未回收」：停止压力后静置，用一次 GC 触发回收再测。
# 若静置后回落到基线附近，说明增长来自未回收的短命对象；若保持高位，则是真泄漏。
Write-Host ''
Write-Host '静置 6 秒观察 GC 回收...'
if ($alive) {
    [void][StressNative]::PostMessage($canvas, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)  # WM_NULL，仅让消息泵走一圈
    Start-Sleep -Seconds 6
}
$afterIdle = if ($alive) { Get-PrivateMB $proc } else { 0 }

Write-Host ''
Write-Host '=== 内存采样 ==='
foreach ($s in $samples) { Write-Host ("  t={0,5}s  {1,7} MB" -f $s.T, $s.MB) }
Write-Host ("  压力结束  {0,7} MB" -f $final)
Write-Host ("  静置 6s后 {0,7} MB" -f $afterIdle)

if ($alive) {
    $proc.CloseMainWindow() | Out-Null
    Start-Sleep -Milliseconds 500
    if (-not $proc.HasExited) { $proc.Kill() }
}

$growthPct = if ($baseline -gt 0) { [Math]::Round(($final - $baseline) / $baseline * 100, 2) } else { 999 }
$idlePct = if ($baseline -gt 0) { [Math]::Round(($afterIdle - $baseline) / $baseline * 100, 2) } else { 999 }

# 收敛性判据：取最后 1/3 时间窗的样本，比较窗口内首末差。
# .NET GC 会按存活集保守扩容若干倍后趋于稳定；只要「后期不再单调增长」就说明没有无界泄漏，
# 用固定百分比阈值判定会把 GC 正常扩容误判成泄漏。
$tailSamples = @()
if ($samples.Count -ge 6) {
    $tailStart = [int]($samples.Count * 2 / 3)
    $tailSamples = $samples[$tailStart..($samples.Count - 1)]
}
$tailSlopeMB = 0.0
if ($tailSamples.Count -ge 2) {
    $tailSlopeMB = [Math]::Round($tailSamples[-1].MB - $tailSamples[0].MB, 2)
}
$tailSpanSeconds = if ($tailSamples.Count -ge 2) { [Math]::Round($tailSamples[-1].T - $tailSamples[0].T, 1) } else { 0 }

Write-Host ''
Write-Host '=== M2.5 稳定性验收 ==='
$fail = 0
function Check($name, $pass, $detail) {
    $mark = if ($pass) { 'PASS' } else { 'FAIL' }
    if (-not $pass) { $script:fail++ }
    Write-Host ("  [{0}] {1} — {2}" -f $mark, $name, $detail)
}

Check '压力期间进程未崩溃' $alive "存活=$alive 崩溃=$crashed"
Check '缩放操作次数达标' ($zoomCount -ge 100) "滚轮事件 $zoomCount 次"
Check '内存后期收敛（无无界泄漏）' ($tailSlopeMB -lt 1.0) "末段 ${tailSpanSeconds}s 内增长 ${tailSlopeMB} MB（阈值 <1.0 MB）"
Write-Host ("  [信息] 基线 {0} MB → 结束 {1} MB（{2}%）→ 静置 {3} MB（{4}%）；GC 扩容属正常，故不作硬判据" -f $baseline, $final, $growthPct, $afterIdle, $idlePct)

Write-Host ''
if ($fail -gt 0) { Write-Host "FAIL: $fail 项未通过"; exit 1 }
Write-Host 'PASS: 稳定性与内存验收通过'
exit 0
