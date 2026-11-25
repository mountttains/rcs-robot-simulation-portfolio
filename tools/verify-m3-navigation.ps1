param(
    [string]$ExePath,
    [string]$OutDir
)

# 课题 5/6 界面验收：点击地图设目的地 → 规划 → 沿路径到达 → 回到 Idle。
#
# 走的是真实输入路径：向画布投递鼠标消息，由生产代码完成命中测试、规划与执行。
# 判据来自设计方案 6.3/6.4 与里程碑 M3：
#   ① 点击非障碍格后出现路径高亮（绿色路径像素数显著增加）
#   ② 机器人沿路径移动到点击位置附近
#   ③ 到达后状态回到空闲
#   ④ 点击障碍格不产生路径且给出提示
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class NavNative {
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
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_RBUTTONUP = 0x0205;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;

    /// <summary>把客户区坐标打包成 lParam。</summary>
    public static IntPtr MakeLParam(int x, int y) {
        return (IntPtr)((y << 16) | (x & 0xFFFF));
    }
}
"@
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

[void][NavNative]::SetProcessDPIAware()

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 2000
$proc.Refresh()
$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }

$scale = [NavNative]::GetDpiForWindow($h) / 96.0
Write-Host "PID=$($proc.Id) hwnd=$h dpi scale=$scale"

[void][NavNative]::ShowWindow($h, 9)
[void][NavNative]::MoveWindow($h, 40, 40, [int](1500 * $scale), [int](950 * $scale), $true)
[void][NavNative]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 1800

$winRect = New-Object NavNative+RECT
[void][NavNative]::GetWindowRect($h, [ref]$winRect)
$winW = $winRect.Right - $winRect.Left
$winH = $winRect.Bottom - $winRect.Top

# 定位画布：面积最大的非状态栏子窗口。
$canvasHandle = [IntPtr]::Zero
$canvasArea = 0
$canvasRect = $null
$enumCb = [NavNative+EnumProc]{
    param($hWnd, $lParam)
    $sb = New-Object System.Text.StringBuilder 256
    [void][NavNative]::GetClassName($hWnd, $sb, 256)
    if ($sb.ToString() -match 'statusbar') { return $true }
    $r = New-Object NavNative+RECT
    if ([NavNative]::GetWindowRect($hWnd, [ref]$r)) {
        $area = ($r.Right - $r.Left) * ($r.Bottom - $r.Top)
        if ($area -gt $script:canvasArea) {
            $script:canvasArea = $area
            $script:canvasHandle = $hWnd
            $script:canvasRect = $r
        }
    }
    return $true
}
[void][NavNative]::EnumChildWindows($h, $enumCb, [IntPtr]::Zero)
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
    $ok = [NavNative]::PrintWindow($h, $hdc, 2)
    $g.ReleaseHdc($hdc); $g.Dispose()
    return @{ Bitmap = $bmp; Ok = $ok }
}

# 路径色 RGB(24,160,88)；障碍色 RGB(96,104,116) 的斜纹是 RGB(70,78,90)。
function CountColor($bmp, $r0, $g0, $b0, $tol) {
    $count = 0
    for ($y = 0; $y -lt $bmp.Height; $y += 2) {
        for ($x = 0; $x -lt $bmp.Width; $x += 2) {
            $c = $bmp.GetPixel($x, $y)
            if ([Math]::Abs($c.R - $r0) -le $tol -and [Math]::Abs($c.G - $g0) -le $tol -and [Math]::Abs($c.B - $b0) -le $tol) {
                $count++
            }
        }
    }
    return $count
}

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

function GetRobotCell($status) {
    $m = [regex]::Match($status, '格\((\d+),\s*(\d+)\)')
    if (-not $m.Success) { return $null }
    return @{ Row = [int]$m.Groups[1].Value; Column = [int]$m.Groups[2].Value }
}

function GetRobotState($status) {
    $m = [regex]::Match($status, '机器人\s*\S+\s*·\s*(\S+)')
    if (-not $m.Success) { return '' }
    return $m.Groups[1].Value
}

# 点击画布客户区坐标（相对画布左上角）。
function ClickCanvas([int]$cx, [int]$cy) {
    $lp = [NavNative]::MakeLParam($cx, $cy)
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 120
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
    Start-Sleep -Milliseconds 120
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 300
}

