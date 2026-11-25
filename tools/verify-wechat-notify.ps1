# 离线验证企微 Stop hook 的消息组装：跑真实的 WechatNotify.ps1 代码路径，
# 只把最后的 HTTP 发送替换成落盘，因此验证的是脚本本身而不是一份等价重写。
#
# 为什么需要它：hook 出问题时现象是「消息静默消失/被截断」，不落盘就无从判断
# 是组装错了、超字节了，还是 VS Code 根本没派发。本脚本只覆盖前者。
#
# 用法：pwsh -File tools/verify-wechat-notify.ps1
# 输出：控制台打印每条消息的字节数与段落清单，正文写到 $env:TEMP\notify-out-N.md

$ErrorActionPreference = 'Stop'

$scriptPath = Join-Path (Split-Path $PSScriptRoot -Parent) '.github/hooks/WechatNotify.ps1'
if (-not (Test-Path -LiteralPath $scriptPath)) { throw "找不到 hook 脚本：$scriptPath" }

# 从本工作区的会话存储里找 transcript；找不到就报错，避免拿空数据跑出假绿。
# 优先挑「末尾带四段摘要」的会话——那才是 hook 真正服务的输入形态；
# 只带一句回复的会话渲染出来必然是兜底分支，测了也说明不了结构对不对。
$storageRoot = Join-Path $env:APPDATA 'Code/User/workspaceStorage'
$candidates = Get-ChildItem -Path $storageRoot -Recurse -Filter '*.jsonl' -ErrorAction SilentlyContinue |
	Where-Object { $_.FullName -match 'copilot-chat[\\/]transcripts[\\/]' -and $_.Length -gt 20000 } |
	Sort-Object LastWriteTime -Descending

$transcript = $null
if ($args.Count -gt 0 -and (Test-Path -LiteralPath $args[0])) {
	$transcript = $args[0]
} else {
	foreach ($candidate in $candidates) {
		$seenSections = $false
		foreach ($line in [System.IO.File]::ReadLines($candidate.FullName)) {
			if ($line -notmatch '"type"\s*:\s*"assistant\.message"') { continue }
			if ($line -match '解决结果' -and $line -match '知识点') { $seenSections = $true; break }
		}
		if ($seenSections) { $transcript = $candidate.FullName; break }
	}
	# 没有带摘要的会话时退回最新的，至少能验证兜底分支不崩
	if (-not $transcript -and $candidates) { $transcript = $candidates[0].FullName }
}
if (-not $transcript) { throw "找不到 transcript，无法离线验证：$storageRoot" }

$harness = Join-Path $env:TEMP 'WechatNotify.harness.ps1'
$source = [System.IO.File]::ReadAllText($scriptPath, [System.Text.Encoding]::UTF8)

# 1) 强制启用、放开耗时门槛，让脚本走到组装逻辑
$source = $source -replace '(?m)^\$Enabled = \$false', '$Enabled = $true'
$source = $source -replace '(?m)^\$Webhook = ''''\s*$', '$Webhook = ''https://example.invalid/hook'''
$source = $source -replace '(?m)^\$MinDurationSeconds = 600', '$MinDurationSeconds = 0'

