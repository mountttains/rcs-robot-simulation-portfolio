# Stop hook：agent 轮次结束时推送企业微信通知。
# 由 .github/hooks/WechatNotify.json 调用，输入从 stdin 读，stdout 必须保持为空。

$ErrorActionPreference = 'Stop'

# 脚本版本（语义化）。扩展拿它和内置模板比对，判断工作区副本是否为旧版。
# 改动本脚本的行为后请同步递增此版本号，否则升级提醒会错判。
$ScriptVersion = '3.1.0'

$StateFile = Join-Path $env:TEMP 'libiao-copilot-wechatnotify.state'
$LogFile = Join-Path $env:TEMP 'libiao-copilot-wechatnotify.log'

# 扩展在把企微消息注入对话前，会把 prompt 的 SHA-256 追加到这里（只存哈希，不存原文）。
# 命中就说明这一轮的回复已经原路发回企微了，不要再推群通知。
$BridgePromptLedgerFile = Join-Path $env:TEMP 'libiao-copilot-bridge-prompts.jsonl'
$BridgePromptLedgerTtlSeconds = 1800

function Write-WechatNotifyLog([string] $Message) {
	try {
		Add-Content -LiteralPath $LogFile -Value ('[{0}] {1}' -f (Get-Date -Format 'o'), $Message) -Encoding utf8
	} catch { }
}

# 扩展侧用 SHA-256 over UTF-8（先 Trim）计算，两边必须保持一致，否则去重静默失效。
function Get-BridgePromptHash([string] $Text) {
	if ([string]::IsNullOrWhiteSpace($Text)) { return '' }
	$sha = [System.Security.Cryptography.SHA256]::Create()
	try {
		$hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Text.Trim()))
	} finally {
		$sha.Dispose()
	}
	return [System.BitConverter]::ToString($hash).Replace('-', '').ToLowerInvariant()
}

# 命中台账 = 这一轮是从企微发起的，回复已经回给企微，不必再推群通知。
function Test-BridgeInjectedPrompt([string] $Prompt) {
	if ([string]::IsNullOrWhiteSpace($Prompt)) { return $false }
	if (-not (Test-Path -LiteralPath $BridgePromptLedgerFile)) { return $false }
	$target = Get-BridgePromptHash $Prompt
	if ([string]::IsNullOrEmpty($target)) { return $false }
	$now = [datetimeoffset]::UtcNow.ToUnixTimeMilliseconds()
	$ttlMs = [long] $BridgePromptLedgerTtlSeconds * 1000
	try {
		foreach ($line in [System.IO.File]::ReadLines($BridgePromptLedgerFile)) {
			if ([string]::IsNullOrWhiteSpace($line)) { continue }
			try { $record = $line | ConvertFrom-Json } catch { continue }
			if ($null -eq $record -or $record.h -ne $target) { continue }
			$at = [long] 0
			if (-not [long]::TryParse([string] $record.at, [ref] $at)) { $at = 0 }
			if (($now - $at) -le $ttlMs) { return $true }
		}
	} catch { }
	return $false
}

# ---- 可调参数 ----
# 实际值从同目录的 WechatNotify.local.psd1 读取；该文件不入库，缺失时用下列默认值。
# 默认关闭，因此其他成员克隆仓库后不配置也不会发出通知。
$Enabled = $false
$Webhook = ''
$MinDurationSeconds = 600
$SessionSummaryChars = 60

# 正文低于这个字节数就不推送。实测正常结束的轮次正文最少约 1100 字节；
# 一两百字节的多是「收到」「我先看看」这类过渡语，发出去群里只看到一行元信息。
$MinContentBytes = 400

# 企微 markdown_v2 的 content 上限是 4096 字节（不是字符）。
# 留出余量给分页标记、元信息行与 JSON 组装，避免单条刚好压线被服务端截断。
# 为什么不用 text：text 上限只有 2048 字节，实测历史轮次有 20% 超限被静默截断。
$MaxMessageBytes = 3800