# 右键取消：与左键点击走同一条生产消息路径（OnMouseDown → CancelRequested）。
function RightClickCanvas([int]$cx, [int]$cy) {
    $lp = [NavNative]::MakeLParam($cx, $cy)
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 120
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_RBUTTONDOWN, [IntPtr]2, $lp)
    Start-Sleep -Milliseconds 120
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_RBUTTONUP, [IntPtr]::Zero, $lp)
    Start-Sleep -Milliseconds 400
}

# 向画布投递按键。Esc 在 WinForms 里默认被 ProcessDialogKey 拦走，
# 产品侧已把 Escape 声明为输入键（IsInputKey），这里投递的是同一套消息。
function PressKey([int]$virtualKey) {
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_KEYDOWN, [IntPtr]$virtualKey, [IntPtr]0)
    Start-Sleep -Milliseconds 120
    [void][NavNative]::PostMessage($canvasHandle, [NavNative]::WM_KEYUP, [IntPtr]$virtualKey, [IntPtr]0)
    Start-Sleep -Milliseconds 400
}

# 先探明地图在画布中的实际范围：扫一条水平线和一条垂直线，
# 找出状态栏能给出有效网格坐标的像素区间。地图用 FitToView 自适应，
# 缩放与留边由视口决定，脚本自己按画布尺寸推算必然与产品实现分叉。
$hoverProbe = @()
for ($i = 0; $i -le 40; $i++) {
    $px = [int]($canvasW * $i / 40.0)
    [void][NavNative]::SetCursorPos($canvasOriginX + $px, $canvasOriginY + [int]($canvasH / 2))
    Start-Sleep -Milliseconds 50
    $s = GetStatusText $h
    $m = [regex]::Match($s, '网格\s*\((\d+),\s*(\d+)\)')
    if ($m.Success) {
        $hoverProbe += [pscustomobject]@{ X = $px; Row = [int]$m.Groups[1].Value; Col = [int]$m.Groups[2].Value }
    }
}
if ($hoverProbe.Count -eq 0) {
    Write-Host 'FAIL: 悬停命中测试无响应，无法定位地图范围'
    Write-Host ("status sample: " + (GetStatusText $h))
    $proc.Kill()
    exit 1
}
Write-Host "[probe] hit $($hoverProbe.Count)/41 sample points horizontally; x from $($hoverProbe[0].X) to $($hoverProbe[-1].X)"

# 用命中结果反推每格的像素宽度：相邻采样点的列号差与像素差之比。
$hitWidth = ($hoverProbe[-1].X - $hoverProbe[0].X)
$hitCols = [Math]::Abs($hoverProbe[-1].Col - $hoverProbe[0].Col)
if ($hitCols -lt 1) {
    Write-Host 'FAIL: 水平探测跨度过小'
    $proc.Kill()
    exit 1
}
Write-Host "[probe] pixel-per-column = $([Math]::Round($hitWidth / $hitCols, 2))"

# 判据收集容器。必须在写入任何一项之前声明，
# 否则所有 $results[...] 都会静默失败，最后的汇总变成空集合、无条件 ALL PASS。
$results = [ordered]@{}

# ---------- 基线 ----------
$shot0 = Capture
$bmp0 = $shot0.Bitmap
$pathPixels0 = CountColor $bmp0 24 160 88 18
$obstaclePixels0 = CountColor $bmp0 96 104 116 10
$status0 = GetStatusText $h
$cell0 = GetRobotCell $status0
Write-Host "[baseline] pathPixels=$pathPixels0 obstaclePixels=$obstaclePixels0 cell=$($cell0.Row),$($cell0.Column)"
Write-Host "[baseline] status: $status0"
$results['默认地图含障碍'] = ($obstaclePixels0 -gt 100)
$results['机器人初始不在障碍上'] = ($null -ne $cell0)

# ---------- 点击设目的地 ----------
# 地图 30x30，画布内地图居中。点击画布右下方，落在墙的另一侧，
# 这样路径必须绕过缺口，能同时验证「规划」与「绕行」。
$targetX = [int]($canvasW * 0.70)
$targetY = [int]($canvasH * 0.30)
ClickCanvas $targetX $targetY
Start-Sleep -Milliseconds 900

