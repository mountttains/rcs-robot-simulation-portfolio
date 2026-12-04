param(
    [string]$RcsExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [string]$ConsoleExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WesConsole\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WesConsole.exe',
    [int]$HttpPort = 5199,
    [int]$TcpEventPort = 5200,
    [int]$UdpObservationPort = 5201
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

foreach ($path in @($RcsExePath, $ConsoleExePath)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "未找到可执行文件：$path"
    }
}

function WaitForWindow(
    [System.Diagnostics.Process]$process,
    [int]$timeoutMs = 15000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        Start-Sleep -Milliseconds 150
        $process.Refresh()
        if ($process.HasExited) {
            throw "进程提前退出：$($process.ProcessName)"
        }

        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            return $process.MainWindowHandle
        }
    }

    throw "窗口未出现：$($process.ProcessName)"
}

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
    [int]$timeoutMs = 10000) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $timeoutMs) {
        if ((GetAccessibleText $root) -match $pattern) {
            return $true
        }
        Start-Sleep -Milliseconds 100
    }
    return $false
}

$rcsProcess = $null
$consoleProcess = $null
try {
    $rcsProcess = Start-Process `
        -FilePath $RcsExePath `
        -ArgumentList @(
            '--view', 'monitor',
            '--wes-loopback', $HttpPort,
            '--wes-tcp-events', $TcpEventPort,
            '--wes-udp-observations', $UdpObservationPort) `
        -PassThru `
        -WindowStyle Normal
    [void](WaitForWindow $rcsProcess)

    $endpointReady = $false
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        try {
            $response = Invoke-WebRequest `
                -UseBasicParsing `
                -TimeoutSec 1 `
                -Uri "http://127.0.0.1:$HttpPort/api/v1/system/capabilities"
            if ($response.StatusCode -eq 200) {
                $endpointReady = $true
                break
            }
        }
        catch {
            Start-Sleep -Milliseconds 150
        }
    }
    if (-not $endpointReady) {
        throw 'RCS WES 接入端点未就绪'
    }

    $consoleProcess = Start-Process `
        -FilePath $ConsoleExePath `
        -ArgumentList @(
            '--url', "http://127.0.0.1:$HttpPort/",
            '--tcp', $TcpEventPort,
            '--udp', $UdpObservationPort,
            '--pickup', 'P1',
            '--drop', 'D1') `
        -PassThru `
        -WindowStyle Normal
    $consoleHandle = WaitForWindow $consoleProcess
    $consoleRoot =
        [System.Windows.Automation.AutomationElement]::FromHandle($consoleHandle)

    $windowVisible = $consoleRoot.Current.Name -eq 'RCS WES 联调控制台'
    $clientVisible = WaitForText $consoleRoot 'RCS 接入端点.*任务下发' 8000
    $connected = $false
    if (InvokeButton $consoleRoot '检查连接') {
        $connected = WaitForText $consoleRoot '状态：已连接.*DevelopmentLoopback' 8000
    }

    $manualTaskId = 'UI-SMOKE-' + [Guid]::NewGuid().ToString('N')
    $manualIdSet = SetEditValue `
        $consoleRoot `
        'WES 外部任务编号' `
        $manualTaskId
    $created = $false
    $queried = $false
    $cancelled = $false
    if ($manualIdSet -and (InvokeButton $consoleRoot '创建任务')) {
        $created = WaitForText `
            $consoleRoot `
            "PASS.*创建任务 $manualTaskId.*ACCEPTED" `
            8000
    }
    if (InvokeButton $consoleRoot '查询任务') {
        $queried = WaitForText `
            $consoleRoot `
            "PASS.*查询任务 $manualTaskId.*Created" `
            8000
    }
    if (InvokeButton $consoleRoot '取消任务') {
        $cancelled = WaitForText `
            $consoleRoot `
            "PASS.*取消任务 $manualTaskId.*ACCEPTED" `
            8000
    }

    $selfTest = $false
    if (InvokeButton $consoleRoot '运行端到端自检') {
        $selfTest = WaitForText $consoleRoot '状态：自检 9/9 通过' 20000
    }

    $results = [ordered]@{
        '独立控制台窗口' = $windowVisible
        '联调区可见' = $clientVisible
        '连接 RCS 端点' = $connected
        '外部任务编号可编辑' = $manualIdSet
        '创建任务' = $created
        '查询任务' = $queried
        '取消任务' = $cancelled
        '端到端自检 9/9' = $selfTest
        '控制台进程存活' = -not $consoleProcess.HasExited
    }
}
finally {
    if ($null -ne $consoleProcess -and -not $consoleProcess.HasExited) {
        Stop-Process -Id $consoleProcess.Id -Force
    }
    if ($null -ne $rcsProcess -and -not $rcsProcess.HasExited) {
        Stop-Process -Id $rcsProcess.Id -Force
    }
}

Write-Host '=== WES 独立控制台验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }
    Write-Host ("  {0,-24} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'

