param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 统计页实验导出入口的窗口级判据。
# 这里只验证元数据对话框及运行状态不变；文件选择器和最终落盘由 Core 导出测试覆盖。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class StatExportNative {
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public const uint BM_CLICK = 0x00F5;
}
"@

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }

function New-AlgorithmProfileId([string]$PriorityPolicy) {
    $components = @(
        'Dijkstra',
        'TrafficController',
        'DefaultPathExecutionPlanner',
        'FirstAwaitingExecutionFrontierPolicy',
        'ConfiguredDeadlockVictimPolicy',
        'NearestIdleRobotAssignmentPolicy',
        'DefaultTaskReturnPolicy',
        $PriorityPolicy,
        'NeverPreemptTaskPreemptionPolicy',
        'PreserveTaskExecutionFailurePolicy'
    )
    $canonical = ($components | ForEach-Object {
        '{0}:{1}' -f $_.Length, $_
    }) -join '|'
    $hash = [System.Security.Cryptography.SHA256]::HashData(
        [System.Text.Encoding]::UTF8.GetBytes($canonical))
    return 'algorithm-profile-v1-' +
        ([System.Convert]::ToHexString($hash).ToLowerInvariant())
}

function New-ExperimentFixture(
    [string]$Path,
    [int]$CompletedTasks,
    [string]$PriorityPolicy,
    [int]$Seed = 20261201,
    [string]$MapFingerprint = ('a' * 64)
) {
    $profile = [ordered]@{
        scenarioId = 'sorting-center'
        scenarioName = '分拣中心'
        generationSeed = $Seed
        map = [ordered]@{
            rows = 30
            columns = 30
            cellSizeMeters = 0.55
            obstacleCount = 72
            walkableCellCount = 828
            stationCount = 12
            zoneCount = 2
        }
        mapFingerprintAlgorithm = 'SHA-256'
        mapFingerprint = $MapFingerprint
        robotCount = 4
        pathPlanner = 'Dijkstra'
        trafficPolicy = 'TrafficController'
        algorithmProfileId = New-AlgorithmProfileId $PriorityPolicy
        fleetTuning = [ordered]@{
            maxRecoveryAttempts = 3
            retreatCooldownTicks = 80
            deadlockStallTicks = 600
            blockedStallTicks = 1200
            segmentReservationCells = 0
            retreatIntoPeersPath = $false
            failedRetryCooldownTicks = 0
            trafficAwarePlanning = $false
            plannedRouteCellPenalty = 25
            maxExecutionRetryAttempts = 3
        }
        task = [ordered]@{
            maxTasksPerRobot = 2
            noProgressTimeoutSeconds = 120.0
            standbyCellCount = 4
            relayAfterDrop = $false
            autoIssueEnabled = $false
        }
        taskPolicies = [ordered]@{
            assignmentPolicy = 'NearestIdleRobotAssignmentPolicy'
            returnPolicy = 'DefaultTaskReturnPolicy'
            priorityPolicy = $PriorityPolicy
            preemptionPolicy = 'NeverPreemptTaskPreemptionPolicy'
            executionFailurePolicy = 'PreserveTaskExecutionFailurePolicy'
        }
        maxSpeedMps = 1.5
        accelerationMps2 = 2.0
        angularSpeedDegPerSec = 90.0
    }

    $tasks = for ($index = 1; $index -le 10; $index++) {
        $isCompleted = $index -le $CompletedTasks
        [ordered]@{
            taskId = ('T{0:000}' -f $index)
            pickupStationId = 'P01'
            dropStationId = 'D01'
            state = $(if ($isCompleted) { 6 } else { 0 })
            assignedRobotId = $null
            createdSeconds = [double]$index
            finishedSeconds = $(if ($isCompleted) { [double]$index + 10 } else { $null })
            cycleSeconds = $(if ($isCompleted) { 10.0 } else { $null })
            priority = 0
            failureCode = $null
            failureDetail = $null
            executionFailureCode = $null
            executionFailureDetail = $null
            executionReassignmentCount = 0
        }
    }

    $record = [ordered]@{
        manifest = [ordered]@{
            formatVersion = 'rcs-experiment-v2'
            experimentId = 'EXP-0011'
            recordedAtUtc = '2026-12-03T00:00:00Z'
            linkedAdrIds = @('ADR-0007')
            execution = $profile
            environment = [ordered]@{
                coreAssemblyVersion = 'test'
                runtimeVersion = '.NET 11'
                operatingSystem = 'Windows'
                processArchitecture = 'X64'
            }
            notes = 'STAT comparison window fixture'
        }
        snapshot = [ordered]@{
            version = 12
            fleet = [ordered]@{
                robots = @()
                tickCount = 2400
                simulatedSeconds = 120.0
                deadlockCycle = @()
            }
            tasks = @($tasks)
            throughput = [ordered]@{
                completedTasks = $CompletedTasks
                failedTasks = 0
                cancelledTasks = 0
                throughputPerMinute = ($CompletedTasks / 2.0)
                averageCycleSeconds = 10.0
            }
            runtimeMetrics = [ordered]@{
                tickCount = 2400
                simulatedSeconds = 120.0
                totalDrivingDistanceMeters = 0.0
                totalTurnDegrees = 0.0
                waitingRobotTicks = 0
                reservationRejectionCount = 0
                pathPlanningCount = 0
                totalPathPlanningMilliseconds = 0.0
                deadlockRecoveryCount = 0
                deadlockAutoRetryCount = 0
                trafficAwarePlanningCount = 0
                trafficAwarePlanningFallbackCount = 0
                executionFailureCount = 0
                executionRetryCount = 0
                preparedPathCount = 0
                preparedPathAcceptedCount = 0
                preparedPathRejectedCount = 0
                frontierPathPlanningCount = 0
                frontierPathAcceptedCount = 0
            }
            deadlockRecoveryCount = 0
            taskPreemptionCount = 0
            autoIssueEnabled = $false
            executionProfile = $profile
            metrics = [ordered]@{
                schemaVersion = 'rcs-metrics-v1'
                sampleSequence = 12
                sampleTick = 2400
                sampleSimTime = 120.0
                metrics = @(
                    [ordered]@{
                        definition = [ordered]@{
                            metricId = 'STAT-TASK-COMPLETED-001'
                            displayName = '完成任务数'
                            unit = '单'
                            timeBasis = 0
                            aggregation = 0
                            source = 0
                            maturity = 0
                            numerator = $null
                            denominator = $null
                            description = '按唯一任务号去重后进入 Completed 终态的任务数。'
                        }
                        value = $CompletedTasks
                        sampleCount = $CompletedTasks
                    }
                )
                throughputBuckets = @()
            }
        }
    }

    $json = $record | ConvertTo-Json -Depth 20
    [System.IO.File]::WriteAllText(
        $Path,
        $json,
        [System.Text.UTF8Encoding]::new($false))
}

