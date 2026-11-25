# 批量回归：遍历历史轮次，统计两条消息的字节分布，确认均未接近 markdown_v2 上限。
$ErrorActionPreference = 'Stop'
$tool = Join-Path $PSScriptRoot 'verify-wechat-notify.ps1'
$transcript = $args[0]
if (-not $transcript) {
	$storageRoot = Join-Path $env:APPDATA 'Code/User/workspaceStorage'
	$transcript = Get-ChildItem -Path $storageRoot -Recurse -Filter '*.jsonl' -ErrorAction SilentlyContinue |
		Where-Object { $_.FullName -match 'copilot-chat[\\/]transcripts[\\/]' -and $_.Length -gt 100000 } |
		Sort-Object Length -Descending |
		Select-Object -First 1 -ExpandProperty FullName
}
$stateFile = Join-Path $env:TEMP 'libiao-copilot-wechatnotify.state'
$logFile = Join-Path $env:TEMP 'libiao-copilot-wechatnotify.log'

$rows = [System.Collections.Generic.List[object]]::new()
for ($i = 0; $i -lt 25; $i++) {
	Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
	# 记录跑之前的日志行数，跑完只看新增行来判断本轮是否被跳过
	$logLineCount = if (Test-Path -LiteralPath $logFile) { @(Get-Content -LiteralPath $logFile -Encoding utf8).Count } else { 0 }
	$output = & pwsh -NoProfile -File $tool $transcript $i 2>&1
	$start = ($output | Select-String '渲染轮次起点' | Select-Object -First 1).ToString()
	if (-not $start) { break }
	$b1 = ($output | Select-String '卡1｜(\d+) 字节')
	$b2 = ($output | Select-String '卡2｜(\d+) 字节')
	$card1 = if ($b1) { [int] $b1.Matches.Groups[1].Value } else { 0 }
	$card2 = if ($b2) { [int] $b2.Matches.Groups[1].Value } else { 0 }

	# 判定分三种，不能把「按设计跳过」当成失败：
	#   SENT  正常推送，需核对字节上限
	#   SKIP  被 hook 主动跳过（中途触发 / 正文过短），这是期望行为
	#   FAIL  本该推送却什么都没产出
	# hook 的跳过不写 stdout，只写日志。因此每轮开始前记下日志行数，
	# 跑完后只看新增的日志行——否则历史里任一条「跳过」都会污染后续判定。
	$isSkip = $false
	if (Test-Path -LiteralPath $logFile) {
		$newLines = @(Get-Content -LiteralPath $logFile -Encoding utf8 | Select-Object -Skip $logLineCount)
		$isSkip = @($newLines | Where-Object { $_ -match '还有待执行工具调用|低于门槛' }).Count -gt 0
	}
	$verdict = if ($card1 -gt 0) { 'SENT' } elseif ($isSkip) { 'SKIP' } else { 'FAIL' }

	$rows.Add([pscustomobject]@{
		idx     = $i
		start   = ($start -replace '渲染轮次起点: ', '')
		card1   = $card1
		card2   = $card2
		total   = $card1 + $card2
		verdict = $verdict
	})
}

$rows | Format-Table -AutoSize
$sentCount = @($rows | Where-Object { $_.verdict -eq 'SENT' }).Count
$skipCount = @($rows | Where-Object { $_.verdict -eq 'SKIP' }).Count
$failCount = @($rows | Where-Object { $_.verdict -eq 'FAIL' }).Count
$sentRows = @($rows | Where-Object { $_.verdict -eq 'SENT' })
$maxC1 = ($sentRows.card1 | Measure-Object -Maximum).Maximum
$maxC2 = ($sentRows.card2 | Measure-Object -Maximum).Maximum
$avgTotal = if ($sentRows.Count -gt 0) { [int] ($sentRows.total | Measure-Object -Average).Average } else { 0 }
Write-Host ''
Write-Host ("卡1 最大 {0} 字节，卡2 最大 {1} 字节，推送轮次合计平均 {2} 字节" -f $maxC1, $maxC2, $avgTotal)
Write-Host ("轮次 {0} 个：推送 {1}、跳过 {2}、失败 {3}" -f $rows.Count, $sentCount, $skipCount, $failCount)
Write-Host "上限：markdown_v2 单条 4096 字节；脚本自身预算 3900 字节"
if ($failCount -gt 0) { exit 1 }
