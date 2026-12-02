# 接力补单的量测探针：对比「卸货后必回流」与「卸货后直接接力」的产能与空驶。
#
# 判据：同一场景、同一任务序列下，接力版必须完成更多单、空驶里程占比显著更低。
# 反向实验：把 SortingDispatcher.TryHandOffToNextTask 改成恒返回 false 重跑，
# 上面的差值必须消失——否则量到的不是接力的效果。
#
# 用法：pwsh -File tools/verify-relay-throughput.ps1

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)

Write-Host '== 编译 ==' -ForegroundColor Cyan
dotnet build RcsRobotSimulation.sln -v q --nologo
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host '== 运行量测测试 ==' -ForegroundColor Cyan
dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj `
    --filter 'FullyQualifiedName~RelayThroughputProbe' `
    --logger 'console;verbosity=detailed' `
    --nologo

if ($LASTEXITCODE -ne 0) { throw "量测失败，退出码 $LASTEXITCODE" }

Write-Host '== 完成 ==' -ForegroundColor Green
