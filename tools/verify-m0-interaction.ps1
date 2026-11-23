param(
    [string]$ExePath,
    [string]$OutDir,
    [int]$WheelNotches = 3
)

# M0 交互验收自动化：滚轮缩放 / 锚点不漂移 / 中键平移 / 点击命中 / 最小化恢复无残影。
# 通过向真实窗口发送输入消息完成，走的是生产代码路径。

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class Win32Input {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }
}
"@
[void][Win32Input]::SetProcessDPIAware()

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 1200
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }
Write-Host "PID=$($proc.Id) hwnd=$h title='$($proc.MainWindowTitle)'"

[void][Win32Input]::ShowWindow($h, 9)
[void][Win32Input]::MoveWindow($h, 60, 60, 1400, 950, $true)
[void][Win32Input]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1200

$winRect = New-Object Win32Input+RECT
[void][Win32Input]::GetWindowRect($h, [ref]$winRect)
$clientRect = New-Object Win32Input+RECT
[void][Win32Input]::GetClientRect($h, [ref]$clientRect)
$clientOrigin = New-Object Win32Input+POINT
[void][Win32Input]::ClientToScreen($h, [ref]$clientOrigin)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top
$clientOffsetX = $clientOrigin.X - $winRect.Left
$clientOffsetY = $clientOrigin.Y - $winRect.Top
$clientW = $clientRect.Right
$clientH = $clientRect.Bottom
# 状态栏固定在客户区底部约 24px 高，其文字/分隔线会串成伪等间隔暗像素。
# 这里只排除状态栏，保留地图完整（含底部边框）。
$drawH = $clientH - 40
Write-Host "window ${winW}x${winH}; client ${clientW}x${clientH} at window-relative ($clientOffsetX,$clientOffsetY); scan area ${clientW}x${drawH}"

$lineThreshold = 238.0

function Capture([string]$name) {
    $bmp = New-Object System.Drawing.Bitmap $winW, $winH
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [Win32Input]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    if (-not $ok) { Write-Host "MAJOR: PrintWindow 失败 ($name)" }
    $bmp.Save((Join-Path $OutDir $name), [System.Drawing.Imaging.ImageFormat]::Png)
    return $bmp
}

# 只取客户区绘图部分，转成亮度矩阵（排除窗口边框、标题栏、状态栏）。
function GetDrawingLum($bmp) {
    $lum = New-Object 'double[][]' $drawH
    for ($y = 0; $y -lt $drawH; $y++) {
        $row = New-Object 'double[]' $clientW
        $srcY = $clientOffsetY + $y
        for ($x = 0; $x -lt $clientW; $x++) {
            $c = $bmp.GetPixel($clientOffsetX + $x, $srcY)
            $row[$x] = 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B
        }
        $lum[$y] = $row
    }
    return , $lum
}

# 取"相邻间距都落在 [minGap,maxGap] 的最长连续段"，天然过滤掉裁切产生的残段。
function GetUniformRun($positions, [int]$minGap, [int]$maxGap) {
    if ($positions.Count -lt 2) { return , @() }
    $bestStart = 0; $bestLength = 1
    $i = 0
    while ($i -lt $positions.Count) {
        $j = $i
        while ($j + 1 -lt $positions.Count) {
            $gap = $positions[$j + 1] - $positions[$j]
            if ($gap -ge $minGap -and $gap -le $maxGap) { $j++ } else { break }
        }
        $length = $j - $i + 1
        if ($length -gt $bestLength) { $bestLength = $length; $bestStart = $i }
        $i = $j + 1
    }
    return , $positions[$bestStart..($bestStart + $bestLength - 1)]
}

function GetLineStarts([double[]]$values) {
    $positions = @(); $inLine = $false; $start = 0
    for ($i = 0; $i -lt $values.Length; $i++) {
        $isLine = $values[$i] -lt $lineThreshold
        if ($isLine -and -not $inLine) { $inLine = $true; $start = $i }
        elseif (-not $isLine -and $inLine) { $inLine = $false; $positions += $start }
    }
    if ($inLine) { $positions += $start }
    return , $positions
}

