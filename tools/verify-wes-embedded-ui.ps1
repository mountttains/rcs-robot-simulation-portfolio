param(
    [string]$RcsExePath = 'D:\Projects\RcsRobotSimulation\src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe',
    [int]$HttpPort = 5199,
    [int]$TcpEventPort = 5200,
    [int]$UdpObservationPort = 5201
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path -LiteralPath $RcsExePath)) {
    throw "未找到可执行文件：$RcsExePath"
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

function FindElement(
    [System.Windows.Automation.AutomationElement]$root,
    [System.Windows.Automation.ControlType]$type,
    [string]$name) {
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

function InvokeButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name) {
    $button = FindElement $root ([System.Windows.Automation.ControlType]::Button) $name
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
    $field = FindElement $root ([System.Windows.Automation.ControlType]::Edit) $name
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
try {
    $rcsProcess = Start-Process `
        -FilePath $RcsExePath `
        -ArgumentList @(
            '--view', 'wes',
            '--wes-loopback', $HttpPort,
            '--wes-tcp-events', $TcpEventPort,
            '--wes-udp-observations', $UdpObservationPort) `
        -PassThru `
        -WindowStyle Normal

    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        Start-Sleep -Milliseconds 150
        $rcsProcess.Refresh()
        if ($rcsProcess.MainWindowHandle -ne [IntPtr]::Zero) {
            break
        }
    }
    if ($rcsProcess.MainWindowHandle -eq [IntPtr]::Zero) {
        throw 'RCS 主窗口未出现'
    }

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

    $root = [System.Windows.Automation.AutomationElement]::FromHandle(
        $rcsProcess.MainWindowHandle)
    $embeddedVisible = WaitForText $root 'RCS 接入端点' 8000
    $connected = $false
    if (InvokeButton $root '检查连接') {
        $connected = WaitForText `
            $root `
            '状态：已连接.*DevelopmentLoopback' `
            8000
    }

    $manualTaskId = 'EMBEDDED-' + [Guid]::NewGuid().ToString('N')
    $manualIdSet = SetEditValue `
        $root `
        'WES 外部任务编号' `
        $manualTaskId
    $created = $false
    $queried = $false
    $cancelled = $false
    if ($manualIdSet -and (InvokeButton $root '创建任务')) {
        $created = WaitForText `
            $root `
            "PASS.*创建任务 $manualTaskId.*ACCEPTED" `
            8000
    }
    if (InvokeButton $root '查询任务') {
        $queried = WaitForText `
            $root `
            "PASS.*查询任务 $manualTaskId.*Created" `
            8000
    }
    if (InvokeButton $root '取消任务') {
        $cancelled = WaitForText `
            $root `
            "PASS.*取消任务 $manualTaskId.*ACCEPTED" `
            8000
    }

    $selfTest = $false
    if (InvokeButton $root '运行端到端自检') {
        $selfTest = WaitForText $root '状态：自检 9/9 通过' 20000
    }
    $selfTestStatus = [regex]::Match(
        (GetAccessibleText $root),
        '状态：自检[^|]*').Value

    $results = [ordered]@{
        'WES 页面嵌入主窗口' = $embeddedVisible
        '连接内嵌 RCS 端点' = $connected
        '外部任务编号可编辑' = $manualIdSet
        '创建任务' = $created
        '查询任务' = $queried
        '取消任务' = $cancelled
        '端到端自检 9/9' = $selfTest
        'RCS 进程存活' = -not $rcsProcess.HasExited
    }
    if (-not $selfTest) {
        Write-Host "自检状态：$selfTestStatus"
        [regex]::Matches(
            (GetAccessibleText $root),
            '(FAIL|RETRY)\s+[^|]*') |
            ForEach-Object { Write-Host $_.Value }
    }
}
finally {
    if ($null -ne $rcsProcess -and -not $rcsProcess.HasExited) {
        Stop-Process -Id $rcsProcess.Id -Force
    }
}

Write-Host '=== 内嵌 WES 页面验收 ==='
$allPassed = $true
foreach ($name in $results.Keys) {
    $passed = $results[$name]
    if (-not $passed) {
        $allPassed = $false
    }
    Write-Host ("  {0,-28} {1}" -f $name, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allPassed) {
    exit 1
}

Write-Host 'ALL PASS'
