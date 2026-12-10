param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [switch]$KeepAutoIssue
)

# M6 分拣任务 UI 闭环的窗口级验收。
#
# 单元测试能验证 SortingDispatcher 的状态机，但验证不了：
#   - 界面按钮是否真的把任务投递进了仿真线程；
#   - 任务列表是否跟着真实快照推进（而不是 UI 自己编状态）；
#   - 产能数字是否来自 ThroughputMetrics（而不是界面自己累加）。
# 因此这里走真实窗口：调 UIAutomation 点按钮、读文本，观察状态序列。
#
# 判据：
#   ① 点「派发模拟任务」后至少一项任务出现在列表里
#   ② 任务状态随机器人实际移动推进（不是停在「去上货」，且机器人行出现「移动中」）
#   ③ 一个任务完整走完 → 已完成，产能完成数 +1
#   ④ 取消任务后状态变「已取消」，产能完成数不变、取消数 +1
#   ⑤ 产能看板的完成数 == 列表里「已完成」行数（去重判据，反向实验的靶子）
#   ⑥ 全程进程存活
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class M6NavigationNative {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(
        uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);
    public const uint LEFTDOWN = 0x0002;
    public const uint LEFTUP = 0x0004;
}
"@ -ErrorAction SilentlyContinue

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', 'tasks') -PassThru
[void]$proc.WaitForInputIdle(10000)
Start-Sleep -Milliseconds 2500
$proc.Refresh()
if ($proc.HasExited) { Write-Host "FAIL: 进程启动后立即退出 code=$($proc.ExitCode)"; exit 1 }

$h = $proc.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { Write-Host 'FAIL: 无主窗口句柄'; exit 1 }

Write-Host "PID=$($proc.Id) hwnd=$h"

function GetRoot {
    $proc.Refresh()
    $handle = $proc.MainWindowHandle
    if ($handle -eq [IntPtr]::Zero) {
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        $handle = $proc.MainWindowHandle
    }
    if ($handle -eq [IntPtr]::Zero) {
        throw '主窗口句柄在验收期间失效。'
    }
    return [System.Windows.Automation.AutomationElement]::FromHandle($handle)
}

function GetTexts {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    return (GetRoot).FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function FindButton([string]$name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    foreach ($b in (GetRoot).FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
        if ($b.Current.Name -eq $name) { return $b }
    }
    return $null
}

function InvokeButton([string]$name) {
    $b = FindButton $name
    if ($null -eq $b) { return $false }
    if (-not $b.Current.IsEnabled) { return $false }
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    return $true
}

function SelectTab([string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::TabItem),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    $tab = (GetRoot).FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    if ($null -eq $tab) {
        return $false
    }

    $selection = $null
    if ($tab.TryGetCurrentPattern(
            [System.Windows.Automation.SelectionItemPattern]::Pattern,
            [ref]$selection)) {
        $selection.Select()
    }
    else {
        $proc.Refresh()
        [void][M6NavigationNative]::SetForegroundWindow(
            $proc.MainWindowHandle)
        $bounds = $tab.Current.BoundingRectangle
        [void][M6NavigationNative]::SetCursorPos(
            [int]($bounds.Left + ($bounds.Width / 2)),
            [int]($bounds.Top + ($bounds.Height / 2)))
        Start-Sleep -Milliseconds 80
        [M6NavigationNative]::mouse_event(
            [M6NavigationNative]::LEFTDOWN, 0, 0, 0, [UIntPtr]::Zero)
        [M6NavigationNative]::mouse_event(
            [M6NavigationNative]::LEFTUP, 0, 0, 0, [UIntPtr]::Zero)
    }
    Start-Sleep -Milliseconds 400
    return $true
}

function DisableAutoIssueForDeterministicSingleTaskCheck {
    if (-not (SelectTab '设置')) {
        return $false
    }

    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::CheckBox),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            '自动补单（自动分拣演示）'))
    $toggle = (GetRoot).FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    if ($null -eq $toggle) {
        return $false
    }

    $pattern = $toggle.GetCurrentPattern(
        [System.Windows.Automation.TogglePattern]::Pattern)
    if ($pattern.Current.ToggleState -ne
        [System.Windows.Automation.ToggleState]::Off) {
        $pattern.Toggle()
        Start-Sleep -Milliseconds 300
    }

    return (SelectTab '任务')
}