$shot1 = Capture
$bmp1 = $shot1.Bitmap
$pathPixels1 = CountColor $bmp1 24 160 88 18
$status1 = GetStatusText $h
Write-Host "[after click] pathPixels=$pathPixels1"
Write-Host "[after click] status: $status1"
$results['点击后出现路径高亮'] = ($pathPixels1 -gt ($pathPixels0 + 30))

# 模式必须随任务切换：设目的地后应显示 AUTO。
# 旧实现把 "MANUAL" 写成常量，机器人已在自动行驶却仍显示手动，与事实不符。
$results['规划后模式变为AUTO'] = ($status1 -match 'AUTO')

# 等待走完。路径最长约 60 格，单格 0.55m / 1.5m/s 约 0.37s，留足余量。
$movedDuringRun = $false
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 500
    $s = GetStatusText $h
    if ((GetRobotState $s) -eq '移动中') { $movedDuringRun = $true }
    if ((GetRobotState $s) -eq '空闲' -and $movedDuringRun) { break }
}
Start-Sleep -Milliseconds 600

$shot2 = Capture
$bmp2 = $shot2.Bitmap
$status2 = GetStatusText $h
$cell2 = GetRobotCell $status2
Write-Host "[after run] status: $status2"
$warn = Get-ChildItem $OutDir -Filter 'nav_*' -ErrorAction SilentlyContinue
$results['点击后机器人开始移动'] = $movedDuringRun
$results['到达后状态回到空闲'] = ((GetRobotState $status2) -eq '空闲')
$results['到达后模式回到MANUAL'] = ($status2 -match 'MANUAL')
$changedCell = ($null -ne $cell0) -and ($null -ne $cell2) -and
    (($cell0.Row -ne $cell2.Row) -or ($cell0.Column -ne $cell2.Column))
$results['机器人位置发生变化'] = $changedCell
Write-Host "[after run] cell $($cell0.Row),$($cell0.Column) -> $($cell2.Row),$($cell2.Column)"