# 工作区名由 $PSScriptRoot 反推，而 harness 被复制到 TEMP，反推出来会是 AppData。
# 直接注入真实工作区名，避免验证输出里的项目名是假的。
$workspaceDirName = Split-Path (Split-Path $PSScriptRoot -Parent) -Leaf
$source = $source.Replace(
	'if ($root) { $workspaceName = Split-Path $root -Leaf }',
	('if ($root) { $workspaceName = ''' + $workspaceDirName + ''' }')
)

# 2) 把 HTTP 发送整体替换为落盘。用正则定位 foreach 块，保持其余逻辑原样。
$sendPattern = '(?s)\tforeach \(\$content in \$messages\) \{.*?\r?\n\t\}\r?\n\} catch \{'
if ($source -notmatch $sendPattern) { throw '未能定位发送块，脚本结构可能已改动，请同步更新本验证脚本' }

$replacement = @'
	$index = 0
	foreach ($content in $messages) {
		$index++
		$outFile = Join-Path $env:TEMP ('notify-out-{0}.md' -f $index)
		[System.IO.File]::WriteAllText($outFile, $content, [System.Text.Encoding]::UTF8)
		$reportFile = Join-Path $env:TEMP 'notify-report.txt'
		Add-Content -LiteralPath $reportFile -Value ('卡{0}｜{1} 字节｜{2} 行｜{3}' -f $index, (Get-ByteCount $content), ($content -split "`n").Count, $outFile)
	}
} catch {
'@
$source = [regex]::Replace($source, $sendPattern, $replacement)

# 2b) 清理上次遗留的分段输出，避免本次只发 1 条时看到旧的第 2、3 条
Get-ChildItem -Path $env:TEMP -Filter 'notify-out-*.md' -ErrorAction SilentlyContinue | Remove-Item -Force

# 3) 事件改从文件注入。为什么不用管道喂 stdin：hook 里读的是
#    Console.OpenStandardInput，在同进程管道下拿不到数据会直接挂住，
#    看上去就是「验证卡死」，很容易被误判成 hook 本身出问题。
$stdinPattern = '(?s)\t\$reader = \[System\.IO\.StreamReader\]::new\(\[Console\]::OpenStandardInput\(\), \[System\.Text\.Encoding\]::UTF8\)\r?\n\t\$stdin = \$reader\.ReadToEnd\(\)\r?\n\t\$reader\.Dispose\(\)'
if ($source -match $stdinPattern) {
	$source = [regex]::Replace($source, $stdinPattern, "`t`$stdin = [System.IO.File]::ReadAllText(`$env:NOTIFY_EVT_FILE, [System.Text.Encoding]::UTF8)")
} else {
	throw '未能定位 stdin 读取块，脚本结构可能已改动，请同步更新本验证脚本'
}

[System.IO.File]::WriteAllText($harness, $source, [System.Text.Encoding]::UTF8)

# 4) 清掉去重状态与上次输出，保证本次确实执行
foreach ($stale in @('libiao-copilot-wechatnotify.state', 'notify-report.txt', 'notify-out-1.md', 'notify-out-2.md')) {
	Remove-Item -LiteralPath (Join-Path $env:TEMP $stale) -ErrorAction SilentlyContinue
}

# 5) 选定要渲染的轮次：$args[1] 是从末尾数起的序号，0 = 最后一轮。
#    这里严格按序号取，不再做「优先找带四段摘要的轮次」之类的猜测——
#    hook 现在直推原文，任何一轮都是合法输入，加了猜测只会让调用方拿到的
#    不是它点名的那一轮（上一版就因此出现「验证的轮次和断言的原文不是同一个」）。
$turnIndex = 0
if ($args.Count -gt 1) { $turnIndex = [int] $args[1] }

$turnStarts = [System.Collections.Generic.List[string]]::new()
foreach ($line in [System.IO.File]::ReadLines($transcript)) {
	if ($line -notmatch '"type"\s*:\s*"user\.message"') { continue }
	$tsMatch = [regex]::Match($line, '"timestamp"\s*:\s*"([^"]+)"')
	if ($tsMatch.Success) { $turnStarts.Add($tsMatch.Groups[1].Value) }
}
if ($turnStarts.Count -eq 0) { throw '该 transcript 里没有 user.message' }
if ($turnIndex -ge $turnStarts.Count) { throw ("轮次序号 {0} 越界，该会话只有 {1} 轮" -f $turnIndex, $turnStarts.Count) }

$lastUserTs = $turnStarts[$turnStarts.Count - 1 - $turnIndex]

$startAt = [datetimeoffset]::Parse($lastUserTs, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind)
Write-Host ("渲染轮次起点: {0}" -f $startAt.ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss'))

# 6) 把 transcript 截断到该轮起点再交给 hook。
#    为什么必须截断：hook 取的是「最后一条 user.message 之后的最终回复」，
#    喂完整 transcript 只会渲染到当前还在进行中的那一轮，永远测不到历史轮次的结构。
$truncated = Join-Path $env:TEMP 'notify-transcript.jsonl'
$writer = [System.IO.StreamWriter]::new($truncated, $false, [System.Text.UTF8Encoding]::new($false))
$reachedTarget = $false
try {
	foreach ($line in [System.IO.File]::ReadLines($transcript)) {
		if ($line -match '"type"\s*:\s*"user\.message"') {
			if ($reachedTarget) { break }
			$tsMatch = [regex]::Match($line, '"timestamp"\s*:\s*"([^"]+)"')
			if ($tsMatch.Success -and $tsMatch.Groups[1].Value -eq $lastUserTs) { $reachedTarget = $true }
		}
		if ($reachedTarget) { $writer.WriteLine($line) }
	}
} finally { $writer.Dispose() }
if (-not $reachedTarget) { throw "未能在 transcript 中定位轮次起点 $lastUserTs" }

# 自证：报告截断产物里「本轮最终正文」到底是多少字节。
# 没有这行，出现「推送 151 字节但原始回复有 3299 字节」时无从判断是 hook 取错了
# 还是验证脚本截错了，只能靠猜。
$probeBody = ''
foreach ($line in [System.IO.File]::ReadLines($truncated)) {
	if ($line -notmatch '"type"\s*:\s*"assistant\.message"') { continue }
	try { $probeEntry = $line | ConvertFrom-Json } catch { continue }
	$probeContent = [string] $probeEntry.data.content
	if (-not [string]::IsNullOrWhiteSpace($probeContent)) { $probeBody = $probeContent }
}
Write-Host ("截断产物中本轮最终正文: {0} 字节" -f [System.Text.Encoding]::UTF8.GetByteCount($probeBody))

$evt = [pscustomobject]@{
	hook_event_name = 'Stop'
	session_id      = 'offline-verify-session'
	transcript_path = $truncated
	timestamp       = $startAt.AddMinutes(30).ToString('o')
}
$evtFile = Join-Path $env:TEMP 'notify-evt.json'
[System.IO.File]::WriteAllText($evtFile, ($evt | ConvertTo-Json -Compress), [System.Text.Encoding]::UTF8)

Write-Host ("transcript: {0}" -f $transcript)
$env:NOTIFY_EVT_FILE = $evtFile
& $harness

# 6) 结果判定：必须至少产出一条消息，且不得超过 markdown_v2 的 4096 字节
$reportFile = Join-Path $env:TEMP 'notify-report.txt'
if (-not (Test-Path -LiteralPath $reportFile)) {
	Write-Host 'FAIL：没有产出任何消息，脚本可能在早期退出'
	exit 1
}

Get-Content -LiteralPath $reportFile -Encoding utf8
$failures = 0
foreach ($line in [System.IO.File]::ReadAllLines($reportFile, [System.Text.Encoding]::UTF8)) {
	if ($line -notmatch '卡(\d)｜(\d+) 字节') { continue }
	$cardNo = $Matches[1]
	$bytes = [int] $Matches[2]
	if ($bytes -gt 4096) { Write-Host ("FAIL：卡{0} {1} 字节，超过 markdown_v2 上限 4096" -f $cardNo, $bytes); $failures++ }
	if ($bytes -lt 50) { Write-Host ("FAIL：卡{0} 仅 {1} 字节，内容异常" -f $cardNo, $bytes); $failures++ }
}

if ($failures -gt 0) { Write-Host "FAIL：$failures 项不达标"; exit 1 }
Write-Host 'PASS：消息已生成，字节数均在 markdown_v2 上限内'
