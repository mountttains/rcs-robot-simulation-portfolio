param(
    [Parameter(Mandatory = $true)][string]$ExePath
)

# 四页 RCS UI 清晰度窗口回归：
# - 每页显示与当前任务相关的状态栏提示；
# - 任务页先说明“需要开始仿真”，再提供“派发模拟任务”；
# - 统计页无完成记录时显示说明，而不是只有零坐标轴；
# - 监控页提供适配视图和业务列表筛选；
# - 设置页提供明确的当前车辆切换入口。
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

if (-not (Test-Path $ExePath)) { throw "未找到可执行文件：$ExePath" }

function StartView([string]$view) {
    $proc = Start-Process -FilePath $ExePath -ArgumentList @('--view', $view) -PassThru
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 150
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
            Start-Sleep -Milliseconds 700
            return $proc
        }
    }

    if (-not $proc.HasExited) { $proc.Kill() }
    throw "视图 $view 的主窗口未出现"
}

function StopView([System.Diagnostics.Process]$proc) {
    if ($proc.HasExited) { return }
    $proc.CloseMainWindow() | Out-Null
    if (-not $proc.WaitForExit(2000)) { $proc.Kill() }
}

function GetRoot([System.Diagnostics.Process]$proc) {
    return [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
}

function FindElement(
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

function HasTextStartsWith(
    [System.Windows.Automation.AutomationElement]$root,
    [string]$prefix
) {
    foreach ($element in $root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($element.Current.Name.StartsWith($prefix, [StringComparison]::Ordinal)) {
            return $true
        }
    }

    return $false
}

$results = [ordered]@{}

$monitor = StartView 'monitor'
try {
    $root = GetRoot $monitor
    $results['监控页提供适配视图'] = $null -ne (
        FindElement $root ([System.Windows.Automation.ControlType]::Button) '适配地图视图')
    $filter = FindElement $root ([System.Windows.Automation.ControlType]::Edit) '筛选业务态势列表'
    $results['监控页提供业务列表筛选'] = $null -ne $filter
    if ($null -ne $filter) {
        $value = $filter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $value.SetValue('R02')
        Start-Sleep -Milliseconds 500
        $rows = @($root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text)) |
            Where-Object { $_.Current.Name -match '^R\d+\s*·' })
        $results['业务列表筛选只保留匹配车辆'] =
            ($rows.Count -eq 1 -and $rows[0].Current.Name -match '^R02\s*·')
    }
    else {
        $results['业务列表筛选只保留匹配车辆'] = $false
    }
}
finally {
    StopView $monitor
}

$tasks = StartView 'tasks'
try {
    $root = GetRoot $tasks
    $results['任务页显示开始仿真前置说明'] =
        HasTextStartsWith $root '仿真未运行 · 请先点击顶部'
    $results['任务页提供派发模拟任务'] =
        $null -ne (FindElement $root ([System.Windows.Automation.ControlType]::Button) '派发模拟任务')
    $results['任务页状态栏说明任务操作'] =
        HasTextStartsWith $root '先开始仿真再派发模拟任务'
}
finally {
    StopView $tasks
}

$stats = StartView 'stats'
try {
    $root = GetRoot $stats
    $results['统计页显示零数据说明'] =
        HasTextStartsWith $root '暂无完成记录'
    $results['统计页区分失败与取消'] =
        HasTextStartsWith $root '失败 / 取消'
    $results['统计页状态栏说明统计区间'] =
        HasTextStartsWith $root '按 30 s 仿真时间统计'
}
finally {
    StopView $stats
}

$settings = StartView 'settings'
try {
    $root = GetRoot $settings
    $results['设置页提供前往监控页入口'] = $null -ne (
        FindElement $root ([System.Windows.Automation.ControlType]::Button) '前往监控页选择当前操作车辆')
    $results['设置页状态栏说明重置风险'] =
        HasTextStartsWith $root '设置即时生效'
}
finally {
    StopView $settings
}

Write-Host '=== UI 清晰度窗口回归 ==='
$allOk = $true
foreach ($key in $results.Keys) {
    $passed = [bool]$results[$key]
    if (-not $passed) { $allOk = $false }
    Write-Host ("  {0,-34} {1}" -f $key, $(if ($passed) { 'PASS' } else { 'FAIL' }))
}

if (-not $allOk) { exit 1 }
Write-Host 'ALL PASS'
exit 0
