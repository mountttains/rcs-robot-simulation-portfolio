param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$OutDir
)

# M4 多机可视化与选中交互的窗口级验收。
#
# 单元测试覆盖不到「三台车同时画出来」「点左栏换车」「换了车后操作只作用于新车」，
# 因此这里走真实窗口：截屏数像素、UIAutomation 读文本、向真实控件投递鼠标消息。
#
# 判据：
#   ① 画布上同时存在 3 台车的机身色像素块（连通分量计数，不是像素总数）
#   ② 左栏出现 3 个机器人行（R01/R02/R03）
#   ③ 给 R02 设目标后，R01 的格坐标不变（选中隔离有效）
#   ④ 切换选中项后，右栏详情的编号随之变化
#   ⑤ 顶部「在线车辆」显示真实台数 3 / 3
#   ⑥ 给 R02 设目标后 R02 自己确实动了（否则 ③ 可能只是「谁都没动」）
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class FleetNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int ht, bool repaint);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern int GetClassName(IntPtr h, StringBuilder sb, int m);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    public struct RECT { public int Left, Top, Right, Bottom; }
    public struct POINT { public int X, Y; }

    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;

    public static IntPtr MakeLParam(int x, int y) {
        return (IntPtr)((y << 16) | (x & 0xFFFF));
    }
}
"@
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

[void][FleetNative]::SetProcessDPIAware()

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 2200
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }

$scale = [FleetNative]::GetDpiForWindow($h) / 96.0
Write-Host "PID=$($proc.Id) hwnd=$h dpi scale=$scale"

# 窗口尺寸必须按 DPI 放大后再请求：MinimumSize 也被 UiTheme.Scale 放大过，
# 按 96 DPI 物理像素请求会被钳制，画布反而变小，机器人挤成一团。
[void][FleetNative]::ShowWindow($h, 9)
[void][FleetNative]::MoveWindow($h, 40, 40, [int](1500 * $scale), [int](950 * $scale), $true)
[void][FleetNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 2000

$winRect = New-Object FleetNative+RECT
[void][FleetNative]::GetWindowRect($h, [ref]$winRect)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top

# 定位画布：面积最大的非状态栏子窗口（与 verify-m3-navigation.ps1 同一口径）。
$canvasHandle = [IntPtr]::Zero
$canvasArea = 0
$canvasRect = $null
$enumCb = [FleetNative+EnumProc]{
    param($hWnd, $lParam)
    $sb = New-Object System.Text.StringBuilder 256
    [void][FleetNative]::GetClassName($hWnd, $sb, 256)
    if ($sb.ToString() -match 'statusbar') { return $true }
    $r = New-Object FleetNative+RECT
    if ([FleetNative]::GetWindowRect($hWnd, [ref]$r)) {
        $area = ($r.Right - $r.Left) * ($r.Bottom - $r.Top)
        if ($area -gt $script:canvasArea) {
            $script:canvasArea = $area
            $script:canvasHandle = $hWnd
            $script:canvasRect = $r
        }
    }
    return $true
}
[void][FleetNative]::EnumChildWindows($h, $enumCb, [IntPtr]::Zero)
if ($canvasHandle -eq [IntPtr]::Zero) { Write-Host 'FAIL: 未找到画布'; $proc.Kill(); exit 1 }

$canvasW = $canvasRect.Right - $canvasRect.Left
$canvasH = $canvasRect.Bottom - $canvasRect.Top
$canvasOriginX = $canvasRect.Left
$canvasOriginY = $canvasRect.Top
Write-Host "canvas ${canvasW}x${canvasH} at screen ($canvasOriginX,$canvasOriginY)"

function Capture {
    $bmp = New-Object System.Drawing.Bitmap $winW, $winH
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [FleetNative]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    return @{ Bitmap = $bmp; Ok = $ok }
}

function GetUiTexts([IntPtr]$handle) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle) } catch { return @() }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    $parts = @()
    foreach ($t in $texts) { if ($t.Current.Name) { $parts += $t.Current.Name } }
    return $parts
}

function GetStatusText([IntPtr]$handle) {
    return ((GetUiTexts $handle) -join ' | ')
}

