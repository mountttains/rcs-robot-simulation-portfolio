# 验证新增的两道保护：中途触发跳过、正文过短跳过。
#
# 为什么用合成 transcript 而不挑历史轮次：本会话仍在持续写入，轮次序号会随新消息漂移，
# 「倒数第 N 轮」上一分钟和下一分钟指向的不是同一轮，跑出来的结论不可复现。
# 合成数据只有两个变量在变（有没有 toolRequests、正文多长），结论稳定且直指代码路径。
$ErrorActionPreference = 'Stop'
$tool = Join-Path $PSScriptRoot 'verify-wechat-notify.ps1'
$stateFile = Join-Path $env:TEMP 'libiao-copilot-wechatnotify.state'

function New-Transcript([string] $Path, [string] $FinalContent, [bool] $FinalHasToolRequests) {
	$lines = [System.Collections.Generic.List[string]]::new()

	$user = [ordered]@{
		type      = 'user.message'
		timestamp = '2026-11-25T01:00:00.000Z'
		data      = @{ content = '合成用例：请帮我看看这个问题' }
	}
	$lines.Add(($user | ConvertTo-Json -Depth 6 -Compress))

	$toolStart = [ordered]@{
		type      = 'tool.execution_start'
		timestamp = '2026-11-25T01:05:00.000Z'
		data      = @{ toolName = 'read_file'; arguments = @{ filePath = 'src/a.cs' } }
	}
	$lines.Add(($toolStart | ConvertTo-Json -Depth 6 -Compress))

	$assistData = [ordered]@{ content = $FinalContent }
	if ($FinalHasToolRequests) { $assistData['toolRequests'] = @(@{ toolName = 'run_in_terminal' }) }
	$assist = [ordered]@{
		type      = 'assistant.message'
		timestamp = '2026-11-25T01:10:00.000Z'
		data      = $assistData
	}
	$lines.Add(($assist | ConvertTo-Json -Depth 6 -Compress))

	[System.IO.File]::WriteAllLines($Path, $lines, [System.Text.UTF8Encoding]::new($false))
}

$longBody = "## 结论`n`n" + ('这是一段用于测试的正文内容，长度足以超过推送门槛。' * 20) + "`n"
$shortBody = '收到，我先看看。'

$workDir = Join-Path $env:TEMP 'wechat-skip-cases'
if (Test-Path $workDir) { Remove-Item $workDir -Recurse -Force }
New-Item -ItemType Directory -Path $workDir -Force | Out-Null

$cases = @(
	[pscustomobject]@{ Name = 'mid-turn'; Content = $longBody; HasTools = $true; ExpectSkip = $true; Label = '中途触发（带 toolRequests）' }
	[pscustomobject]@{ Name = 'short'; Content = $shortBody; HasTools = $false; ExpectSkip = $true; Label = '已结束但正文仅 9 字符' }
	[pscustomobject]@{ Name = 'normal'; Content = $longBody; HasTools = $false; ExpectSkip = $false; Label = '已结束且正文足够长' }
)

$failures = 0
foreach ($case in $cases) {
	$path = Join-Path $workDir ($case.Name + '.jsonl')
	New-Transcript -Path $path -FinalContent $case.Content -FinalHasToolRequests $case.HasTools

	Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
	Get-ChildItem -Path $env:TEMP -Filter 'notify-out-*.md' -ErrorAction SilentlyContinue | Remove-Item -Force

	$output = & pwsh -NoProfile -File $tool $path 0 2>&1
	$sent = @($output | Where-Object { $_ -match '卡\d+｜' }).Count
	$skipped = $output -match 'FAIL：没有产出任何消息'

	$ok = if ($case.ExpectSkip) { ($sent -eq 0) -and $skipped } else { $sent -gt 0 }
	$mark = if ($ok) { 'PASS' } else { 'FAIL' }
	if (-not $ok) { $failures++ }
	Write-Host ('{0}  {1}  实发 {2} 条，预期{3}' -f $mark, $case.Label, $sent, $(if ($case.ExpectSkip) { '跳过' } else { '发送' }))
}

Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
if ($failures -gt 0) { Write-Host "FAIL：$failures 项不符合预期"; exit 1 }
Write-Host 'PASS：中途触发与过短正文均被正确跳过，正常轮次照常推送'