$configFile = Join-Path $PSScriptRoot 'WechatNotify.local.psd1'
if (Test-Path -LiteralPath $configFile -PathType Leaf) {
	try {
		$localConfig = Import-PowerShellDataFile -LiteralPath $configFile -ErrorAction Stop
		if ($localConfig.ContainsKey('Enabled')) { $Enabled = [bool] $localConfig.Enabled }
		if ($localConfig.ContainsKey('Webhook')) { $Webhook = [string] $localConfig.Webhook }
		if ($localConfig.ContainsKey('MinDurationSeconds')) { $MinDurationSeconds = [int] $localConfig.MinDurationSeconds }
		if ($localConfig.ContainsKey('SessionSummaryChars')) { $SessionSummaryChars = [int] $localConfig.SessionSummaryChars }
		if ($localConfig.ContainsKey('MaxMessageBytes')) { $MaxMessageBytes = [int] $localConfig.MaxMessageBytes }
	} catch {
		Write-WechatNotifyLog ('读取本地配置失败，已回退默认值：{0}' -f $_.Exception.Message)
	}
}
# ------------------

function Format-Duration([int] $Seconds) {
	# 按时/天分档，否则长耗时会被压成三位数分钟，读的人还得自己换算；
	# 低位为 0 时省略（"3小时" 而不是 "3小时0分"）。
	if ($Seconds -ge 86400) {
		$days = [int][math]::Floor($Seconds / 86400)
		$hours = [int][math]::Floor(($Seconds % 86400) / 3600)
		if ($hours -eq 0) { return '{0}天' -f $days }
		return '{0}天{1}小时' -f $days, $hours
	}
	if ($Seconds -ge 3600) {
		$hours = [int][math]::Floor($Seconds / 3600)
		$minutes = [int][math]::Floor(($Seconds % 3600) / 60)
		if ($minutes -eq 0) { return '{0}小时' -f $hours }
		return '{0}小时{1}分' -f $hours, $minutes
	}
	if ($Seconds -ge 60) {
		$minutes = [int][math]::Floor($Seconds / 60)
		$remSeconds = $Seconds % 60
		if ($remSeconds -eq 0) { return '{0}分' -f $minutes }
		return '{0}分{1}秒' -f $minutes, $remSeconds
	}
	return '{0}秒' -f $Seconds
}

function Get-ModelName($SelectedModel) {
	# selectedModel 形如 { identifier, metadata: { name } }，优先显示名
	if ($null -eq $SelectedModel) { return '' }
	if (-not [string]::IsNullOrWhiteSpace($SelectedModel.metadata.name)) { return [string] $SelectedModel.metadata.name }
	if (-not [string]::IsNullOrWhiteSpace($SelectedModel.identifier)) { return [string] $SelectedModel.identifier }
	return ''
}

function Get-ByteCount([string] $Text) {
	if ([string]::IsNullOrEmpty($Text)) { return 0 }
	return [System.Text.Encoding]::UTF8.GetByteCount($Text)
}

