param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# VIEW v0.1 固定回归：
# - 20/30 车时，车辆列表可用鼠标滚轮和垂直滚动条到达最后一行；
# - 仿真运行、列表持续刷新时，底部滚动位置不会被重新布局弹回顶部。
#
# 本脚本只启动两个固定窗口实例（20 车、30 车），不覆盖 DPI、分辨率矩阵。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class ViewSidePanelScrollNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SCROLLINFO
    {
        public uint cbSize;
        public uint fMask;
        public int nMin;
        public int nMax;
        public uint nPage;
        public int nPos;
        public int nTrackPos;
    }

    [DllImport("user32.dll")]
    public static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);

    [DllImport("user32.dll")]
    public static extern bool GetScrollInfo(IntPtr hWnd, int bar, ref SCROLLINFO info);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(
        IntPtr hWnd,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

    public const int SB_VERT = 1;
    public const uint SIF_ALL = 0x17;
    public const uint WM_VSCROLL = 0x0115;
    public const uint WM_MOUSEWHEEL = 0x020A;
    public const int SB_TOP = 6;
    public const int SB_BOTTOM = 7;

    public static IntPtr MakeScrollCommand(int command)
    {
        return new IntPtr(command & 0xFFFF);
    }

    public static int ScrollInfoSize()
    {
        return Marshal.SizeOf(typeof(SCROLLINFO));
    }

    public static IntPtr MakeWheelWParam(int delta)
    {
        return new IntPtr(((long)delta) << 16);
    }

    public static IntPtr MakeMouseLParam(int x, int y)
    {
        return new IntPtr(((y & 0xFFFF) << 16) | (x & 0xFFFF));
    }
}
"@

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

function Stop-App([System.Diagnostics.Process]$process) {
    if ($null -eq $process -or $process.HasExited) {
        return
    }

    $process.CloseMainWindow() | Out-Null
    if ($process.WaitForExit(2000)) {
        return
    }

    $process.Kill()
    $process.WaitForExit(2000) | Out-Null
}

function Wait-MainWindow([System.Diagnostics.Process]$process) {
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 150
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            return
        }
    }

    throw '主窗口未出现；这是进程启动基础设施失败'
}

function Find-Element(
    [System.Windows.Automation.AutomationElement]$root,
    [System.Windows.Automation.ControlType]$type,
    [string]$name
) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            $type),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
}

function Find-RuleElement(
    [System.Windows.Automation.AutomationElement]$root,
    [System.Windows.Automation.ControlType]$type,
    [string]$namePattern
) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        $type)
    foreach ($element in $root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            $condition)) {
        if ($element.Current.Name -match $namePattern) {
            return $element
        }
    }

    return $null
}

function Get-AccessibleText(
    [System.Windows.Automation.AutomationElement]$root
) {
    $parts = [System.Collections.Generic.List[string]]::new()
    foreach ($element in $root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($element.Current.Name) {
            $parts.Add($element.Current.Name)
        }
    }

    return ($parts -join ' | ')
}

function Wait-Text(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$pattern,
    [int]$timeoutMs = 8000
) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((Get-AccessibleText $root) -match $pattern) {
            return $true
        }

        Start-Sleep -Milliseconds 100
    }

    return $false
}

function Invoke-Button(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name
) {
    $button = Find-Element `
        $root `
        ([System.Windows.Automation.ControlType]::Button) `
        $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        return $false
    }

    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    return $true
}

function Set-RobotCount(
    [System.Windows.Automation.AutomationElement]$root,
    [int]$count
) {
    $field = Find-Element `
        $root `
        ([System.Windows.Automation.ControlType]::Edit) `
        '车辆数量输入'
    if ($null -eq $field) {
        return $false
    }

    $valuePattern = $field.GetCurrentPattern(
        [System.Windows.Automation.ValuePattern]::Pattern)
    $field.SetFocus()
    $valuePattern.SetValue($count.ToString())
    Start-Sleep -Milliseconds 150

    $enter = [IntPtr]0x0D
    [void][ViewSidePanelScrollNative]::PostMessage(
        [IntPtr]$field.Current.NativeWindowHandle,
        0x0100,
        $enter,
        [IntPtr]::Zero)
    [void][ViewSidePanelScrollNative]::PostMessage(
        [IntPtr]$field.Current.NativeWindowHandle,
        0x0101,
        $enter,
        [IntPtr]::Zero)
    return $true
}

function Get-VerticalScrollInfo(
    [System.Windows.Automation.AutomationElement]$scrollHost
) {
    $info = [ViewSidePanelScrollNative+SCROLLINFO]::new()
    $info.cbSize = [ViewSidePanelScrollNative]::ScrollInfoSize()
    $info.fMask = [ViewSidePanelScrollNative]::SIF_ALL
    $ok = [ViewSidePanelScrollNative]::GetScrollInfo(
        [IntPtr]$scrollHost.Current.NativeWindowHandle,
        [ViewSidePanelScrollNative]::SB_VERT,
        [ref]$info)
    if (-not $ok) {
        return $null
    }

    return $info
}

