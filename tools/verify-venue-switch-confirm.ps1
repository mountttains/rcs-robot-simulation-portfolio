param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 场地切换二次确认的窗口级判据：
# - 有运行数据时选择另一场地必须弹出确认；
# - 选择“否”保持当前场地、任务和仿真时间；
# - 选择“是”重建场景，并清空任务、产能和仿真时间。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class VenueSwitchNative {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string className, string windowName);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint BM_CLICK = 0x00F5;
    public const int IDYES = 6;
    public const int IDNO = 7;
    public static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue |
    Stop-Process -Force
$proc = Start-Process `
    -FilePath $ExePath `
    -ArgumentList @('--view', 'tasks') `
    -PassThru `
    -WindowStyle Normal

function GetRoot {
    return [System.Windows.Automation.AutomationElement]::FromHandle(
        $proc.MainWindowHandle)
}

function FindElement(
    [System.Windows.Automation.ControlType]$type,
    [string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            $type),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return (GetRoot).FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
}

function InvokeButton([string]$name) {
    $button = FindElement ([System.Windows.Automation.ControlType]::Button) $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        return $false
    }

    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    return $true
}

function GetText([System.Windows.Automation.AutomationElement]$root) {
    $parts = @()
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    foreach ($item in $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)) {
        if ($item.Current.Name) {
            $parts += $item.Current.Name
        }
    }
    return ($parts -join ' | ')
}

function GetTaskCount {
    $text = GetText (GetRoot)
    $match = [regex]::Match($text, '分拣任务\s*(\d+)\s*进行中\s*/\s*(\d+)\s*总计')
    if ($match.Success) {
        return [int]$match.Groups[2].Value
    }
    return [regex]::Matches($text, 'T\d{4}\s*·').Count
}

function ClickElement([System.Windows.Automation.AutomationElement]$element) {
    $bounds = $element.Current.BoundingRectangle
    [int]$x = [int]($bounds.Width / 2)
    [int]$y = [int]($bounds.Height / 2)
    $lParam = [VenueSwitchNative]::MakeLParam($x, $y)
    [void][VenueSwitchNative]::PostMessage(
        [IntPtr]$element.Current.NativeWindowHandle,
        [VenueSwitchNative]::WM_LBUTTONDOWN,
        [IntPtr]1,
        $lParam)
    [void][VenueSwitchNative]::PostMessage(
        [IntPtr]$element.Current.NativeWindowHandle,
        [VenueSwitchNative]::WM_LBUTTONUP,
        [IntPtr]::Zero,
        $lParam)
}

function WaitForPopup([int]$timeoutMs = 5000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        $popup = [VenueSwitchNative]::GetLastActivePopup($proc.MainWindowHandle)
        if ($popup -ne [IntPtr]::Zero) {
            $title = New-Object System.Text.StringBuilder 256
            [void][VenueSwitchNative]::GetWindowText(
                $popup,
                $title,
                $title.Capacity)
            if ($title.ToString() -eq '切换场地') {
                return $popup
            }
        }
        Start-Sleep -Milliseconds 100
    }
    return [IntPtr]::Zero
}

function AnswerPopup([IntPtr]$popup, [int]$buttonId) {
    $button = [VenueSwitchNative]::GetDlgItem($popup, $buttonId)
    if ($button -eq [IntPtr]::Zero) {
        return $false
    }

    [void][VenueSwitchNative]::PostMessage(
        $button,
        [VenueSwitchNative]::BM_CLICK,
        [IntPtr]::Zero,
        [IntPtr]::Zero)
    Start-Sleep -Milliseconds 600
    return $true
}

function WaitForText([string]$pattern, [int]$timeoutMs = 5000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetText (GetRoot)) -match $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

try {
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 200
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
    }

    Start-Sleep -Milliseconds 900
    $started = InvokeButton '开始仿真'
    $created = InvokeButton '派发模拟任务'
    Start-Sleep -Milliseconds 1800
    $dirtyTaskCount = GetTaskCount

    $settingsNavigation = FindElement ([System.Windows.Automation.ControlType]::TabItem) '设置'
    if ($null -eq $settingsNavigation) {
        throw '未找到设置页导航项'
    }
    ClickElement $settingsNavigation
    $settingsVisible = WaitForText '设置即时生效 · 切换场地会重建场景并清空任务与统计' 5000

    $gatewayOption = FindElement ([System.Windows.Automation.ControlType]::RadioButton) '门字形'
    if ($null -eq $gatewayOption) {
        throw '未找到门字形场地选项'
    }

    ClickElement $gatewayOption
    $firstPopup = WaitForPopup
    $cancelAccepted = $false
    if ($firstPopup -ne [IntPtr]::Zero) {
        $cancelAccepted = AnswerPopup $firstPopup ([VenueSwitchNative]::IDNO)
    }
    $afterCancel = GetText (GetRoot)
    $afterCancelTasks = GetTaskCount
    $cancelKeptVenue = $afterCancel -match '分拣中心 · RCS 调度仿真'
    $cancelKeptRun = $afterCancel -notmatch '仿真 0\.0 s'

    $gatewayOption = FindElement ([System.Windows.Automation.ControlType]::RadioButton) '门字形'
    if ($null -eq $gatewayOption) {
        throw '取消后未找到门字形场地选项'
    }
    ClickElement $gatewayOption
    $secondPopup = WaitForPopup
    $confirmAccepted = $false
    if ($secondPopup -ne [IntPtr]::Zero) {
        $confirmAccepted = AnswerPopup $secondPopup ([VenueSwitchNative]::IDYES)
    }
    $switched = WaitForText '门字形 · RCS 调度仿真' 5000

    # 产能看板属于任务页；切回任务页后再核对场景重建后的 KPI。
    $tasksNavigation = FindElement ([System.Windows.Automation.ControlType]::TabItem) '任务'
    if ($null -eq $tasksNavigation) {
        throw '切换后未找到任务页导航项'
    }
    ClickElement $tasksNavigation
    $tasksVisibleAfter = WaitForText '仿真未运行 · 请先点击顶部' 5000
    $afterConfirm = GetText (GetRoot)
    $afterConfirmTasks = GetTaskCount
    Write-Host "[confirm] after: $afterConfirm"
    $throughputReset = $afterConfirm -match '完成 0 · 失败 0 · 取消 0'
    $simulationReset = $afterConfirm -match '仿真 0\.0 s'

    $proc.Refresh()
    $results = [ordered]@{
        '创建任务并启动仿真形成脏数据' = ($started -and $created -and $dirtyTaskCount -eq 1)
        '导航到设置页' = $settingsVisible
        '有运行数据时切换场地弹出确认' = ($firstPopup -ne [IntPtr]::Zero)
        '取消确认可点击' = $cancelAccepted
        '取消后保持当前场地' = $cancelKeptVenue
        '取消后保留任务与仿真时间' = ($afterCancelTasks -eq 1 -and $cancelKeptRun)
        '再次切换弹出确认' = ($secondPopup -ne [IntPtr]::Zero)
        '确认按钮可点击' = $confirmAccepted
        '确认后切换到门字形' = $switched
        '确认后返回任务页' = $tasksVisibleAfter
        '确认后任务清空' = ($afterConfirmTasks -eq 0)
        '确认后产能归零' = $throughputReset
        '确认后仿真时间归零' = $simulationReset
        '全程进程存活' = -not $proc.HasExited
    }
}
finally {
    if (-not $proc.HasExited) {
        Stop-Process -Id $proc.Id -Force
    }
}

Write-Host '=== 场地切换确认窗口验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }
    Write-Host ("  {0,-36} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