$fixtureDir = Join-Path $env:TEMP ('RcsRobotSimulation\stat-comparison-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureDir -Force | Out-Null
$baselineFixture = Join-Path $fixtureDir 'baseline.json'
$variantFixture = Join-Path $fixtureDir 'variant.json'
$blockedFixture = Join-Path $fixtureDir 'blocked.json'
$mapMismatchFixture = Join-Path $fixtureDir 'map-mismatch.json'
New-ExperimentFixture $baselineFixture 8 'FifoTaskPriorityPolicy'
New-ExperimentFixture $variantFixture 9 'HighestPriorityThenFifoTaskPriorityPolicy'
New-ExperimentFixture $blockedFixture 9 'HighestPriorityThenFifoTaskPriorityPolicy' 20261202
New-ExperimentFixture $mapMismatchFixture 9 'HighestPriorityThenFifoTaskPriorityPolicy' 20261201 ('b' * 64)

Get-Process -Name RobotSim.WinForms -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

try {
$proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', 'stats') -PassThru
for ($i = 0; $i -lt 80; $i++) {
    Start-Sleep -Milliseconds 200
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
}

if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
    $proc.Kill()
    throw '主窗口未出现'
}

Start-Sleep -Milliseconds 1500
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

function FindByTypeAndName($type, [string]$name) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            $type),
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            $name))
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function InvokeButton([string]$name) {
    $button = FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) $name
    if ($null -eq $button -or -not $button.Current.IsEnabled) { return $false }

    # 模态对话框里的 InvokePattern 会阻塞调用线程，因此投递 BM_CLICK 后立即返回。
    [void][StatExportNative]::PostMessage(
        [IntPtr]$button.Current.NativeWindowHandle,
        [StatExportNative]::BM_CLICK,
        [IntPtr]::Zero,
        [IntPtr]::Zero)
    return $true
}

function GetValue([string]$name) {
    $edit = FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) $name
    if ($null -eq $edit) { return $null }
    $pattern = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    return $pattern.Current.Value
}

function SetValue([string]$name, [string]$value) {
    $edit = FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) $name
    if ($null -eq $edit) { return $false }
    $pattern = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($value)
    return $true
}

$results = [ordered]@{}
$attributionVisible = $false
foreach ($text in $root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text))) {
    if ($text.Current.Name -match '^执行与规划归因：handoff 路径：准备 \d+ · 采用 \d+ · 回退 \d+.*执行前沿：规划 \d+ · 采用 \d+$') {
        $attributionVisible = $true
        break
    }
}
$results['统计页显示路径准备与执行前沿归因'] = $attributionVisible
$results['统计页显示比较实验入口'] = (
    $null -ne (FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) '比较实验'))

$statusBefore = $null
foreach ($text in $root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text))) {
    if ($text.Current.Name -match '^仿真 .+ · .+ · .+$') {
        $statusBefore = $text.Current.Name
        break
    }
}

$opened = InvokeButton '导出实验'
Start-Sleep -Milliseconds 700

$experimentId = GetValue '实验编号'
$adrIds = GetValue '关联 ADR'
$notes = GetValue '备注'
$hasNext = $null -ne (FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) '下一步')
$hasCancel = $null -ne (FindByTypeAndName ([System.Windows.Automation.ControlType]::Button) '取消')