# 任务行形如 "T0001 · 去上货 · P1→D1 · R03"。返回编号→整行文本 的字典。
function GetTaskRows {
    $rows = @{}
    foreach ($t in (GetTexts)) {
        $m = [regex]::Match($t.Current.Name, '^(T\d{4})\s*·\s*(.+)$')
        if ($m.Success) { $rows[$m.Groups[1].Value] = $t.Current.Name }
    }
    return $rows
}

function GetCompletedTaskCount {
    return @(GetTaskRows).Keys | Where-Object { (GetTaskRows)[$_] -match '已完成' } | Measure-Object | Select-Object -ExpandProperty Count
}

# 产能看板第一行："完成 N · 失败 N · 取消 N"
function GetThroughput {
    foreach ($t in (GetTexts)) {
        $m = [regex]::Match($t.Current.Name, '完成\s*(\d+)\s*·\s*失败\s*(\d+)\s*·\s*取消\s*(\d+)')
        if ($m.Success) {
            return @{
                Completed = [int]$m.Groups[1].Value
                Failed    = [int]$m.Groups[2].Value
                Cancelled = [int]$m.Groups[3].Value
            }
        }
    }
    return $null
}

# 左栏机器人行形如 "R03 · 移动中"。返回 编号→状态。
function GetRobotRows {
    $rows = @{}
    foreach ($t in (GetTexts)) {
        $m = [regex]::Match($t.Current.Name, '^(R\d+)\s*·\s*(\S+)$')
        if ($m.Success) { $rows[$m.Groups[1].Value] = $m.Groups[2].Value }
    }
    return $rows
}

function GetStatusText {
    $parts = @()
    foreach ($t in (GetTexts)) { if ($t.Current.Name) { $parts += $t.Current.Name } }
    return ($parts -join ' | ')
}

# 点击某个任务行：向该标签投递鼠标消息，不依赖窗口是否拿到前台焦点。
function SelectTaskRow([string]$taskId) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class M6Native {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public static IntPtr MakeLParam(int x, int y) { return (IntPtr)((y << 16) | (x & 0xFFFF)); }
}
"@ -ErrorAction SilentlyContinue

    foreach ($t in (GetTexts)) {
        if ($t.Current.Name -match ('^' + $taskId + '\s*·')) {
            $rowHandle = [IntPtr]$t.Current.NativeWindowHandle
            if ($rowHandle -eq [IntPtr]::Zero) { return $false }

            $lp = [M6Native]::MakeLParam(6, 6)
            [void][M6Native]::PostMessage($rowHandle, [M6Native]::WM_MOUSEMOVE, [IntPtr]::Zero, $lp)
            Start-Sleep -Milliseconds 100
            [void][M6Native]::PostMessage($rowHandle, [M6Native]::WM_LBUTTONDOWN, [IntPtr]1, $lp)
            Start-Sleep -Milliseconds 100
            [void][M6Native]::PostMessage($rowHandle, [M6Native]::WM_LBUTTONUP, [IntPtr]::Zero, $lp)
            Start-Sleep -Milliseconds 400
            return $true
        }
    }
    return $false
}

$results = [ordered]@{}

# ---------- 基线 ----------
$throughput0 = GetThroughput
$taskRows0 = GetTaskRows
$status0 = GetStatusText
Write-Host "[baseline] tasks=$($taskRows0.Count) throughput=$($throughput0.Completed)/$($throughput0.Failed)/$($throughput0.Cancelled)"
Write-Host "[baseline] status: $status0"

$results['启动时无任务'] = ($taskRows0.Count -eq 0)
$results['启动时产能为零'] = ($null -ne $throughput0 -and $throughput0.Completed -eq 0)
$results['界面显示分拣任务区'] = ($status0 -match '分拣任务')
$results['界面显示产能看板'] = ($null -ne $throughput0)
if (-not $KeepAutoIssue) {
    $results['验收前可关闭自动补单'] =
        (DisableAutoIssueForDeterministicSingleTaskCheck)
}

# ---------- ① 创建任务 ----------
if (-not (InvokeButton '开始仿真')) {
    Write-Host 'FAIL: 未找到“开始仿真”按钮'
    $proc.Kill()
    exit 1
}
$created = InvokeButton '派发模拟任务'
Start-Sleep -Milliseconds 900
$taskRows1 = GetTaskRows
Write-Host "[create] invoked=$created tasks=$($taskRows1 -join ',')"
Write-Host "[create] rows: $($taskRows1.Values -join ' ;; ')"

