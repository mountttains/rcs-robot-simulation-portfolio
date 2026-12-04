param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

$ErrorActionPreference = 'Stop'

# Debug 窗口验收：注入同格不变量破坏，验证 Faulted 展示、人工复位、
# 场景重建和再次启动。故障注入只在 Debug 构建的专用参数下生效。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $ExePath)) {
    throw "未找到可执行文件：$ExePath"
}

function StopApp([System.Diagnostics.Process]$process) {
    if ($null -eq $process -or $process.HasExited) { return }
    $process.CloseMainWindow() | Out-Null
    if ($process.WaitForExit(2000)) { return }
    $process.Kill()
    $process.WaitForExit(2000) | Out-Null
}

function FindButton(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$name
) {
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

function GetUiText([System.Windows.Automation.AutomationElement]$root) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        $condition) | ForEach-Object { $_.Current.Name }
    return (@($root.Current.Name) + @($texts) | Where-Object { $_ }) -join ' | '
}

function InvokeButton(
    [System.Windows.Automation.AutomationElement]$button
) {
    $button.GetCurrentPattern(
        [System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

$proc = $null
try {
    $proc = Start-Process -FilePath $ExePath -ArgumentList @(
        '--view', 'monitor',
        '--test-invariant-fault') -PassThru

    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 150
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
    }
    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
        throw '主窗口未出现'
    }

    $root = $null
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 200
        try {
            $root = [System.Windows.Automation.AutomationElement]::FromHandle(
                $proc.MainWindowHandle)
        }
        catch {
            $root = $null
        }
        if ($null -ne $root) { break }
    }
    if ($null -eq $root) { throw '主窗口辅助功能树未就绪' }

    $startButton = FindButton $root '开始仿真'
    if ($null -eq $startButton) { throw '未找到开始仿真按钮' }
    InvokeButton $startButton

    $faultText = ''
    $faultButton = $null
    $exportFaultButton = $null
    $inspectFaultButton = $null
    for ($i = 0; $i -lt 50; $i++) {
        Start-Sleep -Milliseconds 150
        $faultText = GetUiText $root
        $faultButton = FindButton $root '故障'
        $exportFaultButton = FindButton $root '导出故障证据'
        $inspectFaultButton = FindButton $root '检查故障证据'
        if ($null -ne $faultButton -and $faultText -match 'INV-S8') { break }
    }
    if ($null -eq $faultButton) { throw '未进入故障按钮状态' }
    Write-Host "[sim-fault] fault: $faultText"
    if ($faultText -notmatch 'INV-S8') { throw '未显示同格不变量破坏证据' }

    InvokeButton $faultButton

    $resetText = ''
    $restartButton = $null
    $resetExportFaultButton = $null
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 150
        $resetText = GetUiText $root
        $restartButton = FindButton $root '开始仿真'
        $resetExportFaultButton = FindButton $root '导出故障证据'
        if ($null -ne $restartButton -and
            $resetText -match '故障已人工复位' -and
            $resetText -match '场景已重建') {
            break
        }
    }
    if ($null -eq $restartButton) { throw '复位后未恢复开始仿真入口' }

    InvokeButton $restartButton
    $runningText = ''
    $pauseButton = $null
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 150
        $runningText = GetUiText $root
        $pauseButton = FindButton $root '暂停仿真'
        if ($null -ne $pauseButton -and $runningText -match '运行中') { break }
    }

    $results = [ordered]@{
        '故障后出现故障按钮' = $null -ne $faultButton
        '窗口显示INV-S8证据' = $faultText -match 'INV-S8'
        '故障证据含迁移序号' = $faultText -match '迁移 #\d+'
        '故障后故障导出可用' =
            $null -ne $exportFaultButton -and $exportFaultButton.Current.IsEnabled
        '故障证据检查入口可用' =
            $null -ne $inspectFaultButton -and $inspectFaultButton.Current.IsEnabled
        '复位后出现开始仿真' = $null -ne $restartButton
        '事件流记录人工复位' = $resetText -match '故障已人工复位'
        '事件流记录场景重建' = $resetText -match '场景已重建'
        '复位证据保留故障码' = $resetText -match 'INV-S8'
        '复位证据含迁移链' = $resetText -match '#\d+→#\d+'
        '复位后故障导出仍可用' =
            $null -ne $resetExportFaultButton -and
            $resetExportFaultButton.Current.IsEnabled
        '复位后可再次开始运行' =
            $null -ne $pauseButton -and $runningText -match '运行中'
        '窗口进程保持响应' = $proc.Responding -and -not $proc.HasExited
    }

    Write-Host "[sim-fault] reset: $resetText"
    Write-Host "[sim-fault] restart: $runningText"
    Write-Host '=== SIM 故障人工复位窗口验收结果 ==='
    $allOk = $true
    foreach ($key in $results.Keys) {
        $passed = [bool]$results[$key]
        if (-not $passed) { $allOk = $false }
        Write-Host ("  {0,-28} {1}" -f $key, $(if ($passed) { 'PASS' } else { 'FAIL' }))
    }
    if (-not $allOk) { exit 1 }
    Write-Host 'ALL PASS'
}
finally {
    StopApp $proc
}

exit 0
