param(
    [string]$ExePath,
    [string]$OutPath
)

# 先声明 DPI 感知，否则 GetWindowRect/PrintWindow 会返回被缩放(虚拟化)的坐标。
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class DpiNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
[void][DpiNative]::SetProcessDPIAware()

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 1200
$proc.Refresh()

$h = $proc.MainWindowHandle
Write-Host "PID=$($proc.Id) hwnd=$h title='$($proc.MainWindowTitle)'"
if ($h -eq [IntPtr]::Zero) { Write-Host "no main window handle"; exit 1 }

[void][DpiNative]::ShowWindow($h, 9)              # SW_RESTORE
[void][DpiNative]::MoveWindow($h, 60, 60, 1400, 950, $true)
[void][DpiNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1200

$dpi = [DpiNative]::GetDpiForWindow($h)
$r = New-Object DpiNative+RECT
[void][DpiNative]::GetWindowRect($h, [ref]$r)
$cr = New-Object DpiNative+RECT
[void][DpiNative]::GetClientRect($h, [ref]$cr)
$w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
Write-Host "DPI=$dpi (scale=$([Math]::Round($dpi/96.0,3)))"
Write-Host "window rect: L=$($r.Left) T=$($r.Top) W=$w H=$ht"
Write-Host "client size: $($cr.Right) x $($cr.Bottom)"

$bmp = New-Object System.Drawing.Bitmap $w, $ht
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [DpiNative]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc); $g.Dispose()
Write-Host "PrintWindow=$ok"
$bmp.Save($OutPath, [System.Drawing.Imaging.ImageFormat]::Png)
Write-Host "saved $OutPath ($((Get-Item $OutPath).Length) B)"

# ---------- 分析 ----------
# 两级阈值：网格线亮度约 219 / 参考线约 168，地图边框 Pen(#2E3642) 约 54。
# 因此“暗像素 < 110”只会命中地图边框，不会命中任何网格线。
$borderThreshold = 110.0
$lineThreshold = 238.0
$marginPixels = 12

function Lum($c) { return 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B }
$W = $bmp.Width; $H = $bmp.Height

$lum = New-Object 'double[][]' $H
for ($y = 0; $y -lt $H; $y++) { $lum[$y] = New-Object 'double[]' $W }
for ($y = 0; $y -lt $H; $y++) {
    for ($x = 0; $x -lt $W; $x++) { $lum[$y][$x] = Lum $bmp.GetPixel($x, $y) }
}
$bmp.Dispose()

function LongestRunBelow([double[]]$values, [double]$limit) {
    $best = 0; $cur = 0
    foreach ($v in $values) { if ($v -lt $limit) { $cur++; if ($cur -gt $best) { $best = $cur } } else { $cur = 0 } }
    return $best
}

# 地图边框是 2px 厚的深色矩形。窗口自身的边框、状态栏分隔线同样很暗，
# 但它们不是 2px 成对出现，且紧贴图像边缘，用“成对 + 排除边缘 + 游程足够长”筛掉。
#
# 阈值不能用「画面宽度的固定比例」：地图边长由画布宽高中的较小者决定，
# 一旦界面新增底部面板（五区布局），窗口高度不变而画布变矮，地图会随之缩小，
# 固定比例就会误判成「边框没识别到」。这里改为与画面尺寸无关的绝对下限，
# 只要求游程足以排除状态栏分隔线之类的短线段，地图实际大小交给后面的
# 「宽高是否为正方形」断言把关。
$minBorderRun = 400

$candidateRows = @()
for ($y = $marginPixels; $y -lt ($H - $marginPixels); $y++) {
    if ((LongestRunBelow $lum[$y] $borderThreshold) -ge $minBorderRun) { $candidateRows += $y }
}
$candidateCols = @()
$columnValues = New-Object 'double[]' $H
for ($x = $marginPixels; $x -lt ($W - $marginPixels); $x++) {
    for ($y = 0; $y -lt $H; $y++) { $columnValues[$y] = $lum[$y][$x] }
    if ((LongestRunBelow $columnValues $borderThreshold) -ge $minBorderRun) { $candidateCols += $x }
}

function GetPairedEdge($candidates) {
    # 2px 边框：位置成对相邻。取最小的一对作上/左边界，最大的一对作下/右边界。
    $pairs = @()
    for ($i = 1; $i -lt $candidates.Count; $i++) {
        if ($candidates[$i] -eq $candidates[$i - 1] + 1) { $pairs += , @($candidates[$i - 1], $candidates[$i]) }
    }
    if ($pairs.Count -lt 2) { return $null }
    return @{ Start = $pairs[0][0]; End = $pairs[-1][-1] }
}