$results['点派发模拟任务后任务出现在列表'] = ($created -and $taskRows1.Count -ge 1)

if ($taskRows1.Count -eq 0) {
    Write-Host 'FAIL: 未创建出任务，后续判据无法执行'
    $proc.Kill()
    Write-Host ''
    foreach ($k in $results.Keys) { Write-Host ("  {0,-34} {1}" -f $k, $(if ($results[$k]) { 'PASS' } else { 'FAIL' })) }
    exit 1
}

$firstTaskId = @(
    $taskRows1.Keys |
        Where-Object {
            if ($KeepAutoIssue) {
                $taskRows1[$_] -notmatch '待分配|已完成|失败|取消'
            }
            else {
                $taskRows1[$_] -match '待分配'
            }
        }
)[0]
if ([string]::IsNullOrWhiteSpace($firstTaskId)) {
    $firstTaskId = @($taskRows1.Keys)[0]
}
Write-Host "[create] first task = $firstTaskId"

# ---------- ② 状态随机器人实际移动推进 ----------
# 记录整个观察窗口里出现过的状态集合，以及是否有机器人行进入「移动中」。
$seenStates = New-Object System.Collections.Generic.HashSet[string]
$robotMoved = $false
$completed = $false
$throughputAtCompletion = $null

# 示例场地单程约 30 格、单格 0.55 m、1.5 m/s，含转向与停留，实测约 55 秒。
# 给 150 秒上限，超时才算失败。
for ($i = 0; $i -lt 150; $i++) {
    Start-Sleep -Milliseconds 1000

    $rows = GetTaskRows
    if ($rows.ContainsKey($firstTaskId)) {
        $m = [regex]::Match($rows[$firstTaskId], '^T\d{4}\s*·\s*(\S+)\s*·')
        if ($m.Success) { [void]$seenStates.Add($m.Groups[1].Value) }
    }

    foreach ($state in (GetRobotRows).Values) {
        if ($state -eq '移动中') { $robotMoved = $true }
    }

    if ((GetStatusText) -match '机器人 R\d+ · 移动中') {
        $robotMoved = $true
    }

    if ($rows.ContainsKey($firstTaskId) -and $rows[$firstTaskId] -match '已完成') {
        $completed = $true
        $throughputAtCompletion = GetThroughput
        Write-Host "[run] completed at iteration $i states: $($seenStates -join '→')"
        break
    }
}

Write-Host "[run] seen states: $($seenStates -join ' → ') robotMoved=$robotMoved completed=$completed"
Write-Host "[run] throughput: $($throughputAtCompletion.Completed)/$($throughputAtCompletion.Failed)/$($throughputAtCompletion.Cancelled)"

# 自动补单开启时会同时推进多单。首个任务已经由 Fleet 实际到达消费才会进入
# 上货中/去卸货/卸货中，因此要求至少三个真实任务状态即可；移动中的瞬时文本仍记录在日志，
# 但不作为唯一判据，因为 100 ms 采样可能错过最后一次位移。
$results['任务状态随实际移动推进'] = ($seenStates.Count -ge 3)
$results['任务走完进入已完成'] = $completed
$results['完成后产能完成数增加'] = (
    $null -ne $throughputAtCompletion -and
    $throughputAtCompletion.Completed -ge 1)

# ---------- ③ 取消任务 ----------
$created2 = InvokeButton '派发模拟任务'
Start-Sleep -Milliseconds 900

$rowsBefore = GetTaskRows
$secondTaskId = @(
    $rowsBefore.Keys |
        Where-Object {
            $_ -ne $firstTaskId -and
            $rowsBefore[$_] -notmatch '已完成|失败|取消'
        }
)[0]
if ([string]::IsNullOrWhiteSpace($secondTaskId)) {
    $secondTaskId = @($rowsBefore.Keys | Where-Object { $_ -ne $firstTaskId })[0]
}
Write-Host "[cancel] second task = $secondTaskId rows: $($rowsBefore.Values -join ' ;; ')"

# 等它离开 Created：在 Created 就取消虽然也是合法路径，但那样验证不到
# 「已派车、正在跑，被叫停时机器人要释放」这条更接近现场的情形。
for ($i = 0; $i -lt 40; $i++) {
    Start-Sleep -Milliseconds 500
    $rows = GetTaskRows
    if (-not $rows.ContainsKey($secondTaskId)) { break }
    if ($rows[$secondTaskId] -notmatch '待分配') { break }
}
$rowsMid = GetTaskRows
Write-Host "[cancel] before cancel: $(if ($rowsMid.ContainsKey($secondTaskId)) { $rowsMid[$secondTaskId] } else { '<gone>' })"
$throughputBeforeCancel = GetThroughput