function Split-MarkdownByBytes([string] $Text, [int] $MaxBytes) {
	# 把长回复切成若干条 markdown 消息，尽力保持结构不被撕坏。
	#
	# 为什么不再「压缩重排」：重排必然丢信息（原实现把换行压成空格、每段砍到几百字），
	# 读者拿到的是一份二手摘要，反而比原回复难读。原文本身就是最好的摘要。
	#
	# 切分优先级（从好到差）：
	#   1. 空行（段落边界）—— 用户几乎察觉不到这里断开了
	#   2. 行边界（列表项、标题行）—— 仍然可读，只是少一个空行
	#   3. 硬切（极少见，只在单行或单个代码块本身超限时）
	# 代码块（``` 围栏）内部尽量不作切点：在代码块中间断开会让前后两条都渲染错乱。
	# 但代码块本身超过上限时仍必须切，否则整条会被服务端截断——那不叫保留结构，叫丢内容。
	# 处理方式是为断开处补上闭合围栏、在下一段重新开局，读起来是两个完整代码块。
	if ([string]::IsNullOrWhiteSpace($Text)) { return @() }
	# 单段时也必须返回数组。PowerShell 会把单元素数组展平成元素本身，
	# 于是 `$chunks[0]` 变成取字符串的第一个字符——表现就是整条消息只推出一个字。
	if ((Get-ByteCount $Text) -le $MaxBytes) { return , @($Text) }

	$lines = $Text -split "`n"
	$chunks = [System.Collections.Generic.List[string]]::new()
	$current = [System.Collections.Generic.List[string]]::new()
	# 注意：$currentBytes 必须在循环体里就地维护，不能交给 $flush 去改。
	# PowerShell 的 scriptblock 在自己的作用域里赋值，改了也不会回写父作用域，
	# 于是每切一次 $currentBytes 都归零失败、下一行立刻又触发切分，最终把整段切成碎片。
	$currentBytes = 0
	$inFence = $false
	$fenceMarker = '```'

	# 在当前位置切一刀。若正处于代码块内，先补闭合围栏，并在下一段开头重开。
	# 返回本次切分后应该重置到的字节计数（代码块重开时不是 0）。
	$flush = {
		if ($current.Count -eq 0) { return -1 }
		if ($inFence) {
			$current.Add($fenceMarker)
			$chunks.Add(($current -join "`n").Trim())
			$current.Clear()
			$current.Add($fenceMarker)
			return ((Get-ByteCount $fenceMarker) + 1)
		}
		$chunks.Add(($current -join "`n").Trim())
		$current.Clear()
		return 0
	}

	foreach ($line in $lines) {
		$lineBytes = (Get-ByteCount $line) + 1
		$isFenceLine = $line -match '^\s*(```|~~~)'

		# 单行自己就超限：只能硬切。这是唯一会切断一行的情形。
		if ((-not $inFence) -and $lineBytes -gt $MaxBytes) {
			$resetTo = & $flush
			if ($resetTo -ge 0) { $currentBytes = $resetTo }
			$builder = [System.Text.StringBuilder]::new()
			$used = 0
			foreach ($ch in $line.ToCharArray()) {
				$chBytes = if ([int] $ch -lt 128) { 1 } else { [System.Text.Encoding]::UTF8.GetByteCount([string] $ch) }
				if ($used + $chBytes -gt $MaxBytes) {
					$chunks.Add($builder.ToString())
					[void] $builder.Clear()
					$used = 0
				}
				[void] $builder.Append($ch)
				$used += $chBytes
			}
			if ($builder.Length -gt 0) {
				$current.Add($builder.ToString())
				$currentBytes = $used + 1
			}
			continue
		}

		$wouldOverflow = ($currentBytes + $lineBytes) -gt $MaxBytes
		if ($wouldOverflow -and $current.Count -gt 0) {
			$resetTo = & $flush
			if ($resetTo -ge 0) { $currentBytes = $resetTo }
		}

		$current.Add($line)
		$currentBytes += $lineBytes
		if ($isFenceLine) {
			$inFence = -not $inFence
			if ($inFence) { $fenceMarker = $line.Trim() }
		}
	}

	if ($current.Count -gt 0) { $chunks.Add(($current -join "`n").Trim()) }

	# 清理空块（切点恰好落在空行上会产生空字符串）
	$result = [System.Collections.Generic.List[string]]::new()
	foreach ($chunk in $chunks) {
		if (-not [string]::IsNullOrWhiteSpace($chunk)) { $result.Add($chunk) }
	}
	# 同上：只有一段时 `return $result.ToArray()` 会被展平为字符串，
	# 调用方拿到的就不是数组而是单个字符串，索引后只剩一个字符。
	return , $result.ToArray()
}

function Get-LastCredits($Session) {
	if ($null -eq $Session.requests -or $Session.requests.Count -eq 0) { return $null }
	$value = $Session.requests[-1].copilotCredits
	if ($value -is [valuetype] -and $value -isnot [bool] -and [double]::IsFinite([double] $value) -and $value -ge 0) { return [double] $value }
	return $null
}

function Read-SessionState([string] $LogPath) {
	if ([System.IO.Path]::GetExtension($LogPath) -eq '.json') {
		$text = [System.IO.File]::ReadAllText($LogPath, [System.Text.Encoding]::UTF8)
		return ($text.TrimStart([char] 0xFEFF) | ConvertFrom-Json -AsHashtable)
	}

	$session = $null
	foreach ($line in [System.IO.File]::ReadLines($LogPath)) {
		try { $entry = $line.TrimStart([char] 0xFEFF) | ConvertFrom-Json -AsHashtable } catch { continue }
		if ($entry.kind -eq 0) { $session = $entry.v; continue }
		if ($null -eq $session -or $entry.k -isnot [array]) { continue }
		if ($entry.k.Count -eq 0) {
			if ($entry.kind -eq 1) { $session = $entry.v }
			continue
		}
		$parent = $session
		for ($index = 0; $index -lt $entry.k.Count - 1; $index++) {
			$parent = $parent[$entry.k[$index]]
		}
		$key = $entry.k[-1]
		switch ($entry.kind) {
			1 { $parent[$key] = $entry.v }
			2 {
				$items = [System.Collections.Generic.List[object]]::new()
				$items.AddRange([object[]] $parent[$key])
				if ($entry.Contains('i')) {
					$offset = [int] $entry.i
					$items.RemoveRange($offset, $items.Count - $offset)
				}
				if ($entry.Contains('v')) { $items.AddRange([object[]] $entry.v) }
				$parent[$key] = $items.ToArray()
			}
			3 { $parent.Remove($key) }
		}
	}
	return $session
}

