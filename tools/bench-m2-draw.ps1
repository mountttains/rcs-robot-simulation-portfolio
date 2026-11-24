param(
    [string]$ExePath,
    [int]$Iterations = 200
)

# M2.5 单帧绘制耗时实测。
# 用 RedrawWindow + RDW_INVALIDATE + RDW_UPDATENOW 同步触发一次真实重绘：
# 该调用会阻塞到 WM_PAINT 处理完毕才返回，因此计时包含
# Skia 光栅化 + SKControl 的 LockBits/DrawImage 位块传输，是端到端的真实绘制成本。
# 预热若干次以排除首次绘制、字体加载与位图缓冲分配的影响。

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public class PaintBench {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr p);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder buf, int max);
    [DllImport("user32.dll")] public static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    public struct RECT { public int Left, Top, Right, Bottom; }

    public const uint RDW_INVALIDATE = 0x0001;
    public const uint RDW_UPDATENOW = 0x0100;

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

    public static double PaintOnceMs(IntPtr hwnd) {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_UPDATENOW);
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }
}
"@
[void][PaintBench]::SetProcessDPIAware()

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 1500
$proc.Refresh()

if ($proc.HasExited) { Write-Host "FAIL: 进程启动即退出 ExitCode=$($proc.ExitCode)"; exit 1 }

$h = $proc.MainWindowHandle
[void][PaintBench]::ShowWindow($h, 9)
[void][PaintBench]::MoveWindow($h, 60, 60, 1400, 950, $true)
[void][PaintBench]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1200

$area = 0
$canvas = [PaintBench]::LargestChild($h, [ref]$area)
if ($canvas -eq [IntPtr]::Zero) { Write-Host 'FAIL: 未找到画布'; $proc.Kill(); exit 1 }
Write-Host "canvas hwnd=$canvas area=$area"

for ($i = 0; $i -lt 30; $i++) { [void][PaintBench]::PaintOnceMs($canvas) }

$times = New-Object 'double[]' $Iterations
for ($i = 0; $i -lt $Iterations; $i++) { $times[$i] = [PaintBench]::PaintOnceMs($canvas) }

$sorted = @($times | Sort-Object)
$mean = [Math]::Round((($times | Measure-Object -Average).Average), 3)
$p50 = [Math]::Round($sorted[[int]($Iterations * 0.5)], 3)
$p95 = [Math]::Round($sorted[[int]($Iterations * 0.95)], 3)
$max = [Math]::Round($sorted[-1], 3)
$min = [Math]::Round($sorted[0], 3)

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 400
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host "=== 端到端单帧绘制耗时（$Iterations 次，含 Skia 光栅化 + 位块传输）==="
Write-Host "  min  = $min ms"
Write-Host "  p50  = $p50 ms"
Write-Host "  mean = $mean ms"
Write-Host "  p95  = $p95 ms"
Write-Host "  max  = $max ms"
Write-Host '  帧预算 33.33 ms（30FPS）；硬指标 p95 < 16 ms'

Write-Host ''
if ($p95 -lt 16.0) {
    Write-Host "PASS: p95 $p95 ms < 16 ms"
    exit 0
}
Write-Host "FAIL: p95 $p95 ms >= 16 ms"
exit 1