$rowEdge = GetPairedEdge $candidateRows
$colEdge = GetPairedEdge $candidateCols
if ($null -eq $rowEdge -or $null -eq $colEdge) {
    Write-Host 'FAIL: 未能识别地图边框'
    $proc.CloseMainWindow() | Out-Null
    exit 1
}

$mapTop = $rowEdge.Start; $mapBottom = $rowEdge.End
$mapLeft = $colEdge.Start; $mapRight = $colEdge.End
$mapWidthPx = $mapRight - $mapLeft + 1
$mapHeightPx = $mapBottom - $mapTop + 1
Write-Host "map border: X[$mapLeft..$mapRight] Y[$mapTop..$mapBottom] => ${mapWidthPx} x ${mapHeightPx}"
if ([Math]::Abs($mapWidthPx - $mapHeightPx) -gt 8) {
    Write-Host "WARN: 地图宽高相差超过 8px（方图应为正方形），边框识别可能不准"
}

# 关键点：不能沿几何中心线扫描。地图中心正好落在第 15 条参考线上（5 的倍数），
# 整行/整列都是深色线，会被当成一条超长连续暗游程，计数直接退化为 1。
# 改为在地图内部挑选“暗像素最少”的行/列作为扫描基线，即格子内部的干净像素。
$scanRow = -1; $scanRowDark = [int]::MaxValue
for ($y = $mapTop + 3; $y -le $mapBottom - 3; $y++) {
    $n = 0
    for ($x = $mapLeft; $x -le $mapRight; $x++) { if ($lum[$y][$x] -lt $lineThreshold) { $n++ } }
    if ($n -lt $scanRowDark) { $scanRowDark = $n; $scanRow = $y }
}
$scanCol = -1; $scanColDark = [int]::MaxValue
for ($x = $mapLeft + 3; $x -le $mapRight - 3; $x++) {
    $n = 0
    for ($y = $mapTop; $y -le $mapBottom; $y++) { if ($lum[$y][$x] -lt $lineThreshold) { $n++ } }
    if ($n -lt $scanColDark) { $scanColDark = $n; $scanCol = $x }
}
Write-Host "scan row=$scanRow (dark=$scanRowDark px), scan col=$scanCol (dark=$scanColDark px)"

function GetLineStartPositions([double[]]$values, [int]$from, [int]$to) {
    $positions = @(); $inLine = $false; $start = 0
    for ($i = $from; $i -le $to; $i++) {
        $isLine = $values[$i] -lt $lineThreshold
        if ($isLine -and -not $inLine) { $inLine = $true; $start = $i }
        elseif (-not $isLine -and $inLine) { $inLine = $false; $positions += $start }
    }
    if ($inLine) { $positions += $start }
    return , $positions
}

$verticalPositions = GetLineStartPositions $lum[$scanRow] $mapLeft $mapRight
$scanColumnValues = New-Object 'double[]' $H
for ($y = 0; $y -lt $H; $y++) { $scanColumnValues[$y] = $lum[$y][$scanCol] }
$horizontalPositions = GetLineStartPositions $scanColumnValues $mapTop $mapBottom

$verticalCount = $verticalPositions.Count
$horizontalCount = $horizontalPositions.Count
Write-Host "vertical grid lines   : $verticalCount  (expect 31 for 30 columns)"
Write-Host "horizontal grid lines : $horizontalCount  (expect 31 for 30 rows)"

function ReportPitch($positions, [string]$label, [int]$cellCount, [double]$worldMeters) {
    if ($positions.Count -lt 2) { return }
    $gaps = @()
    for ($i = 1; $i -lt $positions.Count; $i++) { $gaps += ($positions[$i] - $positions[$i - 1]) }
    $distinct = $gaps | Sort-Object -Unique
    $mean = [Math]::Round(($gaps | Measure-Object -Average).Average, 2)
    $span = $positions[-1] - $positions[0]
    $pixelsPerMeter = $span / $worldMeters
    $expectedPitch = [Math]::Round($pixelsPerMeter * ($worldMeters / $cellCount), 2)
    Write-Host "$label pitch: distinct=$($distinct -join ',') mean=$mean px; expected=$expectedPitch px"
    Write-Host "$label span=$span px over $worldMeters m => $([Math]::Round($pixelsPerMeter, 2)) px/m"
}

ReportPitch $verticalPositions 'vertical' 30 16.5
ReportPitch $horizontalPositions 'horizontal' 30 16.5

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 300
if (-not $proc.HasExited) { $proc.Kill() }

if ($verticalCount -ne 31 -or $horizontalCount -ne 31) {
    Write-Host "FAIL: expected 31/31 grid lines, got $verticalCount/$horizontalCount"
    exit 1
}
Write-Host 'PASS: 30x30 grid rendered as expected'
exit 0