function GetRobotId($status) {
    $m = [regex]::Match($status, '机器人\s*(\S+?)\s*·')
    if (-not $m.Success) { return '' }
    return $m.Groups[1].Value
}

function GetRobotCell($status) {
    $m = [regex]::Match($status, '格\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return @{ Row = [int]$m.Groups[1].Value; Column = [int]$m.Groups[2].Value }
}

function GetDetailHeader($status) {
    $m = [regex]::Match($status, '当前选中\s*·\s*(R\d+)')
    if (-not $m.Success) { return '' }
    return $m.Groups[1].Value
}

# 左栏机器人行在 UIA 树里的形态是 "R01 · 空闲"。返回出现的行编号集合。
function GetLeftRowIds {
    $ids = @()
    foreach ($t in (GetUiTexts $h)) {
        $m = [regex]::Match($t, '^(R\d+)\s*·\s*\S+$')
        if ($m.Success) { $ids += $m.Groups[1].Value }
    }
    return $ids
}

# 机身色随调度状态变化，六种状态色都要认：
#   空闲 (58,116,214) / 执行中 (138,74,196) / 等待 (214,160,40)
#   已到达 (38,158,92) / 恢复中 (226,118,36) / 恢复失败 (196,48,48)
# 只认蓝色的话，三台车跑起来全变紫色，连通分量数会算成 0。
# 按「连通分量」计数而不是像素总数：三台车挤在一起时像素总数会变但车数不变。
function TestRobotBodyColor([int]$r, [int]$g, [int]$b, [int]$tol) {
    $colors = @(
        @(58, 116, 214), @(138, 74, 196), @(214, 160, 40),
        @(38, 158, 92), @(226, 118, 36), @(196, 48, 48)
    )
    foreach ($c in $colors) {
        if ([Math]::Abs($r - $c[0]) -le $tol -and [Math]::Abs($g - $c[1]) -le $tol -and [Math]::Abs($b - $c[2]) -le $tol) {
            return $true
        }
    }
    return $false
}

function CountRobotBlobs($bmp) {
    $tol = 14
    $hits = New-Object System.Collections.ArrayList

    for ($y = 0; $y -lt $canvasH; $y += 2) {
        for ($x = 0; $x -lt $canvasW; $x += 2) {
            $c = $bmp.GetPixel($canvasOriginX - $winRect.Left + $x, $canvasOriginY - $winRect.Top + $y)
            if (TestRobotBodyColor $c.R $c.G $c.B $tol) {
                [void]$hits.Add(@($x, $y))
            }
        }
    }

    # 按距离聚簇：机身直径远小于格间距，14px 邻域不会把两台车并进同一簇。
    $clusters = New-Object System.Collections.ArrayList
    foreach ($hit in $hits) {
        $placed = $false
        foreach ($cl in $clusters) {
            if ([Math]::Abs($cl.SumX / $cl.Count - $hit[0]) -le 14 -and [Math]::Abs($cl.SumY / $cl.Count - $hit[1]) -le 14) {
                $cl.SumX += $hit[0]; $cl.SumY += $hit[1]; $cl.Count++
                $placed = $true
                break
            }
        }
        if (-not $placed) {
            [void]$clusters.Add([pscustomobject]@{ SumX = $hit[0]; SumY = $hit[1]; Count = 1 })
        }
    }

    $solid = @($clusters | Where-Object { $_.Count -ge 8 })
    return @{ Total = $clusters.Count; Solid = $solid.Count; Hits = $hits.Count }
}

# 点击画布客户区坐标（相对画布左上角）。
function ClickCanvas([int]$cx, [int]$cy) {
    $lp = [FleetNative]::MakeLParam($cx, $cy)
    [void][FleetNative]::PostMessage($canvasHandle, [FleetNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 120
    [void][FleetNative]::PostMessage($canvasHandle, [FleetNative]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
    Start-Sleep -Milliseconds 120
    [void][FleetNative]::PostMessage($canvasHandle, [FleetNative]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 350
}

# 找到左栏某一行标签的窗口句柄。标签的文本会进 UIA 树，因此不需要按像素猜位置。
function FindRowHandle([string]$robotId) {
    try { $root = [System.Windows.Automation.AutomationElement]::FromHandle($h) } catch { return [IntPtr]::Zero }
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    foreach ($t in $texts) {
        if ($t.Current.Name -match ('^' + $robotId + '\s*·')) {
            return [IntPtr]$t.Current.NativeWindowHandle
        }
    }
    return [IntPtr]::Zero
}

# 点击左栏的一行：直接向该标签投递鼠标消息，不依赖窗口是否拿到前台焦点。
function SelectRow([string]$robotId) {
    $rowHandle = FindRowHandle $robotId
    if ($rowHandle -eq [IntPtr]::Zero) { return $false }

    $lp = [FleetNative]::MakeLParam(6, 6)
    [void][FleetNative]::PostMessage($rowHandle, [FleetNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 100
    [void][FleetNative]::PostMessage($rowHandle, [FleetNative]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
    Start-Sleep -Milliseconds 100
    [void][FleetNative]::PostMessage($rowHandle, [FleetNative]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 400
    return $true
}

# 用产品自己的命中测试探明某个画布像素落在哪一格，避免脚本自己推算视口变换。
function ProbeCell([int]$cx, [int]$cy) {
    [void][FleetNative]::SetCursorPos($canvasOriginX + $cx, $canvasOriginY + $cy)
    Start-Sleep -Milliseconds 90
    $s = GetStatusText $h
    $m = [regex]::Match($s, '网格\s*\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return @{ Row = [int]$m.Groups[1].Value; Column = [int]$m.Groups[2].Value }
}

$results = [ordered]@{}

# ---------- 基线：三台车都画出来、左栏三行都在 ----------
$shot0 = Capture
$blob0 = CountRobotBlobs $shot0.Bitmap
$status0 = GetStatusText $h
$rowIds0 = GetLeftRowIds
$r01Cell0 = GetRobotCell $status0
Write-Host "[baseline] robot blobs=$($blob0.Solid) (all=$($blob0.Total) hits=$($blob0.Hits))"
Write-Host "[baseline] rows=$($rowIds0 -join ',')"
Write-Host "[baseline] status: $status0"

$results['画布同时存在3台车'] = ($blob0.Solid -eq 3)
$results['左栏出现3个机器人行'] = (($rowIds0 | Select-Object -Unique).Count -eq 3)
$results['三个行编号为R01R02R03'] = (
    ($rowIds0 -contains 'R01') -and ($rowIds0 -contains 'R02') -and ($rowIds0 -contains 'R03'))
# UIA 遍历顺序是 z-order 而不是视觉顺序，指标卡的值与口径可能前后颠倒，
# 因此两种排列都接受：只要「3 / 3」紧邻「在线车辆」即可。
$results['在线车辆显示真实台数'] = (
    ($status0 -match '在线车辆\s*\|\s*3\s*/\s*3') -or ($status0 -match '3\s*/\s*3\s*\|\s*在线车辆'))
$results['默认选中R01'] = ((GetDetailHeader $status0) -eq 'R01') -and ((GetRobotId $status0) -eq 'R01')

$shot0.Bitmap.Save((Join-Path $OutDir 'm4_fleet_baseline.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot0.Bitmap.Dispose()

# ---------- 切换到 R02 ----------
$clicked = SelectRow 'R02'
$status1 = GetStatusText $h
$header1 = GetDetailHeader $status1
$id1 = GetRobotId $status1
Write-Host "[select R02] clicked=$clicked header=$header1 statusId=$id1"
Write-Host "[select R02] status: $status1"

$results['点击行能切换选中项'] = ($clicked -and $header1 -eq 'R02' -and $id1 -eq 'R02')
$results['切换选中后右栏编号随之变化'] = ($header1 -ne (GetDetailHeader $status0))

# 这条是后面「R02 自己动了」的前提：若选中没生效，状态栏读到的仍是 R01，
# 那条判据会靠 R01 的位移蒙对（反向实验实测如此），必须单独盯住。
$results['设目标前选中确实是R02'] = ($id1 -eq 'R02')
$r02CellStart = GetRobotCell $status1
Write-Host "[select R02] R02 cell=$($r02CellStart.Row),$($r02CellStart.Column)"

# ---------- 给 R02 设目标 ----------
# 目标格由产品命中测试探明：取画布右下角一带、离 R02 起点足够远的可通行格。
$targetX = 0
$targetY = 0
$targetCell = $null
foreach ($frac in @(@(0.72, 0.72), @(0.30, 0.78), @(0.78, 0.40), @(0.22, 0.30))) {
    $px = [int]($canvasW * $frac[0])
    $py = [int]($canvasH * $frac[1])
    $probe = ProbeCell $px $py
    if ($null -eq $probe) { continue }
    if ($probe.Row -eq 15) { continue }
    if (($null -ne $r02CellStart) -and
        ([Math]::Abs($probe.Row - $r02CellStart.Row) + [Math]::Abs($probe.Column - $r02CellStart.Column)) -lt 4) {
        continue
    }
    $targetX = $px; $targetY = $py; $targetCell = $probe
    break
}

if ($null -eq $targetCell) {
    Write-Host 'FAIL: 未能定位可用于设置目的的格'
    $proc.Kill()
    exit 1
}

Write-Host "[goal] R02 -> ($($targetCell.Row),$($targetCell.Column)) at canvas ($targetX,$targetY)"
ClickCanvas $targetX $targetY

$movedR02 = $false
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Milliseconds 400
    $s = GetStatusText $h
    $c = GetRobotCell $s
    if ($null -ne $c -and $null -ne $r02CellStart -and
        (($c.Row -ne $r02CellStart.Row) -or ($c.Column -ne $r02CellStart.Column))) {
        $movedR02 = $true
        break
    }
}
Start-Sleep -Milliseconds 400
$status2 = GetStatusText $h
$r02CellEnd = GetRobotCell $status2
Write-Host "[goal] R02 cell $($r02CellStart.Row),$($r02CellStart.Column) -> $($r02CellEnd.Row),$($r02CellEnd.Column)"
$results['设置目标后R02开始移动'] = $movedR02
$results['R02自己位置发生变化'] = (
    ($null -ne $r02CellStart) -and ($null -ne $r02CellEnd) -and
    (($r02CellStart.Row -ne $r02CellEnd.Row) -or ($r02CellStart.Column -ne $r02CellEnd.Column)))

$shot2 = Capture
$shot2.Bitmap.Save((Join-Path $OutDir 'm4_fleet_r02_moving.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot2.Bitmap.Dispose()

# ---------- 切回 R01，确认它的格坐标没被动过 ----------
[void](SelectRow 'R01')
Start-Sleep -Milliseconds 300
$status3 = GetStatusText $h
$r01Cell1 = GetRobotCell $status3
$header3 = GetDetailHeader $status3
Write-Host "[back to R01] header=$header3 cell=$($r01Cell1.Row),$($r01Cell1.Column) (baseline $($r01Cell0.Row),$($r01Cell0.Column))"

$results['切回R01后右栏编号回到R01'] = ($header3 -eq 'R01')
$results['给R02设目标不影响R01位置'] = (
    ($null -ne $r01Cell0) -and ($null -ne $r01Cell1) -and
    ($r01Cell0.Row -eq $r01Cell1.Row) -and ($r01Cell0.Column -eq $r01Cell1.Column))

# ---------- 再次确认三台车都还在画布上 ----------
$shot3 = Capture
$blob3 = CountRobotBlobs $shot3.Bitmap
Write-Host "[final] robot blobs=$($blob3.Solid) (all=$($blob3.Total))"
$results['移动后仍画出3台车'] = ($blob3.Solid -eq 3)
$shot3.Bitmap.Save((Join-Path $OutDir 'm4_fleet_final.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot3.Bitmap.Dispose()

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== M4 多机可视化与选中交互验收结果 ==='

# 空集合不算通过：判据数组为空说明脚本自身没收集到任何结果，
# 这时报 ALL PASS 是假绿，比 FAIL 更危险。
if ($results.Count -eq 0) {
    Write-Host 'FAIL: 未收集到任何判据，脚本逻辑有误'
    exit 1
}

$allOk = $true
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-30} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