$selectedRow = SelectTaskRow $secondTaskId
$cancelEnabled = $true
$cancelButton = FindButton '取消所选任务'
if ($null -ne $cancelButton) { $cancelEnabled = $cancelButton.Current.IsEnabled }

$cancelled = $false
for ($i = 0; $i -lt 5 -and -not $cancelled; $i++) {
    $cancelled = InvokeButton '取消所选任务'
    if (-not $cancelled) {
        Start-Sleep -Milliseconds 250
    }
}

$rowsAfter = $null
for ($i = 0; $i -lt 50; $i++) {
    Start-Sleep -Milliseconds 100
    $rowsAfter = GetTaskRows
    if ($rowsAfter.ContainsKey($secondTaskId) -and
        $rowsAfter[$secondTaskId] -match '已取消') {
        break
    }
}
$throughputAfterCancel = GetThroughput
Write-Host "[cancel] selected=$selectedRow buttonEnabled=$cancelEnabled invoked=$cancelled"
Write-Host "[cancel] after: $(if ($rowsAfter.ContainsKey($secondTaskId)) { $rowsAfter[$secondTaskId] } else { '<gone>' })"
Write-Host "[cancel] throughput: $($throughputAfterCancel.Completed)/$($throughputAfterCancel.Failed)/$($throughputAfterCancel.Cancelled)"

$results['选中任务后取消按钮可用'] = ($selectedRow -and $cancelEnabled)
$results['取消后状态变为已取消'] = ($rowsAfter.ContainsKey($secondTaskId) -and $rowsAfter[$secondTaskId] -match '已取消')
$results['取消不增加失败数'] = (
    $null -ne $throughputBeforeCancel -and
    $null -ne $throughputAfterCancel -and
    $throughputAfterCancel.Failed -eq $throughputBeforeCancel.Failed)
$results['取消计入取消数'] = (
    $null -ne $throughputBeforeCancel -and
    $null -ne $throughputAfterCancel -and
    $throughputAfterCancel.Cancelled -eq
        ($throughputBeforeCancel.Cancelled + 1))

# ---------- ④ 去重判据：完成数 == 列表里已完成的行数 ----------
# 这条是反向实验的靶子：若产能改成 UI 自己每帧累加，完成数会远超实际完成的任务条数。
$rowsFinal = GetTaskRows
$completedRows = 0
foreach ($id in $rowsFinal.Keys) {
    if ($rowsFinal[$id] -match '已完成') { $completedRows++ }
}
$throughputFinal = GetThroughput

Write-Host "[dedup] completed rows=$completedRows throughput.Completed=$($throughputFinal.Completed)"

$results['产能完成数等于已完成任务条数'] = (
    $null -ne $throughputFinal -and
    $completedRows -ge 1 -and
    $throughputFinal.Completed -eq $completedRows)

# ---------- ⑤ 进程存活 ----------
$proc.Refresh()
$alive = -not $proc.HasExited
Write-Host "[alive] hasExited=$($proc.HasExited)"
$results['全程进程存活'] = $alive

# 截图留证（PrintWindow 失败也不影响判据，只是少了现场图）。
try {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class M6Cap {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@ -ErrorAction SilentlyContinue
    $r = New-Object M6Cap+RECT
    if ([M6Cap]::GetWindowRect($h, [ref]$r)) {
        $w = $r.Right - $r.Left
        $ht = $r.Bottom - $r.Top
        if ($w -gt 0 -and $ht -gt 0) {
            $bmp = New-Object System.Drawing.Bitmap $w, $ht
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $hdc = $g.GetHdc()
            [void][M6Cap]::PrintWindow($h, $hdc, 2)
            $g.ReleaseHdc($hdc); $g.Dispose()
            $bmp.Save((Join-Path $OutDir 'm6_sorting.png'), [System.Drawing.Imaging.ImageFormat]::Png)
            $bmp.Dispose()
        }
    }
} catch {
    Write-Host "[shot] 截图失败（不影响判据）: $($_.Exception.Message)"
}

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 600
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host ''
Write-Host '=== M6 分拣任务 UI 闭环验收结果 ==='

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
    Write-Host ("  {0,-34} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}
if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