$shot0.Bitmap.Save((Join-Path $OutDir 'nav_baseline.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot1.Bitmap.Save((Join-Path $OutDir 'nav_planned.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$shot2.Bitmap.Save((Join-Path $OutDir 'nav_arrived.png'), [System.Drawing.Imaging.ImageFormat]::Png)

$bmp0.Dispose(); $bmp1.Dispose(); $bmp2.Dispose()

# ---------- 取消目的地：右键清标记 ----------
# 这条用例针对「误触设了目的地」：设完立刻右键，路径高亮与目的地标记都必须消失。
# 用像素判据而不是读事件流：事件流是自绘控件，文本不在 UIA 树里。
#
# 目标点要和上一段区分开：机器人此刻正停在刚才那个目的地上，
# 再点同一格会规划出「单格路径」，路径像素太少，判据就变成在测阈值而不是测行为。
$cancelX = [int]($canvasW * 0.25)
$cancelY = [int]($canvasH * 0.75)
ClickCanvas $cancelX $cancelY
Start-Sleep -Milliseconds 900
$pathBeforeCancel = CountColor (Capture).Bitmap 24 160 88 18
Write-Host "[cancel] pathPixels after click=$pathBeforeCancel"

RightClickCanvas $cancelX $cancelY
Start-Sleep -Milliseconds 300

$shotCancel = Capture
$pathAfterCancel = CountColor $shotCancel.Bitmap 24 160 88 18
$statusAfterCancel = GetStatusText $h
Write-Host "[cancel] pathPixels after right-click=$pathAfterCancel status: $statusAfterCancel"

$results['右键取消前确有路径高亮'] = ($pathBeforeCancel -gt 30)
$results['右键取消后路径高亮清空'] = ($pathAfterCancel -lt 30)

# 取消同时要停运动：不清命令队列里的路线，机器人会继续跑到已取消的目的地。
$stateAfterCancel = GetRobotState $statusAfterCancel
$results['右键取消后机器人不再移动'] = ($stateAfterCancel -ne '移动中')
$shotCancel.Bitmap.Dispose()

# ---------- 取消目的地：Esc 也能取消 ----------
# 再换一个落点，理由同上：不能复用刚被取消过的那一格。
$escX = [int]($canvasW * 0.75)
$escY = [int]($canvasH * 0.75)
ClickCanvas $escX $escY
Start-Sleep -Milliseconds 900
$pathBeforeEsc = CountColor (Capture).Bitmap 24 160 88 18

PressKey 0x1B   # VK_ESCAPE
Start-Sleep -Milliseconds 300

$shotEsc = Capture
$pathAfterEsc = CountColor $shotEsc.Bitmap 24 160 88 18
$statusAfterEsc = GetStatusText $h
Write-Host "[cancel esc] pathPixels before=$pathBeforeEsc after=$pathAfterEsc status: $statusAfterEsc"

$results['Esc取消后路径高亮清空'] = ($pathAfterEsc -lt 30)
$results['Esc取消后机器人不再移动'] = ((GetRobotState $statusAfterEsc) -ne '移动中')
$shotEsc.Bitmap.Dispose()

# ---------- 点击障碍格被拒绝 ----------
# 墙在第 15 行（缺口在第 9 列）。
#
# 这里不能自己按画布尺寸推算格中心：地图用 FitToView 自适应，缩放与留边都由视口决定，
# 脚本再算一遍必然与产品实现分叉。改用产品自己的命中测试通道——
# 先把鼠标移到候选点，再从状态栏读出光标所在格；确认是障碍格后再点。
# 这样脚本校验的是「点到障碍格会怎样」，而不是「我以为点到的是障碍格」。
$obstacleFound = $false
$obstacleX = 0
$obstacleY = 0

# 按实测的每列像素宽与每行像素高逐格扫，扫描步长取半个格宽，
# 保证不会像粗网格那样「跳过一个格子」而漏掉目标行。
$pxPerCol = $hitWidth / $hitCols
$pxPerRow = $pxPerCol

$scanY = $canvasOriginY + [int]($canvasH / 2)
for ($k = 0; $k -le 60 -and -not $obstacleFound; $k++) {
    $py = $scanY - [int]($pxPerRow * 12) + [int]($pxPerRow * $k / 2)
    if ($py -lt $canvasOriginY + 4 -or $py -gt $canvasOriginY + $canvasH - 4) { continue }

    for ($j = 0; $j -le 60 -and -not $obstacleFound; $j++) {
        $px = $canvasOriginX + [int]($pxPerCol * 2) + [int]($pxPerCol * $j / 2)
        if ($px -lt $canvasOriginX + 4 -or $px -gt $canvasOriginX + $canvasW - 4) { continue }

        [void][NavNative]::SetCursorPos($px, $py)
        Start-Sleep -Milliseconds 30

        $s = GetStatusText $h
        $m = [regex]::Match($s, '网格\s*\((\d+),\s*(\d+)\)')
        if (-not $m.Success) { continue }

        $row = [int]$m.Groups[1].Value
        $col = [int]$m.Groups[2].Value

        # 默认地图的墙在第 15 行、缺口在第 9 列，其余列都是障碍。
        if ($row -eq 15 -and $col -ne 9) {
            $obstacleX = $px - $canvasOriginX
            $obstacleY = $py - $canvasOriginY
            $obstacleFound = $true
            Write-Host "[obstacle click] located obstacle cell ($row,$col) at canvas ($obstacleX,$obstacleY)"
        }
    }
}

if (-not $obstacleFound) {
    Write-Host 'FAIL: 未能在画布上定位到障碍格'
    $proc.Kill()
    exit 1
}

ClickCanvas $obstacleX $obstacleY
Start-Sleep -Milliseconds 800
$statusAfterObstacle = GetStatusText $h
Write-Host "[obstacle click] status: $statusAfterObstacle"

# 事件流是自绘控件，其文本不在 UI Automation 树里，无法从状态栏读到。
# 因此改用像素判据：点击障碍格不应产生新的路径高亮，且机器人状态仍是空闲。
$shot3 = Capture
$pathPixels3 = CountColor $shot3.Bitmap 24 160 88 18
$stateAfterObstacle = GetRobotState $statusAfterObstacle
Write-Host "[obstacle click] pathPixels=$pathPixels3 state=$stateAfterObstacle"

# 点击前已到达目的地、路径标记已清除，因此此处路径像素应回落到接近 0。
$results['点击障碍格不产生路径'] = ($pathPixels3 -lt 30)
$results['点击障碍格机器人保持空闲'] = ($stateAfterObstacle -eq '空闲')
$shot3.Bitmap.Dispose()

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== 课题 5/6 界面验收结果 ==='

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
    Write-Host ("  {0,-26} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
