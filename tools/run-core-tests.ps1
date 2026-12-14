param(
    [ValidateSet('Fast', 'Full')]
    [string]$Mode = 'Fast',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$NoBuild,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path `
    $repositoryRoot `
    'tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue)?.Source
if ([string]::IsNullOrWhiteSpace($dotnet)) {
    $dotnet = 'C:\Program Files\dotnet\dotnet.exe'
}

if (-not (Test-Path -LiteralPath $dotnet)) {
    throw "未找到 dotnet：$dotnet"
}

if (-not (Test-Path -LiteralPath $testProject)) {
    throw "未找到 Core 测试项目：$testProject"
}

$arguments = @(
    'test',
    $testProject,
    '-c',
    $Configuration,
    '--logger',
    'console;verbosity=minimal'
)

if ($NoRestore) {
    $arguments += '--no-restore'
}

if ($NoBuild) {
    $arguments += '--no-build'
}

# 长实验必须按稳定性测试基础设施的分类保留在这些命名后缀中。
# 这样快速入口不依赖每个测试文件重复维护 trait，同时不会静默遗漏新增长实验。
if ($Mode -eq 'Fast') {
    $arguments += @(
        '--filter',
        'FullyQualifiedName!~ExperimentTests&FullyQualifiedName!~MatrixTests&FullyQualifiedName!~DiagnosticTests'
    )
}

Write-Host "[core-tests] mode=$Mode configuration=$Configuration"
$stopwatch = [Diagnostics.Stopwatch]::StartNew()
& $dotnet @arguments
$exitCode = $LASTEXITCODE
$stopwatch.Stop()

Write-Host (
    "[core-tests] elapsed={0:0.0}s exit={1}" -f
    $stopwatch.Elapsed.TotalSeconds,
    $exitCode)
exit $exitCode
