<#
.SYNOPSIS
    为 Visual Studio 2026 安装「.NET 桌面开发」工作负载。

.DESCRIPTION
    用于修复 Visual Studio 内构建报 MSB4236（The SDK 'Microsoft.NET.Sdk' specified
    could not be found）的问题：VS 实例当前只装了 CoreEditor，缺少工作负载自带的
    Microsoft.NET.Sdk 副本。

    本脚本必须以管理员身份运行。它会：
      1. 校验管理员权限；
      2. 通过 vswhere 定位 VS 实例并检查目标工作负载是否已装；
      3. 调用 VS 安装器 setup.exe modify 追加工作负载（passive 进度界面，不自动重启）；
      4. 轮询等待安装完成，最多 90 分钟；
      5. 用 VS 自带的 MSBuild 编译解决方案做端到端验证。

.PARAMETER SolutionPath
    用于最终验证的解决方案路径，默认是本仓库根目录的 RcsRobotSimulation.sln。

.PARAMETER Quiet
    全静默安装，不显示进度界面。默认显示进度界面（--passive）。

.PARAMETER IncludeRecommended
    同时安装该工作负载的推荐组件。默认只装必需组件。

.PARAMETER SkipBuildVerification
    跳过安装后的 MSBuild 编译验证。

.EXAMPLE
    # 在「以管理员身份运行」的 PowerShell 中执行：
    & "D:\Projects\RcsRobotSimulation\tools\install-vs-desktop-workload.ps1"

.EXAMPLE
    # 全静默 + 跳过验证，适合无人值守：
    & "D:\Projects\RcsRobotSimulation\tools\install-vs-desktop-workload.ps1" -Quiet -SkipBuildVerification
#>
[CmdletBinding()]
param(
    [string]$SolutionPath,
    [switch]$Quiet,
    [switch]$IncludeRecommended,
    [switch]$SkipBuildVerification
)

$ErrorActionPreference = 'Stop'

# PowerShell 5.1 在 -File 模式下，param 默认值求值时 $PSScriptRoot 尚未赋值，
# 因此这里延迟到脚本体内计算，避免 Split-Path 收到空字符串。
if ([string]::IsNullOrWhiteSpace($SolutionPath)) {
    $scriptRoot = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $SolutionPath = Join-Path (Split-Path $scriptRoot -Parent) 'RcsRobotSimulation.sln'
}

$workloadId = 'Microsoft.VisualStudio.Workload.ManagedDesktop'
$vswhere = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe'
$maxWaitMinutes = 90

function Write-Step([string]$Text) { Write-Host "==> $Text" -ForegroundColor Cyan }
function Write-Pass([string]$Text) { Write-Host "[PASS] $Text" -ForegroundColor Green }
function Write-Warn2([string]$Text) { Write-Host "[WARN] $Text" -ForegroundColor Yellow }
function Write-Fail([string]$Text) { Write-Host "[FAIL] $Text" -ForegroundColor Red }