$results['统计页导出按钮可打开元数据对话框'] = $opened -and $null -ne $experimentId
$results['实验编号默认值可追溯'] = $experimentId -eq 'EXP-0002'
$results['关联ADR默认值可追溯'] = $adrIds -eq 'ADR-0002'
$results['备注字段存在'] = $null -ne $notes
$results['下一步与取消按钮存在'] = $hasNext -and $hasCancel

$setExperimentId = SetValue '实验编号' 'EXP-0009'
$setAdrIds = SetValue '关联 ADR' 'ADR-0002, ADR-0008'
$results['实验编号与关联ADR可编辑'] = (
    $setExperimentId -and
    $setAdrIds -and
    (GetValue '实验编号') -eq 'EXP-0009' -and
    (GetValue '关联 ADR') -eq 'ADR-0002, ADR-0008')

$cancelled = InvokeButton '取消'
Start-Sleep -Milliseconds 500
$dialogClosed = $null -eq (FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) '实验编号')

$statusAfter = $null
foreach ($text in $root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text))) {
    if ($text.Current.Name -match '^仿真 .+ · .+ · .+$') {
        $statusAfter = $text.Current.Name
        break
    }
}

$proc.Refresh()
$results['取消不会改变仿真运行状态'] = (
    $cancelled -and
    $dialogClosed -and
    $statusBefore -eq $statusAfter)
$results['取消后进程仍存活'] = -not $proc.HasExited

$compareOpened = InvokeButton '比较实验'
Start-Sleep -Milliseconds 500
$setBaseline = SetValue '基线实验记录路径' $baselineFixture
$setVariant = SetValue '候选实验记录路径' $variantFixture
$compareStarted = InvokeButton '开始比较实验记录'
Start-Sleep -Milliseconds 1200
$comparisonText = GetValue '实验比较结果详情'
$results['比较实验按钮可打开双记录输入'] = $compareOpened -and $setBaseline -and $setVariant
$results['比较结果保留实验与ADR追溯'] = (
    $comparisonText -match '实验比较：EXP-0011' -and
    $comparisonText -match 'ADR-0007')
$results['比较结果保留场景种子与任务流'] = (
    $comparisonText -match 'sorting-center' -and
    $comparisonText -match 'seed 20261201' -and
    $comparisonText -match '4 车 · 10 个输入任务')
$results['比较结果显示完整地图指纹'] = (
    $comparisonText -match ('地图指纹：SHA-256 ' + ('a' * 64)))
$results['比较结果显示完成改善与批次回退计数'] = (
    $comparisonText -match '完成任务数：8 → 9' -and
    $comparisonText -match '改善 1 · 回退 0 · 持平 0')
$results['比较结果不自动支持ADR决策'] = (
    $comparisonText -match '不可据此自动支持 ADR 选型')

$blockedSet = SetValue '候选实验记录路径' $blockedFixture
$blockedStarted = InvokeButton '开始比较实验记录'
Start-Sleep -Milliseconds 1000
$blockedText = GetValue '实验比较结果详情'
$results['比较结果展示不同种子阻断'] = (
    $blockedSet -and
    $blockedStarted -and
    $blockedText -match '固定上下文不可比' -and
    $blockedText -match 'generationSeed：20261201 → 20261202')
$results['阻断时不显示完成数结论'] = (
    $blockedText -match '完成任务数：不可比较')

$mapMismatchSet = SetValue '候选实验记录路径' $mapMismatchFixture
$mapMismatchStarted = InvokeButton '开始比较实验记录'
Start-Sleep -Milliseconds 1000
$mapMismatchText = GetValue '实验比较结果详情'
$results['相同尺寸不同地图指纹被阻断'] = (
    $mapMismatchSet -and
    $mapMismatchStarted -and
    $mapMismatchText -match '固定上下文不可比' -and
    $mapMismatchText -match ('mapFingerprint：' + ('a' * 64) + ' → ' + ('b' * 64)))

$compareClosed = InvokeButton '关闭'
Start-Sleep -Milliseconds 400
$comparisonDialogClosed = $null -eq (FindByTypeAndName ([System.Windows.Automation.ControlType]::Edit) '实验比较结果详情')
$statusAfterCompare = $null
foreach ($text in $root.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text))) {
    if ($text.Current.Name -match '^仿真 .+ · .+ · .+$') {
        $statusAfterCompare = $text.Current.Name
        break
    }
}
$proc.Refresh()
$results['比较完成关闭后运行状态不变'] = (
    $compareStarted -and
    $compareClosed -and
    $comparisonDialogClosed -and
    $statusBefore -eq $statusAfterCompare -and
    -not $proc.HasExited)

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 500
if (-not $proc.HasExited) { $proc.Kill() }

Write-Host '=== STAT 实验导出窗口入口验收结果 ==='
$allOk = $true
foreach ($key in $results.Keys) {
    $value = $results[$key]
    if (-not $value) { $allOk = $false }
    Write-Host ("  {0,-36} {1}" -f $key, $(if ($value) { 'PASS' } else { 'FAIL' }))
}

if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
}
finally {
    Remove-Item -LiteralPath $fixtureDir -Recurse -Force -ErrorAction SilentlyContinue
}