function Test-ScrollAtTop(
    [ViewSidePanelScrollNative+SCROLLINFO]$info
) {
    return $null -ne $info -and $info.nPos -le 1
}

function Test-ScrollAtBottom(
    [ViewSidePanelScrollNative+SCROLLINFO]$info
) {
    if ($null -eq $info -or $info.nPage -le 0) {
        return $false
    }

    $lastPosition = [Math]::Max(0, $info.nMax - [int]$info.nPage + 1)
    return $info.nPos -ge ($lastPosition - 1)
}

function Find-RobotRow(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$robotId
) {
    return Find-RuleElement `
        $root `
        ([System.Windows.Automation.ControlType]::Text) `
        "^$robotId\s*·"
}

function Test-RobotRowReachable(
    [System.Windows.Automation.AutomationElement]$root,
    [System.Windows.Automation.AutomationElement]$scrollHost,
    [string]$robotId
) {
    $row = Find-RobotRow $root $robotId
    if ($null -eq $row -or $row.Current.IsOffscreen) {
        return $false
    }

    $rowRect = $row.Current.BoundingRectangle
    $hostRect = $scrollHost.Current.BoundingRectangle
    return (
        $rowRect.Height -gt 0 -and
        $rowRect.Top -ge ($hostRect.Top - 1) -and
        $rowRect.Bottom -le ($hostRect.Bottom + 1))
}

function Send-VerticalScroll(
    [System.Windows.Automation.AutomationElement]$scrollHost,
    [int]$command
) {
    [void][ViewSidePanelScrollNative]::PostMessage(
        [IntPtr]$scrollHost.Current.NativeWindowHandle,
        [ViewSidePanelScrollNative]::WM_VSCROLL,
        [ViewSidePanelScrollNative]::MakeScrollCommand($command),
        [IntPtr]::Zero)
}

function Send-WheelDown(
    [System.Windows.Automation.AutomationElement]$scrollHost
) {
    $hostRect = $scrollHost.Current.BoundingRectangle
    $point = [ViewSidePanelScrollNative+POINT]::new()
    $point.X = [int]($hostRect.Width / 2)
    $point.Y = [int]($hostRect.Height / 2)
    [void][ViewSidePanelScrollNative]::ClientToScreen(
        [IntPtr]$scrollHost.Current.NativeWindowHandle,
        [ref]$point)

    [void][ViewSidePanelScrollNative]::PostMessage(
        [IntPtr]$scrollHost.Current.NativeWindowHandle,
        [ViewSidePanelScrollNative]::WM_MOUSEWHEEL,
        [ViewSidePanelScrollNative]::MakeWheelWParam(-120),
        [ViewSidePanelScrollNative]::MakeMouseLParam($point.X, $point.Y))
}

function Wait-For(
    [scriptblock]$condition,
    [int]$timeoutMs = 3000
) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if (& $condition) {
            return $true
        }

        Start-Sleep -Milliseconds 100
    }

    return $false
}

function Add-Result(
    [System.Collections.Specialized.OrderedDictionary]$results,
    [string]$name,
    [bool]$passed,
    [string]$detail
) {
    $results[$name] = [pscustomobject]@{
        Passed = $passed
        Detail = $detail
    }
}

function Run-FleetCase(
    [int]$count,
    [System.Collections.Specialized.OrderedDictionary]$results
) {
    $robotId = 'R{0:D2}' -f $count
    $process = $null
    try {
        $process = Start-Process `
            -FilePath $ExePath `
            -ArgumentList @('--view', 'settings') `
            -PassThru `
            -WindowStyle Normal
        Wait-MainWindow $process
        Start-Sleep -Milliseconds 700

        $root = [System.Windows.Automation.AutomationElement]::FromHandle(
            $process.MainWindowHandle)
        $countApplied = Set-RobotCount $root $count
        $settingsReady = $countApplied -and (
            Wait-Text $root "当前操作车辆：$robotId" 10000)
        Add-Result `
            $results `
            "$count 车准备" `
            $settingsReady `
            "settings=$countApplied; expected=$robotId"

        if (-not $settingsReady) {
            return
        }

        $openedMonitor = Invoke-Button `
            $root `
            '前往监控页选择当前操作车辆'
        $monitorReady = $openedMonitor -and (
            Wait-Text $root "业务态势\s*\|\s*$count\s*车\s*·" 8000)
        $started = $monitorReady -and (Invoke-Button $root '开始仿真')
        $running = $started -and (
            Wait-Text $root '仿真\s+[0-9.]+\s*s\s*·\s*1×\s*·\s*运行中' 8000)
        Add-Result `
            $results `
            "$count 车运行中加载车辆列表" `
            $running `
            "monitor=$monitorReady; started=$started; running=$running"

        if (-not $running) {
            return
        }

        [void](Wait-For ({
            $null -ne (Find-Element `
                $root `
                ([System.Windows.Automation.ControlType]::List) `
                '业务态势列表滚动区')
        }.GetNewClosure()) 5000)
        $scrollHost = Find-Element `
            $root `
            ([System.Windows.Automation.ControlType]::List) `
            '业务态势列表滚动区'
        $rowPresent = Wait-For ({
            $null -ne (Find-RobotRow $root $robotId)
        }.GetNewClosure()) 5000
        Add-Result `
            $results `
            "$count 车最后一行存在" `
            ($null -ne $scrollHost -and $rowPresent) `
            "scrollHost=$($null -ne $scrollHost); row=$rowPresent"

        if ($null -eq $scrollHost -or -not $rowPresent) {
            return
        }

        Send-VerticalScroll $scrollHost ([ViewSidePanelScrollNative]::SB_TOP)
        [void](Wait-For ({
            Test-ScrollAtTop (Get-VerticalScrollInfo $scrollHost)
        }.GetNewClosure()))
        $topInfo = Get-VerticalScrollInfo $scrollHost
        $topReachable = Test-ScrollAtTop $topInfo

        $wheelReached = $false
        for ($attempt = 0; $attempt -lt 16 -and -not $wheelReached; $attempt++) {
            Send-WheelDown $scrollHost
            Start-Sleep -Milliseconds 120
            $wheelReached = Test-RobotRowReachable `
                $root `
                $scrollHost `
                $robotId
        }

        $wheelInfo = Get-VerticalScrollInfo $scrollHost
        # 滚轮判据是“最后一行进入可视区”，不要求恰好停到滚动范围的最后一像素；
        # 30 车在高 DPI 下可能仍差一个滚轮步长中的少量像素，但最后一行已经完整可见。
        Add-Result `
            $results `
            "$count 车滚轮到达最后一行" `
            $wheelReached `
            "row=$wheelReached; pos=$($wheelInfo.nPos); page=$($wheelInfo.nPage); max=$($wheelInfo.nMax)"

        $wheelPosition = $wheelInfo.nPos
        Start-Sleep -Milliseconds 1400
        $wheelRefreshInfo = Get-VerticalScrollInfo $scrollHost
        $wheelRefreshStable = (
            (Test-RobotRowReachable $root $scrollHost $robotId) -and
            $wheelRefreshInfo.nPos -eq $wheelPosition)
        Add-Result `
            $results `
            "$count 车滚轮底部刷新不回顶" `
            $wheelRefreshStable `
            "before=$wheelPosition; after=$($wheelRefreshInfo.nPos)"

        Send-VerticalScroll $scrollHost ([ViewSidePanelScrollNative]::SB_TOP)
        [void](Wait-For ({
            Test-ScrollAtTop (Get-VerticalScrollInfo $scrollHost)
        }.GetNewClosure()))
        Send-VerticalScroll $scrollHost ([ViewSidePanelScrollNative]::SB_BOTTOM)
        $barReached = Wait-For ({
            Test-RobotRowReachable $root $scrollHost $robotId
        }.GetNewClosure()) 3000
        $barInfo = Get-VerticalScrollInfo $scrollHost
        $barAtBottom = Test-ScrollAtBottom $barInfo
        Add-Result `
            $results `
            "$count 车滚动条到达最后一行" `
            ($topReachable -and $barReached -and $barAtBottom) `
            "top=$topReachable; row=$barReached; pos=$($barInfo.nPos); page=$($barInfo.nPage); max=$($barInfo.nMax)"

        $barPosition = $barInfo.nPos
        Start-Sleep -Milliseconds 1400
        $barRefreshInfo = Get-VerticalScrollInfo $scrollHost
        $barRefreshStable = (
            (Test-RobotRowReachable $root $scrollHost $robotId) -and
            $barRefreshInfo.nPos -eq $barPosition -and
            (Test-ScrollAtBottom $barRefreshInfo))
        Add-Result `
            $results `
            "$count 车滚动条底部刷新不回顶" `
            $barRefreshStable `
            "before=$barPosition; after=$($barRefreshInfo.nPos)"
    }
    finally {
        Stop-App $process
    }
}

$results = [ordered]@{}
Run-FleetCase 20 $results
Run-FleetCase 30 $results

Write-Host '=== VIEW SidePanel 滚动固定回归 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $result = $results[$name]
    if (-not $result.Passed) {
        $allPassed = $false
    }

    $mark = if ($result.Passed) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1}" -f $mark, $name)
    Write-Host ("         {0}" -f $result.Detail)
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