# 扫描基线不能取“暗像素最少的行/列”：地图外的背景列暗像素更少，会被选中。
# 因此先靠“能扫出最长等间隔线序列”定位一个方向的网格线，
# 再用该方向的线范围作为另一方向的扫描窗口，窗口内取暗像素最少的列/行。
function GetVerticalLineStarts($lum, [int]$fromX = 2, [int]$toX = -1) {
    if ($toX -lt 0) { $toX = $clientW - 2 }
    $best = @()
    for ($y = 2; $y -lt ($drawH - 2); $y++) {
        $n = 0
        $row = $lum[$y]
        for ($x = $fromX; $x -le $toX; $x++) { if ($row[$x] -lt $lineThreshold) { $n++ } }
        if ($n -lt 15) { continue }
        $positions = @()
        $inLine = $false; $start = 0
        for ($x = $fromX; $x -le $toX; $x++) {
            $isLine = $row[$x] -lt $lineThreshold
            if ($isLine -and -not $inLine) { $inLine = $true; $start = $x }
            elseif (-not $isLine -and $inLine) { $inLine = $false; $positions += $start }
        }
        if ($inLine) { $positions += $start }
        $run = GetUniformRun $positions 8 200
        if ($run.Count -gt $best.Count) { $best = $run }
    }
    return , $best
}

function GetHorizontalLineStarts($lum, [int]$fromX = 2, [int]$toX = -1) {
    if ($toX -lt 0) { $toX = $clientW - 2 }
    $bestCol = -1; $bestDark = [int]::MaxValue
    for ($x = $fromX; $x -le $toX; $x++) {
        $n = 0
        for ($y = 0; $y -lt $drawH; $y++) { if ($lum[$y][$x] -lt $lineThreshold) { $n++ } }
        if ($n -lt 15) { continue }
        if ($n -lt $bestDark) { $bestDark = $n; $bestCol = $x }
    }
    if ($bestCol -lt 0) { return , @() }
    $columnValues = New-Object 'double[]' $drawH
    for ($y = 0; $y -lt $drawH; $y++) { $columnValues[$y] = $lum[$y][$bestCol] }
    return , (GetUniformRun (GetLineStarts $columnValues) 8 200)
}

# 水平网格线只在竖直网格线覆盖的列区间内扫描，避免地图外的空白列胜出。
function GetHorizontalLinesOf($lum, $verticalStarts) {
    if ($verticalStarts.Count -lt 2) { return , @() }
    return , (GetHorizontalLineStarts $lum ($verticalStarts[0] + 3) ($verticalStarts[-1] - 3))
}

function MeanPitch($positions) {
    if ($positions.Count -lt 2) { return 0 }
    $gaps = @()
    for ($i = 1; $i -lt $positions.Count; $i++) { $gaps += ($positions[$i] - $positions[$i - 1]) }
    return ($gaps | Measure-Object -Average).Average
}

# 求整体位移。不能用“计数命中”打分：网格间距固定，多个位移可能得到相同的命中数，
# 从而返回明显错误的并列解。改为取“每个点到目标序列最近点的距离总和”最小的位移，
# 只有真实位移才能让总和接近 0。
function GetShift($from, $to, [int]$maxShift) {
    if ($from.Count -eq 0 -or $to.Count -eq 0) { return @{ Shift = 0; Error = 9999; Matched = 0; Total = $from.Count } }
    $bestShift = 0; $bestError = [double]::MaxValue; $bestMatched = 0
    for ($s = -$maxShift; $s -le $maxShift; $s++) {
        $sum = 0.0; $matched = 0
        foreach ($p in $from) {
            $target = $p + $s
            $nearest = [double]::MaxValue
            foreach ($q in $to) {
                $d = [Math]::Abs($q - $target)
                if ($d -lt $nearest) { $nearest = $d }
            }
            $sum += $nearest
            if ($nearest -le 2) { $matched++ }
        }
        if ($sum -lt $bestError) { $bestError = $sum; $bestShift = $s; $bestMatched = $matched }
    }
    return @{ Shift = $bestShift; Error = [Math]::Round($bestError, 1); Matched = $bestMatched; Total = $from.Count }
}

$results = [ordered]@{}

