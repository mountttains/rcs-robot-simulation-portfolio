param(
    [string]$ExePath,
    [string]$OutDir,
    [ValidateSet('monitor', 'tasks', 'stats', 'settings')]
    [string]$View = 'monitor'
)

# 文字裁切验收：按子窗口矩形裁出每块区域，检查文字下沿与容器下沿之间的留白。
#
# 判据不靠人眼看图：字体以磅为单位，GDI+ 会按真实 DPI 放大，
# 一旦容器高度是按 96 DPI 写死的常量，文字底部就会被裁掉。
# 被裁的典型特征是「区域内文字的最后一排像素贴着容器下边界」——
# 因此这里逐块统计文字像素的最低行，要求它距容器下边界至少留出若干像素。
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public class ClipNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder sb, int m);
    [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static List<string> Dump(IntPtr root) {
        var list = new List<string>();
        EnumChildWindows(root, (h, l) => {
            var sb = new StringBuilder(256); GetClassName(h, sb, 256);
            RECT r; GetWindowRect(h, out r);
            string cls = sb.ToString();
            string kind = cls.Contains("Static") ? "label" : "panel";
            list.Add(string.Format("{0}|{1}|{2}|{3}|{4}|{5}|{6}", kind, GetParent(h) == root, cls, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
            return true; }, IntPtr.Zero);
        return list;
    }
}
"@
Add-Type -AssemblyName System.Drawing

[void][ClipNative]::SetProcessDPIAware()

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', $View) -PassThru
[void]$proc.WaitForInputIdle(10000)
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 150
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
}

Start-Sleep -Milliseconds 1200
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }

$scale = [ClipNative]::GetDpiForWindow($h) / 96.0
Write-Host "view = $View | DPI scale = $scale"
[void][ClipNative]::MoveWindow($h, 40, 40, [int](1500 * $scale), [int](950 * $scale), $true)
[void][ClipNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1800

$winRect = New-Object ClipNative+RECT
[void][ClipNative]::GetWindowRect($h, [ref]$winRect)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top

$bmp = New-Object System.Drawing.Bitmap $winW, $winH
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [ClipNative]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc); $g.Dispose()
$shot = Join-Path $OutDir "clip_check-$View.png"
$bmp.Save($shot, [System.Drawing.Imaging.ImageFormat]::Png)
Write-Host "PrintWindow=$ok saved=$shot"

$rows = [ClipNative]::Dump($h)
Write-Host "child windows = $($rows.Count)"

# 逐块检查：对每个「直接子窗口」，统计其矩形内深色文字像素的最低行，
# 若最低行距块下边界 < minMargin 且该块内确有文字像素，则判定可能被裁。
$minMargin = [int](2 * $scale)
$checked = 0
$failed = 0

foreach ($row in $rows) {
    $parts = $row -split '\|'
    $kind = $parts[0]; $isDirect = $parts[1]; $cls = $parts[2]
    $left = [int]$parts[3]; $top = [int]$parts[4]; $w = [int]$parts[5]; $ht = [int]$parts[6]

    # 只跳过画布（画布内容不是文字，且面积最大）。
    if ($w -lt 40 -or $ht -lt 14) { continue }
    if ($cls -match 'RichEdit|Edit|Button') {
        Write-Host ("  [SKIP] {0,-8} {1,4}x{2,-4} 输入/日志/按钮容器边框" -f $kind, $w, $ht)
        continue
    }
    if ($w -gt ($winW * 0.5) -and $ht -gt ($winH * 0.5)) { continue }

    $x0 = $left - $winRect.Left
    $y0 = $top - $winRect.Top
    if ($x0 -lt 0 -or $y0 -lt 0 -or ($x0 + $w) -gt $winW -or ($y0 + $ht) -gt $winH) { continue }

    $lowestText = -1
    $textCount = 0
    for ($y = 0; $y -lt $ht; $y++) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x0 + $x, $y0 + $y)
            $lum = 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B
            if ($lum -lt 150) {
                $textCount++
                if ($y -gt $lowestText) { $lowestText = $y }
            }
        }
    }

    if ($textCount -lt 20 -or $lowestText -lt 0) { continue }

    # 下沿描边、选中页签下划线和按钮边框也会被算成“深色像素”。
    # 若最后两行几乎被连续深色覆盖，说明命中的是边框而不是文字。
    $longestBottomRun = 0
    for ($y = [Math]::Max($ht - 2, 0); $y -lt $ht; $y++) {
        $currentRun = 0
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x0 + $x, $y0 + $y)
            $lum = 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B
            if ($lum -lt 150) {
                $currentRun++
                if ($currentRun -gt $longestBottomRun) {
                    $longestBottomRun = $currentRun
                }
            }
            else {
                $currentRun = 0
            }
        }
    }

    if ($longestBottomRun -gt ($w * 0.2)) {
        Write-Host ("  [SKIP] {0,-8} {1,4}x{2,-4} 下沿为边框/下划线，非文字裁切" -f $kind, $w, $ht)
        continue
    }

    # 深色像素占整块一半以上，说明这是「整块填充色」（如主按钮的强调色底），
    # 不是文字。对这类块「最低深色行」恒等于下边界，按文字判定必然误报，跳过。
    $totalPx = $w * $ht
    if ($textCount -gt ($totalPx * 0.5)) {
        Write-Host ("  [SKIP] {0,-8} {1,4}x{2,-4} 整块填充色（占 {3:P0}），非文字" -f $kind, $w, $ht, ($textCount / $totalPx))
        continue
    }

    $checked++
    $margin = ($ht - 1) - $lowestText
    $status = if ($margin -ge $minMargin) { 'OK' } else { 'CLIP?' }
    if ($margin -lt $minMargin) { $failed++ }
    Write-Host ("  [{0}] {1,-8} {2,4}x{3,-4} at=({4},{5}) textPx={6,5} lowestRow={7,3} margin={8,2} (need>={9})" -f $status, $kind, $w, $ht, $x0, $y0, $textCount, $lowestText, $margin, $minMargin)
}

$bmp.Dispose()
$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host "checked=$checked suspicious=$failed"
if ($failed -gt 0) { Write-Host 'RESULT: 存在疑似裁切'; exit 1 }
Write-Host 'RESULT: 无裁切'
exit 0
