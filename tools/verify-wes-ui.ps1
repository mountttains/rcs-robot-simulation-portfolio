param(
    [string]$ExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [int]$HttpPort = 5199,
    [int]$TcpEventPort = 5200,
    [int]$UdpObservationPort = 5201
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue |
    Stop-Process -Force
$process = Start-Process `
    -FilePath $ExePath `
    -ArgumentList @('--view', 'wes') `
    -PassThru `
    -WindowStyle Normal

function GetAccessibleText(
    [System.Windows.Automation.AutomationElement]$root) {
    $parts = [System.Collections.Generic.List[string]]::new()
    $descendants = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $descendants) {
        if ($element.Current.Name) {
            $parts.Add($element.Current.Name)
        }

        try {
            $value = $element.GetCurrentPattern(
                [System.Windows.Automation.ValuePattern]::Pattern)
            if ($value.Current.Value) {
                $parts.Add($value.Current.Value)
            }
        }
        catch {
        }
    }

    return ($parts -join ' | ')
}

function FindButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
}

function InvokeButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name) {
    $button = FindButton $root $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) {
        return $false
    }

    $invoke = $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern)
    $invoke.Invoke()
    return $true
}

function SetPortField(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name,
    [int]$value) {
    return SetEditValue $root $name $value.ToString()
}

function SetEditValue(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name,
    [string]$value) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Edit),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    $field = $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition)
    if ($null -eq $field) {
        return $false
    }

    $valuePattern = $field.GetCurrentPattern(
        [System.Windows.Automation.ValuePattern]::Pattern)
    $valuePattern.SetValue($value)
    return $true
}

function WaitForText(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$pattern,
    [int]$timeoutMs = 8000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetAccessibleText $root) -match $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

try {
    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 200
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
    }
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
    }

    $root = [System.Windows.Automation.AutomationElement]::FromHandle(
        $process.MainWindowHandle)
    $pageVisible = WaitForText $root 'WES 开发联调' 8000
    $initialStopped = WaitForText $root '状态：未运行' 8000
    $portsSet =
        (SetPortField $root 'HTTP 端口' $HttpPort) -and
        (SetPortField $root 'TCP 事件端口' $TcpEventPort) -and
        (SetPortField $root 'UDP 观测目标端口' $UdpObservationPort)
    if (-not $portsSet) {
        throw '无法设置 WES 页面端口'
    }

    if (-not (InvokeButton $root '启动 WES 回环端点')) {
        throw '无法从页面启动 WES 回环'
    }
    $startedFromUi = WaitForText $root '状态：运行中' 8000

    $manualTaskId = 'UI-SMOKE-' + [Guid]::NewGuid().ToString('N')
    $manualIdSet = SetEditValue $root 'WES 外部任务编号' $manualTaskId
    $manualCreated = $false
    $manualQueried = $false
    $manualCancelled = $false
    if ($manualIdSet) {
        if (-not (InvokeButton $root '通过 WES 创建任务')) {
            throw '无法从页面创建 WES 任务'
        }
        $manualCreated = WaitForText $root "PASS.*WES 创建任务.*$manualTaskId.*ACCEPTED" 8000

        if (-not (InvokeButton $root '通过 WES 查询任务')) {
            throw '无法从页面查询 WES 任务'
        }
        $manualQueried = WaitForText $root "PASS.*WES 查询任务.*$manualTaskId.*Created" 8000

        if (-not (InvokeButton $root '通过 WES 取消任务')) {
            throw '无法从页面取消 WES 任务'
        }
        $manualCancelled = WaitForText $root "PASS.*WES 取消任务.*$manualTaskId.*ACCEPTED" 8000
    }

    if (-not (InvokeButton $root '运行 WES 回环自检')) {
        throw '无法运行 WES 界面自检'
    }

    $selfTestPassed = WaitForText $root '最近自检：12/12 通过' 15000
    $checks = WaitForText $root 'PASS.*能力声明.*PASS.*创建任务.*PASS.*幂等重放.*PASS.*TCP 可靠事件.*PASS.*UDP robotObservation' 15000
    $negativeChecks = WaitForText $root 'PASS.*拒绝坏协议版本.*PASS.*拒绝坏 schema 版本.*PASS.*相同幂等键不同载荷冲突' 15000
    if (-not (InvokeButton $root '读取 WES TCP 可靠事件')) {
        throw '无法从页面读取 TCP 事件'
    }
    $eventsVisible = WaitForText $root 'PASS.*TCP 事件读取.*count=[1-9]' 8000

    if (-not (InvokeButton $root '停止 WES 回环端点')) {
        throw '无法停止 WES 回环'
    }
    $stopped = WaitForText $root '状态：未运行' 5000

    $process.Refresh()
    $results = [ordered]@{
        'WES 导航页可见' = $pageVisible
        '页面初始状态为未运行' = $initialStopped
        '页面按钮可启动回环' = $startedFromUi
        '三个端口可编辑' = $portsSet
        '外部任务编号可编辑' = $manualIdSet
        '页面创建任务' = $manualCreated
        '页面查询任务' = $manualQueried
        '页面取消任务' = $manualCancelled
        '界面自检 12/12 通过' = $selfTestPassed
        'HTTP/TCP/UDP 判据可见' = $checks
        '坏版本与幂等冲突判据可见' = $negativeChecks
        'TCP 事件内容可读取' = $eventsVisible
        '停止后回环未运行' = $stopped
        '窗口进程存活' = -not $process.HasExited
    }
}
finally {
    if (-not $process.HasExited) {
        Stop-Process -Id $process.Id -Force
    }
}

Write-Host '=== WES UI 交互验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }
    Write-Host ("  {0,-30} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