# ---------------------------- 1. 管理员权限 ----------------------------
Write-Step '检查管理员权限'
$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Fail '当前会话不是管理员，VS 安装器必须提权。'
    Write-Host '       请以管理员身份打开 PowerShell，然后执行下面这条命令：' -ForegroundColor Yellow
    Write-Host "       powershell.exe -ExecutionPolicy Bypass -File `"$PSCommandPath`"" -ForegroundColor Yellow
    Write-Host '       （本机 PowerShell 5.1 的默认执行策略是 Restricted，需显式 Bypass）' -ForegroundColor DarkGray
    exit 1
}
Write-Pass "已具备管理员权限（$([Security.Principal.WindowsIdentity]::GetCurrent().Name)）"

# ---------------------------- 2. 定位 VS 实例 ----------------------------
Write-Step '定位 Visual Studio 实例'
if (-not (Test-Path $vswhere)) {
    Write-Fail "找不到 vswhere：$vswhere"
    Write-Host '       说明本机未安装 Visual Studio，或安装位置非标准。' -ForegroundColor Yellow
    exit 1
}

$instance = @(
    & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.CoreEditor -format json |
        ConvertFrom-Json
) | Select-Object -First 1

if ($null -eq $instance) {
    Write-Fail '未检测到可修改的 Visual Studio 实例。'
    exit 1
}
Write-Pass "$($instance.displayName) $($instance.installationVersion)"
Write-Host "       路径: $($instance.installationPath)" -ForegroundColor DarkGray

$installerDir = Split-Path $vswhere -Parent
$setupExe = Join-Path $installerDir 'setup.exe'
if (-not (Test-Path $setupExe)) {
    Write-Fail "找不到 VS 安装器：$setupExe"
    exit 1
}

# ---------------------------- 3. 是否已安装 ----------------------------
Write-Step "检查工作负载 $workloadId"
$alreadyInstalled = & $vswhere -latest -products * -requires $workloadId -property installationPath
$sdkProbePath = Join-Path $instance.installationPath 'MSBuild\Sdks\Microsoft.NET.Sdk\Sdk'
$sdkProbeExists = Test-Path $sdkProbePath

if ($alreadyInstalled -and $sdkProbeExists) {
    Write-Pass '工作负载与 Microsoft.NET.Sdk 均已存在，无需安装。'
} elseif ($alreadyInstalled) {
    Write-Warn2 '工作负载已登记，但 MSBuild\Sdks\Microsoft.NET.Sdk\Sdk 不存在；将尝试修复安装。'
}

# ---------------------------- 4. 执行安装 ----------------------------
$needsInstall = -not ($alreadyInstalled -and $sdkProbeExists)
if ($needsInstall) {
    $arguments = @(
        'modify',
        '--installPath', $instance.installationPath,
        '--add', $workloadId,
        '--norestart'
    )
    if ($IncludeRecommended) { $arguments += '--includeRecommended' }
    if ($Quiet) { $arguments += '--quiet' } else { $arguments += '--passive' }

    Write-Step '调用 VS 安装器追加工作负载'
    Write-Host "       命令: `"$setupExe`" $($arguments -join ' ')" -ForegroundColor DarkGray
    Write-Host '       首次安装需下载数 GB 组件，请保持联网并耐心等待（最长等待 90 分钟）。' -ForegroundColor Yellow

    $startedAt = Get-Date
    $process = Start-Process -FilePath $setupExe -ArgumentList $arguments -Wait -PassThru
    $exitCode = $process.ExitCode
    Write-Host "       安装器退出码: $exitCode（耗时 $([Math]::Round(((Get-Date) - $startedAt).TotalMinutes, 1)) 分钟）"

    # 0 = 成功；3010 = 成功但需重启；1602 = 用户取消；5007 = 被策略阻止。
    if ($exitCode -eq 1602) {
        Write-Fail '安装被取消（退出码 1602）。'
        exit 1
    }
    if ($exitCode -eq 5007) {
        Write-Fail '安装被系统策略阻止（退出码 5007）。'
        exit 1
    }
    if ($exitCode -ne 0 -and $exitCode -ne 3010) {
        Write-Fail "安装器返回非预期退出码 $exitCode。"
        Write-Host '       可打开 Visual Studio Installer 图形界面查看详细错误。' -ForegroundColor Yellow
        exit 1
    }

    # 安装器偶尔先返回、后台继续落地文件，轮询确认真实完成。
    Write-Step '等待 Microsoft.NET.Sdk 落地'
    $deadline = (Get-Date).AddMinutes($maxWaitMinutes)
    while (-not (Test-Path $sdkProbePath)) {
        if ((Get-Date) -gt $deadline) {
            Write-Fail "等待超时（$maxWaitMinutes 分钟），$sdkProbePath 仍不存在。"
            exit 1
        }
        Start-Sleep -Seconds 5
    }
    Write-Pass "已生成 $sdkProbePath"

    if ($exitCode -eq 3010) {
        Write-Warn2 '安装器要求重启系统。建议重启后再在 VS 内构建。'
    }
}

# ---------------------------- 5. 端到端验证 ----------------------------
if (-not $SkipBuildVerification) {
    Write-Step '用 VS 自带 MSBuild 编译解决方案验证'
    if (-not (Test-Path $SolutionPath)) {
        Write-Warn2 "找不到解决方案：$SolutionPath（跳过验证）"
        exit 0
    }

    $msbuild = Join-Path $instance.installationPath 'MSBuild\Current\Bin\MSBuild.exe'
    if (-not (Test-Path $msbuild)) {
        Write-Fail "找不到 MSBuild：$msbuild"
        exit 1
    }

    & $msbuild $SolutionPath -t:Build -v:m -nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Fail "MSBuild 构建失败（退出码 $LASTEXITCODE）。"
        exit 1
    }
    Write-Pass 'VS MSBuild 编译通过，MSB4236 已修复。'
}

Write-Host ''
Write-Pass '全部完成。可以在 Visual Studio 2026 中按 F5 运行 RobotSim.WinForms。'
exit 0