function Get-SessionInfo([string] $TranscriptPath, [string] $SessionId) {
	try {
		# 会话日志与 transcript 同在 <workspaceStorage>/<hash>/ 下，向上找到 chatSessions/<id>.jsonl
		$directory = [System.IO.DirectoryInfo]::new((Split-Path $TranscriptPath -Parent))
		$logPath = $null
		while ($null -ne $directory) {
			$storage = Join-Path $directory.FullName 'chatSessions'
			$candidate = Join-Path $storage ($SessionId + '.jsonl')
			if (Test-Path -LiteralPath $candidate -PathType Leaf) { $logPath = $candidate; break }
			$candidate = Join-Path $storage ($SessionId + '.json')
			if (Test-Path -LiteralPath $candidate -PathType Leaf) { $logPath = $candidate; break }
			$directory = $directory.Parent
		}
		if ($null -eq $logPath) { return $null }

		$session = Read-SessionState $logPath
		return [pscustomobject]@{
			title = [string] $session.customTitle
			selectedModel = Get-ModelName $session.inputState.selectedModel
			credits = Get-LastCredits $session
		}
	} catch {
		Write-WechatNotifyLog ('读取会话信息失败：{0}' -f $_.Exception.Message)
		return $null
	}
}

try {
	# 未启用或未配置 webhook 时静默退出：这是没建本地配置的团队成员的正常状态
	if (-not $Enabled) { exit 0 }
	if ([string]::IsNullOrWhiteSpace($Webhook)) { exit 0 }

	# 调用方按 UTF-8 写 stdin，但 pwsh 在 Windows 下默认按系统代码页（如 936）解码 Console.In。
	# 路径含中文时 transcript_path 会乱码，必须显式用 UTF-8 流读取。
	$reader = [System.IO.StreamReader]::new([Console]::OpenStandardInput(), [System.Text.Encoding]::UTF8)
	$stdin = $reader.ReadToEnd()
	$reader.Dispose()
	if ([string]::IsNullOrWhiteSpace($stdin)) { exit 0 }

	$evt = $stdin.TrimStart([char] 0xFEFF) | ConvertFrom-Json
	if ($evt.hook_event_name -ne 'Stop') { exit 0 }

	$transcriptPath = [string] $evt.transcript_path
	if ([string]::IsNullOrWhiteSpace($transcriptPath)) { exit 0 }
	if (-not (Test-Path -LiteralPath $transcriptPath)) { exit 0 }

	# 只关心 user.message 与 assistant.message：
	# 第一条 user 当会话摘要；最后一条 user 是本轮起点与去重依据；
	# 每次见到新的 user.message 就清空 assistant 累积，于是循环结束时
	# $lastAssistantContent 恰好是本轮（最后一次提问之后）的最终回复。
	$firstUserContent = $null
	$lastUserContent = $null
	$lastUserTimestamp = $null
	$lastAssistantContent = $null
	# 最后一条非空回复是否还带着待执行的工具调用。中途停下时 transcript 里就是这种形态，
	# 此时 content 只是「我先看看…」这类过渡语，推出去等于发了一句废话。
	$lastAssistantHasPendingTools = $false
	foreach ($line in [System.IO.File]::ReadLines($transcriptPath)) {
		if ($line -notmatch '"type"\s*:\s*"(user|assistant)\.message"') { continue }
		try { $entry = $line | ConvertFrom-Json } catch { continue }
		if ($entry.type -eq 'user.message') {
			$content = [string] $entry.data.content
			if ($null -eq $firstUserContent) { $firstUserContent = $content }
			$lastUserContent = $content
			$lastUserTimestamp = ([datetimeoffset] $entry.timestamp).ToString('o')
			$lastAssistantContent = $null
			$lastAssistantHasPendingTools = $false
		} elseif ($entry.type -eq 'assistant.message') {
			$content = [string] $entry.data.content
			if (-not [string]::IsNullOrWhiteSpace($content)) {
				$lastAssistantContent = $content
				$toolRequests = $entry.data.toolRequests
				$lastAssistantHasPendingTools = ($null -ne $toolRequests) -and (@($toolRequests).Count -gt 0)
			}
		}
	}

	if ($null -eq $lastUserTimestamp) { exit 0 }

	if (Test-BridgeInjectedPrompt $lastUserContent) {
		Write-WechatNotifyLog '该轮由企微对话发起，回复已原路返回，跳过群通知'
		exit 0
	}

	$startTime = [datetimeoffset]::Parse($lastUserTimestamp)
	$endTime = [datetimeoffset] $evt.timestamp
	$durationSeconds = [int] ($endTime - $startTime).TotalSeconds

	if ($durationSeconds -lt $MinDurationSeconds) { exit 0 }

	# 本轮还没结束：模型写完这句过渡语后还要继续调工具，最终答复尚未产生。
	# 必须在这里退出且不能写去重状态——否则真正结束时那次 Stop 会被当成重复而跳过。
	if ($lastAssistantHasPendingTools) {
		Write-WechatNotifyLog '本轮还有待执行工具调用，最终答复未产生，跳过本次推送'
		exit 0
	}

	# 同一个 session 的同一轮只通知一次（autopilot 会连续触发多次 Stop）
	$stateKey = '{0}|{1}' -f $evt.session_id, $lastUserTimestamp
	if (Test-Path -LiteralPath $StateFile) {
		try {
			$previous = (Get-Content -LiteralPath $StateFile -Raw -ErrorAction Stop).Trim()
			if ($previous -eq $stateKey) { exit 0 }
		} catch { }
	}
	Set-Content -LiteralPath $StateFile -Value $stateKey -Encoding utf8 -ErrorAction SilentlyContinue

	# 工作区名：脚本位于 <工作区>/.github/hooks/，往上两级即根目录
	$workspaceName = '工作区'
	try {
		$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
		if ($root) { $workspaceName = Split-Path $root -Leaf }
	} catch { }

	$sessionInfo = Get-SessionInfo $transcriptPath ([string] $evt.session_id)

	# 会话标题：给复盘提供「这一整轮在哪个话题下」的上下文。
	# 只保留很短的截断，因为它只是元信息的一个字段，不该抢占正文的注意力。
	$sessionTitle = ''
	if (-not [string]::IsNullOrWhiteSpace($sessionInfo.title)) {
		$sessionTitle = ($sessionInfo.title -replace '\s+', ' ').Trim()
	}
	if (-not $sessionTitle -and -not [string]::IsNullOrWhiteSpace($firstUserContent)) {
		$sessionTitle = ($firstUserContent -replace '\s+', ' ').Trim()
	}
	if ($sessionTitle.Length -gt $SessionSummaryChars) {
		$sessionTitle = $sessionTitle.Substring(0, $SessionSummaryChars) + '…'
	}
	$modelName = ''
	if (-not [string]::IsNullOrWhiteSpace($sessionInfo.selectedModel)) {
		$modelName = $sessionInfo.selectedModel -replace '\s+', ' '
	}
	# 拿不到 Credits 时留空，不在消息里刷一行无信息量的「Credits：未知」
	$credits = ''
	if ($null -ne $sessionInfo.credits) {
		$credits = [math]::Truncate([double] $sessionInfo.credits).ToString('0', [System.Globalization.CultureInfo]::InvariantCulture)
	}

	# 直推原文：不做摘要抽取、不重排、不压缩。
	# 为什么要改：此前按「问题/结果/方案/知识点」四段抽取再重排，每一步都在丢信息
	# （段落被压成单行、每段砍到几百字、正文里的分点被抹平），读者拿到的是二手摘要。
	# 原文本身就是最好的摘要，且模型写回复时已经组织过逻辑，再多一层加工只会变差。
	$bodyText = [string] $lastAssistantContent
	if ([string]::IsNullOrWhiteSpace($bodyText)) { exit 0 }

	# 只做两件无损处理：
	#   1. 统一换行符，避免 CRLF 在企微里显示成多余空行
	#   2. 去掉本地绝对路径前缀，避免把开发机的目录结构发到群里
	$bodyText = $bodyText -replace "`r`n", "`n"
	$bodyText = $bodyText -replace '(?i)[a-z]:\\[^\s`"''）)]*[\\/]', ''
	$bodyText = $bodyText.Trim()
	if ([string]::IsNullOrWhiteSpace($bodyText)) { exit 0 }

	# 内容过短就不发：实测正常结束的轮次正文最少也有 1000 字节，
	# 低于这个量级的多半是「收到」「马上」这类过渡语，
	# 推出去群里只能看到一行元信息，比不发更打扰人。
	if ((Get-ByteCount $bodyText) -lt $MinContentBytes) {
		Write-WechatNotifyLog ('正文仅 {0} 字节，低于门槛 {1}，跳过推送' -f (Get-ByteCount $bodyText), $MinContentBytes)
		exit 0
	}

	# 元信息只留一行，放在最前面：读者需要先知道「这是什么、什么时候、花了多久」。
	# 不再附带工具调用数、改动文件清单——正文里本来就有，重复反而干扰阅读。
	$metaParts = @($workspaceName, $endTime.ToLocalTime().ToString('MM-dd HH:mm'), ('耗时 {0}' -f (Format-Duration $durationSeconds)))
	if ($credits) { $metaParts += ('Credits {0}' -f $credits) }
	if ($modelName) { $metaParts += $modelName }
	$metaLine = '> {0}' -f ($metaParts -join '｜')
	if ($sessionTitle) { $metaLine += ('｜会话：{0}' -f $sessionTitle) }

	# 先把原文切条，第一段前插元信息。
	# 为什么不截断：截断丢的是结论本身，比多发一两条消息代价大得多。
	# 预算要扣掉两条固定开销，否则第一段加上脑袋就压线超限：
	#   元信息行 + 空行，以及（多段时）分页标记行 + 空行
	$overhead = (Get-ByteCount $metaLine) + 2
	$chunkBudget = $MaxMessageBytes - $overhead
	# 分页标记按分 99 段估算（实际远小于此），它的开销一次性扣掉更省事
	$chunkBudget -= 40
	if ($chunkBudget -lt 500) { $chunkBudget = 500 }

	$chunks = Split-MarkdownByBytes $bodyText $chunkBudget
	if ($chunks.Count -eq 0) { exit 0 }

	$messages = [System.Collections.Generic.List[string]]::new()
	for ($i = 0; $i -lt $chunks.Count; $i++) {
		$chunk = $chunks[$i]
		if ($chunks.Count -gt 1) {
			# 多段时标上序号，否则群里看不出还有后续，也看不出是否漏收
			$chunk = ('**〔{0}/{1}〕**' -f ($i + 1), $chunks.Count) + "`n`n" + $chunk
		}
		if ($i -eq 0) { $chunk = $metaLine + "`n`n" + $chunk }
		$messages.Add($chunk)
	}

	foreach ($content in $messages) {
		$body = @{ msgtype = 'markdown_v2'; markdown_v2 = @{ content = $content } } | ConvertTo-Json -Depth 5 -Compress
		$bytes = [System.Text.Encoding]::UTF8.GetBytes($body)
		$response = Invoke-RestMethod -Uri $Webhook -Method Post -ContentType 'application/json; charset=utf-8' `
			-Body $bytes -TimeoutSec 10 -ErrorAction Stop
		if ($response.errcode -eq 0) {
			Write-WechatNotifyLog ('已发送：会话={0} 耗时={1}秒 段={2}/{3} 字节={4}' -f `
				$evt.session_id, $durationSeconds, ($messages.IndexOf($content) + 1), $messages.Count, (Get-ByteCount $content))
		} else {
			Write-WechatNotifyLog ('企业微信返回 errcode={0} errmsg={1}' -f $response.errcode, $response.errmsg)
			break
		}
	}
} catch {
	# hook 报错会污染 stdout 甚至阻塞 agent，一律静默
	Write-WechatNotifyLog ('异常：{0}' -f $_.Exception.Message)
}

exit 0
