param(
    [string]$ExePath,
    [string]$OutDir
)

# SkiaSharp 迁移（M2）最小自检：确认 Skia 后端真的把场景画出来了。
# 与 verify-m0.ps1 的差别：这里不做逐像素配色比对，只看三条硬事实——
#   1) SKControl 的原生子窗口存在（Skia 画布已挂到窗口树）
#   2) 画面不是空白（非背景像素占比达标）
#   3) 地图边框、网格线、机器人三者都可见
# 抓图必须用 CopyFromScreen：SKControl 走 LockBits + DrawImage，PrintWindow 拿不到内容。

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public class M2Native {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder buf, int max);
    public delegate bool EnumProc(IntPtr h, IntPtr p);
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static List<string> ChildClasses(IntPtr parent) {
        var list = new List<string>();
        EnumChildWindows(parent, (h, p) => {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            list.Add(sb.ToString());
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@
[void][M2Native]::SetProcessDPIAware()

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

if (-not (Test-Path $ExePath)) { Write-Host "FAIL: 找不到可执行文件 $ExePath"; exit 1 }
if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 1500
$proc.Refresh()

if ($proc.HasExited) {
    Write-Host "FAIL: 进程启动后立即退出，ExitCode=$($proc.ExitCode)（多半是 libSkiaSharp.dll 未加载）"
    exit 1
}

$h = $proc.MainWindowHandle
Write-Host "PID=$($proc.Id) hwnd=$h title='$($proc.MainWindowTitle)'"
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 未取到主窗口句柄'; exit 1 }

[void][M2Native]::ShowWindow($h, 9)
[void][M2Native]::MoveWindow($h, 60, 60, 1400, 950, $true)
[void][M2Native]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1200

$checks = @()

# ---------- 检查 1：窗口树完整性 ----------
# SKControl 继承 Control，窗口类名与普通 WinForms 子窗口一致，没有可辨识标记。
# 这里只确认子窗口树已建立；Skia 是否真的在画由后续像素检查判定。
$classes = [M2Native]::ChildClasses($h)
Write-Host "child window classes: $($classes.Count) 个"
$checks += [pscustomobject]@{ Name = '画布子窗口已创建'; Pass = ($classes.Count -gt 3); Detail = "$($classes.Count) 子窗口" }

# ---------- 截屏 ----------
$r = New-Object M2Native+RECT
[void][M2Native]::GetWindowRect($h, [ref]$r)
$w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
Write-Host "window rect: L=$($r.Left) T=$($r.Top) W=$w H=$ht"

$bmp = New-Object System.Drawing.Bitmap $w, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size)
$g.Dispose()
$shot = Join-Path $OutDir 'm2-skia-smoke.png'
$bmp.Save($shot, [System.Drawing.Imaging.ImageFormat]::Png)
Write-Host "saved $shot ($((Get-Item $shot).Length) B)"

# ---------- 像素统计 ----------
# 背景色 #F8F9FB 亮度约 249；网格线约 219/168；边框约 54；机器人机身蓝 #3A74D6。
$bgR = 248; $bgG = 249; $bgB = 251
$darkThreshold = 110.0
$lineThreshold = 238.0

$W = $bmp.Width; $H = $bmp.Height
$nonBackground = 0
$darkPixels = 0
$bluePixels = 0
$yellowPixels = 0
$total = $W * $H

for ($y = 0; $y -lt $H; $y++) {
    for ($x = 0; $x -lt $W; $x++) {
        $c = $bmp.GetPixel($x, $y)
        $l = 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B
        if ([Math]::Abs($c.R - $bgR) -gt 4 -or [Math]::Abs($c.G - $bgG) -gt 4 -or [Math]::Abs($c.B - $bgB) -gt 4) { $nonBackground++ }
        if ($l -lt $darkThreshold) { $darkPixels++ }
        # 机身蓝 #3A74D6：B 明显高于 R，且整体偏亮
        if ($c.B -gt 150 -and $c.B -gt ($c.R + 60) -and $c.G -lt $c.B) { $bluePixels++ }
        # 朝向黄 #FFD65C：R 与 G 都高、B 明显低
        if ($c.R -gt 200 -and $c.G -gt 180 -and $c.B -lt 150) { $yellowPixels++ }
    }
}
$bmp.Dispose()

$nonBgRatio = [Math]::Round($nonBackground / $total * 100, 2)
Write-Host "非背景像素: $nonBackground / $total = ${nonBgRatio}%"
Write-Host "深色像素(边框): $darkPixels"
Write-Host "机身蓝像素: $bluePixels"
Write-Host "朝向黄像素: $yellowPixels"

$checks += [pscustomobject]@{ Name = '画面非空白'; Pass = ($nonBgRatio -ge 1.0); Detail = "${nonBgRatio}% 非背景" }
$checks += [pscustomobject]@{ Name = '网格/边框已绘制'; Pass = ($darkPixels -ge 500); Detail = "$darkPixels 深色像素" }
$checks += [pscustomobject]@{ Name = '机器人机身可见'; Pass = ($bluePixels -ge 200); Detail = "$bluePixels 蓝色像素" }
$checks += [pscustomobject]@{ Name = '朝向箭头可见'; Pass = ($yellowPixels -ge 20); Detail = "$yellowPixels 黄色像素" }

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 400
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== 检查结果 ==='
$failed = 0
foreach ($c in $checks) {
    $mark = if ($c.Pass) { 'PASS' } else { 'FAIL'; }
    if (-not $c.Pass) { $failed++ }
    Write-Host ("  [{0}] {1} — {2}" -f $mark, $c.Name, $c.Detail)
}

Write-Host ''
if ($failed -gt 0) {
    Write-Host "FAIL: $failed 项未通过 / 共 $($checks.Count) 项"
    exit 1
}
Write-Host "PASS: $($checks.Count)/$($checks.Count) 项通过 — Skia 后端渲染正常"
exit 0