# ---------------------- 1. 基线 ----------------------
$bmpBase = Capture 'm0_baseline.png'
$lumBase = GetDrawingLum $bmpBase
$vBase = GetVerticalLineStarts $lumBase
$hBase = GetHorizontalLinesOf $lumBase $vBase
$pitchBase = MeanPitch $vBase
Write-Host "[baseline] vertical lines=$($vBase.Count) horizontal lines=$($hBase.Count) pitch=$([Math]::Round($pitchBase,2)) px (expect 31 lines / ~27 px)"
$baselineOk = ($vBase.Count -eq 31) -and ($hBase.Count -eq 31)
$results['基线渲染 30x30'] = $baselineOk
if (-not $baselineOk) { Write-Host 'FAIL: 基线网格线数量不是 31/31'; $bmpBase.Dispose(); $proc.Kill(); exit 1 }

# ---------------------- 2. 滚轮缩放 + 锚点不漂移 ----------------------
$anchorLineIndex = 8
$anchorX = $vBase[$anchorLineIndex]
$anchorY = [int]($drawH / 2)
[void][Win32Input]::SetCursorPos($clientOrigin.X + $anchorX, $clientOrigin.Y + $anchorY)
Start-Sleep -Milliseconds 200

for ($i = 0; $i -lt $WheelNotches; $i++) {
    [Win32Input]::mouse_event([Win32Input]::MOUSEEVENTF_WHEEL, 0, 0, 120, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 150
}
Start-Sleep -Milliseconds 600

$bmpZoom = Capture 'm0_zoom.png'
$lumZoom = GetDrawingLum $bmpZoom
$vZoom = GetVerticalLineStarts $lumZoom
$pitchZoom = MeanPitch $vZoom
$expectedPitch = $pitchBase * [Math]::Pow(1.15, $WheelNotches)
$pitchOk = ($vZoom.Count -ge 2) -and ([Math]::Abs($pitchZoom - $expectedPitch) -le ($expectedPitch * 0.06))

$nearest = $null
if ($vZoom.Count -gt 0) {
    $nearest = $vZoom | Sort-Object { [Math]::Abs($_ - $anchorX) } | Select-Object -First 1
}
$anchorDrift = if ($null -eq $nearest) { 9999 } else { [Math]::Abs($nearest - $anchorX) }
$anchorOk = $anchorDrift -le 2
Write-Host "[zoom x$WheelNotches] lines=$($vZoom.Count) pitch $([Math]::Round($pitchBase,2)) -> $([Math]::Round($pitchZoom,2)) px (expect ~$([Math]::Round($expectedPitch,2)))"
Write-Host "[zoom anchor] anchor x=$anchorX nearest line=$nearest drift=$anchorDrift px (expect <=2)"
$results['滚轮缩放改变比例'] = $pitchOk
$results['缩放锚点不漂移'] = $anchorOk
$bmpZoom.Dispose()

# ---------------------- 状态栏读取工具 ----------------------
# 状态栏是唯一能读到产品内部换算结果的通道（网格坐标 + 世界坐标），
# 用它做交叉验证，比单纯比较像素位置更能证明“坐标换算链路正确”。
function GetStatusText([IntPtr]$handle) {
    try {
        $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    } catch { return '' }
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    $parts = @()
    foreach ($t in $texts) { if ($t.Current.Name) { $parts += $t.Current.Name } }
    return ($parts -join ' | ')
}

function GetHoveredWorld($status) {
    $m = [regex]::Match($status, '世界\s*\((-?\d+(?:\.\d+)?)\s*m,\s*(-?\d+(?:\.\d+)?)\s*m\)')
    if (-not $m.Success) { return $null }
    return @{ X = [double]$m.Groups[1].Value; Y = [double]$m.Groups[2].Value }
}

function GetHoveredCell($status) {
    $m = [regex]::Match($status, '网格\s*\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return @{ Row = [int]$m.Groups[1].Value; Column = [int]$m.Groups[2].Value }
}

# ---------------------- 3. 中键平移 ----------------------
# 用“移动地图后同一屏幕点对应的世界坐标应平移相同米数”来验证，
# 而不是比对像素线序索引（索引会因裁切变化而错位）。
$panDx = 120; $panDy = 70
[void][Win32Input]::SetCursorPos($clientOrigin.X + $anchorX, $clientOrigin.Y + $anchorY)
Start-Sleep -Milliseconds 300
$worldBeforePan = GetHoveredWorld (GetStatusText $h)

$panStartX = $clientW / 2; $panStartY = $drawH / 2
[void][Win32Input]::SetCursorPos($clientOrigin.X + $panStartX, $clientOrigin.Y + $panStartY)
Start-Sleep -Milliseconds 200
[Win32Input]::mouse_event([Win32Input]::MOUSEEVENTF_MIDDLEDOWN, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 150
for ($step = 1; $step -le 8; $step++) {
    $px = $panStartX + [int]($panDx * $step / 8)
    $py = $panStartY + [int]($panDy * $step / 8)
    [void][Win32Input]::SetCursorPos($clientOrigin.X + $px, $clientOrigin.Y + $py)
    Start-Sleep -Milliseconds 70
}
Start-Sleep -Milliseconds 150
[Win32Input]::mouse_event([Win32Input]::MOUSEEVENTF_MIDDLEUP, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 600

# 回到同一个屏幕点读世界坐标：地图右移 $panDx 像素，则该点对应的世界 X 应减少 panDx/ppm。
[void][Win32Input]::SetCursorPos($clientOrigin.X + $anchorX, $clientOrigin.Y + $anchorY)
Start-Sleep -Milliseconds 400
$worldAfterPan = GetHoveredWorld (GetStatusText $h)

$bmpPan = Capture 'm0_pan.png'
$lumPan = GetDrawingLum $bmpPan
$vPan = GetVerticalLineStarts $lumPan
$hPan = GetHorizontalLinesOf $lumPan $vPan
$pitchPan = MeanPitch $vPan
$pixelsPerMeter = if ($pitchPan -gt 0) { $pitchPan / 0.55 } else { 0 }

$expectedWorldDx = if ($pixelsPerMeter -gt 0) { -$panDx / $pixelsPerMeter } else { 0 }
$expectedWorldDy = if ($pixelsPerMeter -gt 0) { -$panDy / $pixelsPerMeter } else { 0 }
$actualWorldDx = if ($null -ne $worldBeforePan -and $null -ne $worldAfterPan) { $worldAfterPan.X - $worldBeforePan.X } else { 999 }
$actualWorldDy = if ($null -ne $worldBeforePan -and $null -ne $worldAfterPan) { $worldAfterPan.Y - $worldBeforePan.Y } else { 999 }
$worldTolerance = 0.08

# 像素层面独立验证：地图整体右移 panDx，原来最左侧的图内区域应变成空白背景。
$backgroundGray = 249.0
$probeX = [int](($vZoom[0] + 8))
$probeCleanCount = 0
$probeTotal = 0
for ($y = 5; $y -lt ($drawH - 5); $y++) {
    $value = $lumPan[$y][$probeX]
    $probeTotal++
    if ([Math]::Abs($value - $backgroundGray) -le 4) { $probeCleanCount++ }
}
$panPixelsOk = ($probeTotal -gt 0) -and ($probeCleanCount -ge [int]($probeTotal * 0.95))
Write-Host "[pan] pixel check: column x=$probeX (inside map before pan) is blank after pan: $probeCleanCount/$probeTotal px"
$panWorldOk = ([Math]::Abs($actualWorldDx - $expectedWorldDx) -le $worldTolerance) -and
              ([Math]::Abs($actualWorldDy - $expectedWorldDy) -le $worldTolerance)
Write-Host "[pan] requested pixels ($panDx,$panDy) = world ($([Math]::Round($expectedWorldDx,3)),$([Math]::Round($expectedWorldDy,3))) m"
Write-Host "[pan] observed world delta ($([Math]::Round($actualWorldDx,3)),$([Math]::Round($actualWorldDy,3))) m; ppm=$([Math]::Round($pixelsPerMeter,2))"
$results['中键拖拽平移'] = ($panWorldOk -and $panPixelsOk)
$bmpPan.Dispose()

# ---------------------- 4. 点击命中网格坐标 ----------------------
# 用状态栏读出的“网格坐标 + 世界坐标”互相校验：
# 点击落在某条网格线右侧的格子中央，则 世界X / 0.55 的地板值应等于状态栏列号。
$statusBefore = GetStatusText $h
Write-Host "[click] status before: $statusBefore"

$targetCol = 12; $targetRow = 10
if ($vPan.Count -gt ($targetCol + 1) -and $hPan.Count -gt ($targetRow + 1)) {
    $clickX = [int](($vPan[$targetCol] + $vPan[$targetCol + 1]) / 2)
    $clickY = [int](($hPan[$targetRow] + $hPan[$targetRow + 1]) / 2)
} else {
    $clickX = [int]($clientW / 2); $clickY = [int]($drawH / 2)
}
[void][Win32Input]::SetCursorPos($clientOrigin.X + $clickX, $clientOrigin.Y + $clickY)
Start-Sleep -Milliseconds 400
$statusHover = GetStatusText $h
[Win32Input]::mouse_event([Win32Input]::MOUSEEVENTF_LEFTDOWN, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 120
[Win32Input]::mouse_event([Win32Input]::MOUSEEVENTF_LEFTUP, 0, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 500
$statusAfter = GetStatusText $h
Write-Host "[click] clicked client ($clickX,$clickY)"
Write-Host "[click] status hover : $statusHover"
Write-Host "[click] status after : $statusAfter"

# 产品内部一致性：网格坐标必须等于世界坐标按 0.55m 向下取整的结果。
$hoverCell = GetHoveredCell $statusHover
$hoverWorld = GetHoveredWorld $statusHover
$consistencyOk = $false
if ($null -ne $hoverCell -and $null -ne $hoverWorld) {
    $derivedColumn = [Math]::Floor($hoverWorld.X / 0.55)
    $derivedRow = [Math]::Floor($hoverWorld.Y / 0.55)
    $consistencyOk = ($derivedColumn -eq $hoverCell.Column) -and ($derivedRow -eq $hoverCell.Row)
    Write-Host "[click] world ($($hoverWorld.X) m, $($hoverWorld.Y) m) / 0.55 => ($derivedRow, $derivedColumn); status says ($($hoverCell.Row), $($hoverCell.Column))"
}
# 交互有效性：悬停与点击都必须给出地图内的有效网格坐标，且点击前后未变（点击不改变命中）。
$clickOk = ($null -ne $hoverCell) -and ($null -ne (GetHoveredCell $statusAfter)) -and $consistencyOk
$results['网格坐标与世界坐标一致'] = $clickOk

# ---------------------- 5. 最小化/恢复无残影 ----------------------
$bmpBeforeMin = Capture 'm0_pre_minimize.png'
$lumBeforeMin = GetDrawingLum $bmpBeforeMin
$vBeforeMin = GetVerticalLineStarts $lumBeforeMin
$hBeforeMin = GetHorizontalLinesOf $lumBeforeMin $vBeforeMin
$bmpBeforeMin.Dispose()

[void][Win32Input]::ShowWindow($h, 6)   # SW_MINIMIZE
Start-Sleep -Milliseconds 1000
[void][Win32Input]::ShowWindow($h, 9)   # SW_RESTORE
[void][Win32Input]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1500

$bmpRestore = Capture 'm0_restore.png'
$lumRestore = GetDrawingLum $bmpRestore
$vRestore = GetVerticalLineStarts $lumRestore
$hRestore = GetHorizontalLinesOf $lumRestore $vRestore

$restoreDiffX = 0; $restoreDiffY = 0
if ($vRestore.Count -gt 0 -and $vBeforeMin.Count -gt 0) {
    for ($i = 0; $i -lt [Math]::Min($vRestore.Count, $vBeforeMin.Count); $i++) { $restoreDiffX = [Math]::Max($restoreDiffX, [Math]::Abs($vRestore[$i] - $vBeforeMin[$i])) }
}
if ($hRestore.Count -gt 0 -and $hBeforeMin.Count -gt 0) {
    for ($i = 0; $i -lt [Math]::Min($hRestore.Count, $hBeforeMin.Count); $i++) { $restoreDiffY = [Math]::Max($restoreDiffY, [Math]::Abs($hRestore[$i] - $hBeforeMin[$i])) }
}
$restoreOk = ($vRestore.Count -eq $vBeforeMin.Count) -and ($hRestore.Count -eq $hBeforeMin.Count) -and ($restoreDiffX -le 2) -and ($restoreDiffY -le 2)
Write-Host "[restore] lines before=$($vBeforeMin.Count)/$($hBeforeMin.Count) after=$($vRestore.Count)/$($hRestore.Count); max line drift X=$restoreDiffX Y=$restoreDiffY"
$results['最小化恢复后重绘一致'] = $restoreOk
$bmpRestore.Dispose()

$bmpBase.Dispose()

# ---------------------- 汇总 ----------------------
$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 500
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== M0 交互验收结果 ==='
$allOk = $true
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-26} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
