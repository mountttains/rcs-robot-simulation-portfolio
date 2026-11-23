# PostToolUse hook：在关键节点推送「阶段进展」到企业微信，用于过程跟进与 review。
#
# 为什么需要它：Stop hook 只在整轮答复结束时发一次。若一轮里跑了很长的多步计划，
# 用户只能看到最终结果，看不出过程中做过哪些取舍、走过哪些弯路。
# 本脚本在阶段边界发一条简短进展，让 review 能跟上过程而不是只看结论。
#
# 设计取舍：
#   1. 只认「对 review 有信息量」的节点，不逐工具推送，否则一轮几十次调用会刷屏。
#   2. 阶段进展优先取模型自己写的 todo 完成项（manage_todo_list 已完成状态），
#      那是唯一同时具备「阶段边界」和「人话描述」的信号。
#   3. 双限流：同一轮内最小间隔 + 每轮最大条数，避免异常循环把群刷爆。
#   4. 任何异常都必须静默退出 0，stdout 保持为空，绝不阻塞工具调用。

$ErrorActionPreference = 'Stop'

# 脚本版本。改动行为后递增，便于与扩展内置模板比对。
$ScriptVersion = '1.0.0'

$StateDir = Join-Path $env:TEMP 'libiao-copilot-wechatprogress'
$LogFile = Join-Path $env:TEMP 'libiao-copilot-wechatprogress.log'

# ---- 可调参数 ----
# 实际值从同目录的 WechatNotify.local.psd1 读取，与 Stop hook 共用一份配置。
$Enabled = $false
$Webhook = ''
$MinIntervalSeconds = 120      # 同一轮内两条进展的最小间隔
$MaxMessagesPerTurn = 6        # 同一轮最多推送条数
$ProgressMinDurationSeconds = 60  # 本轮已持续时间低于此值不发（短任务无需过程通报）
# ------------------

function Write-ProgressLog([string] $Message) {
	try {
		Add-Content -LiteralPath $LogFile -Value ('[{0}] {1}' -f (Get-Date -Format 'o'), $Message) -Encoding utf8
	} catch { }
}

$configFile = Join-Path $PSScriptRoot 'WechatNotify.local.psd1'
if (Test-Path -LiteralPath $configFile -PathType Leaf) {
	try {
		$localConfig = Import-PowerShellDataFile -LiteralPath $configFile -ErrorAction Stop
		if ($localConfig.ContainsKey('Enabled')) { $Enabled = [bool] $localConfig.Enabled }
		if ($localConfig.ContainsKey('Webhook')) { $Webhook = [string] $localConfig.Webhook }
		if ($localConfig.ContainsKey('ProgressMinIntervalSeconds')) { $MinIntervalSeconds = [int] $localConfig.ProgressMinIntervalSeconds }
		if ($localConfig.ContainsKey('ProgressMaxMessagesPerTurn')) { $MaxMessagesPerTurn = [int] $localConfig.ProgressMaxMessagesPerTurn }
		if ($localConfig.ContainsKey('ProgressMinDurationSeconds')) { $ProgressMinDurationSeconds = [int] $localConfig.ProgressMinDurationSeconds }
	} catch {
		Write-ProgressLog ('读取本地配置失败，已回退默认值：{0}' -f $_.Exception.Message)
	}
}

# 本轮已经发过「企微桥接注入」的提示时不要再发进展（那条回复已原路返回企微）。
$BridgePromptLedgerFile = Join-Path $env:TEMP 'libiao-copilot-bridge-prompts.jsonl'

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

function Test-BridgeInjectedPrompt([string] $Prompt, [int] $TtlSeconds = 1800) {
	if ([string]::IsNullOrWhiteSpace($Prompt)) { return $false }
	if (-not (Test-Path -LiteralPath $BridgePromptLedgerFile)) { return $false }
	$target = Get-BridgePromptHash $Prompt
	if ([string]::IsNullOrEmpty($target)) { return $false }
	$now = [datetimeoffset]::UtcNow.ToUnixTimeMilliseconds()
	$ttlMs = [long] $TtlSeconds * 1000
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

# ---------------------- transcript 读取 ----------------------

function Read-TurnContext([string] $TranscriptPath) {
	# 返回本轮（最后一条 user.message 之后）的起始时间与用户诉求，供进展消息带上下文。
	$result = [pscustomobject]@{
		StartTimestamp   = $null
		LastUserContent  = ''
		ToolCallsInTurn  = 0
	}
	try {
		foreach ($line in [System.IO.File]::ReadLines($TranscriptPath)) {
			if ($line -notmatch '"type"\s*:\s*"(user|assistant)\.(message|turn_start)"') { continue }
			try { $entry = $line | ConvertFrom-Json } catch { continue }
			if ($entry.type -eq 'user.message') {
				$result.StartTimestamp = [datetimeoffset] $entry.timestamp
				$result.LastUserContent = [string] $entry.data.content
				$result.ToolCallsInTurn = 0
			} elseif ($entry.type -eq 'assistant.turn_start') {
				$result.ToolCallsInTurn++
			}
		}
	} catch {
		Write-ProgressLog ('读取 transcript 失败：{0}' -f $_.Exception.Message)
	}
	return $result
}

# ---------------------- 进展内容提取 ----------------------

function Get-TodoProgress($ToolInput) {
	# manage_todo_list 的输入是完整清单，直接取已完成项作为阶段成果。
	# 已完成的项最能说明「这一步交付了什么」，且天然是人话描述。
	if ($null -eq $ToolInput -or $null -eq $ToolInput.todoList) { return $null }

	$completed = @()
	$inProgress = @()
	foreach ($item in $ToolInput.todoList) {
		if ($null -eq $item) { continue }
		$title = [string] $item.title
		if ([string]::IsNullOrWhiteSpace($title)) { continue }
		switch ([string] $item.status) {
			'completed' { $completed += $title }
			'in-progress' { $inProgress += $title }
		}
	}

	if ($completed.Count -eq 0 -and $inProgress.Count -eq 0) { return $null }
	return [pscustomobject]@{
		Completed  = $completed
		InProgress = $inProgress
	}
}

function Get-CommandSignificance($ToolInput) {
	# 少量「一次执行就代表一个阶段结论」的命令，值得单独通报。
	# 只匹配有里程碑意义的：构建、测试、推送。普通的 grep/cat 不在其列。
	if ($null -eq $ToolInput) { return $null }
	$command = [string] $ToolInput.command
	if ([string]::IsNullOrWhiteSpace($command)) { return $null }

	if ($command -match 'dotnet\s+test') { return '运行单元测试' }
	if ($command -match 'dotnet\s+build') { return '编译解决方案' }
	if ($command -match 'git\s+push') { return '推送远端' }
	if ($command -match 'git\s+commit') { return '创建提交' }
	return $null
}

# ---------------------- 限流 ----------------------

function Get-TurnStatePath([string] $SessionId, [string] $StartTimestamp) {
	# 按「会话 + 本轮起始时间」分文件：新一轮自动获得全新配额，无需清理。
	$key = Get-BridgePromptHash ('{0}|{1}' -f $SessionId, $StartTimestamp)
	if ([string]::IsNullOrEmpty($key)) { $key = 'unknown' }
	return Join-Path $StateDir ($key.Substring(0, [Math]::Min(32, $key.Length)) + '.json')
}

function Test-ProgressBudget([string] $StatePath, [int] $MinInterval, [int] $MaxMessages) {
	# 返回是否允许发送；允许时同时把本次发送记入配额。
	$now = [datetimeoffset]::UtcNow
	$state = $null
	if (Test-Path -LiteralPath $StatePath) {
		try { $state = Get-Content -LiteralPath $StatePath -Raw | ConvertFrom-Json } catch { $state = $null }
	}
	if ($null -eq $state) {
		$state = [pscustomobject]@{ Count = 0; LastAt = '' }
	}

	if ([int] $state.Count -ge $MaxMessages) { return $false }

	if (-not [string]::IsNullOrWhiteSpace([string] $state.LastAt)) {
		try {
			$last = [datetimeoffset]::Parse([string] $state.LastAt)
			if (($now - $last).TotalSeconds -lt $MinInterval) { return $false }
		} catch { }
	}

	$state.Count = [int] $state.Count + 1
	$state.LastAt = $now.ToString('o')
	try {
		if (-not (Test-Path -LiteralPath $StateDir)) { New-Item -ItemType Directory -Path $StateDir -Force | Out-Null }
		Set-Content -LiteralPath $StatePath -Value ($state | ConvertTo-Json -Compress) -Encoding utf8
	} catch { }
	return $true
}

function Format-Elapsed([double] $Seconds) {
	if ($Seconds -ge 3600) { return '{0:0.#}小时' -f ($Seconds / 3600.0) }
	if ($Seconds -ge 60) { return '{0:0}分' -f [Math]::Floor($Seconds / 60.0) }
	return '{0:0}秒' -f $Seconds
}

# ---------------------- 主流程 ----------------------

try {
	if (-not $Enabled) { exit 0 }
	if ([string]::IsNullOrWhiteSpace($Webhook)) { exit 0 }

	# 与 Stop hook 同样的坑：pwsh 默认按系统代码页解析 Console.In，中文路径会乱码。
	$reader = [System.IO.StreamReader]::new([Console]::OpenStandardInput(), [System.Text.Encoding]::UTF8)
	$stdin = $reader.ReadToEnd()
	$reader.Dispose()
	if ([string]::IsNullOrWhiteSpace($stdin)) { exit 0 }

	$evt = $stdin.TrimStart([char] 0xFEFF) | ConvertFrom-Json
	if ($evt.hook_event_name -ne 'PostToolUse') { exit 0 }

	$toolName = [string] $evt.tool_name
	$toolInput = $evt.tool_input

	# 只处理有阶段含义的两类工具，其余立刻退出，避免无谓 I/O。
	if ($toolName -ne 'manage_todo_list' -and $toolName -ne 'run_in_terminal') { exit 0 }

	$transcriptPath = [string] $evt.transcript_path
	if ([string]::IsNullOrWhiteSpace($transcriptPath)) { exit 0 }
	if (-not (Test-Path -LiteralPath $transcriptPath)) { exit 0 }

	$context = Read-TurnContext $transcriptPath
	if ($null -eq $context.StartTimestamp) { exit 0 }

	# 企微对话发起的轮次，回复已原路返回，不再重复推群。
	if (Test-BridgeInjectedPrompt $context.LastUserContent) { exit 0 }

	$now = [datetimeoffset]::UtcNow
	$elapsedSeconds = ($now - $context.StartTimestamp.ToUniversalTime()).TotalSeconds
	if ($elapsedSeconds -lt $ProgressMinDurationSeconds) { exit 0 }

	# 组装进展正文
	$headline = $null
	$detail = @()

	if ($toolName -eq 'manage_todo_list') {
		$progress = Get-TodoProgress $toolInput
		if ($null -eq $progress) { exit 0 }
		if ($progress.Completed.Count -gt 0) {
			$headline = '阶段完成：{0}' -f $progress.Completed[-1]
			if ($progress.Completed.Count -gt 1) {
				$detail += ('本轮已完成 {0} 项：{1}' -f $progress.Completed.Count, (($progress.Completed | Select-Object -Last 5) -join '；'))
			}
		} elseif ($progress.InProgress.Count -gt 0) {
			$headline = '进行中：{0}' -f $progress.InProgress[-1]
		} else {
			exit 0
		}
	} else {
		$significance = Get-CommandSignificance $toolInput
		if ([string]::IsNullOrWhiteSpace($significance)) { exit 0 }
		$headline = '关键动作：{0}' -f $significance
	}

	$statePath = Get-TurnStatePath ([string] $evt.session_id) ($context.StartTimestamp.ToString('o'))
	if (-not (Test-ProgressBudget $statePath $MinIntervalSeconds $MaxMessagesPerTurn)) {
		exit 0
	}

	$workspaceName = '工作区'
	try {
		$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
		if ($root) { $workspaceName = Split-Path $root -Leaf }
	} catch { }

	$ask = ($context.LastUserContent -replace '\s+', ' ').Trim()
	if ($ask.Length -gt 80) { $ask = $ask.Substring(0, 80) + '…' }

	$lines = @(
		'🚧 阶段进展'
		''
		('【进展】{0}' -f $headline)
	)
	if ($detail.Count -gt 0) {
		$lines += ''
		$lines += $detail[0]
	}
	$lines += ''
	$lines += '———'
	if ($ask) { $lines += ('本轮诉求：{0}' -f $ask) }
	$lines += ('项目：{0}｜已进行 {1}' -f $workspaceName, (Format-Elapsed $elapsedSeconds))
	$lines += ('时间：{0}' -f $now.ToLocalTime().ToString('HH:mm:ss'))

	$content = $lines -join "`n"
	$body = @{ msgtype = 'text'; text = @{ content = $content } } | ConvertTo-Json -Depth 5 -Compress
	$bytes = [System.Text.Encoding]::UTF8.GetBytes($body)

	$response = Invoke-RestMethod -Uri $Webhook -Method Post -ContentType 'application/json; charset=utf-8' `
		-Body $bytes -TimeoutSec 10 -ErrorAction Stop
	if ($response.errcode -eq 0) {
		Write-ProgressLog ('已发送进展：{0}' -f $headline)
	} else {
		Write-ProgressLog ('企业微信返回 errcode={0} errmsg={1}' -f $response.errcode, $response.errmsg)
	}
} catch {
	# hook 报错会污染 stdout 甚至阻塞 agent，一律静默
	Write-ProgressLog ('异常：{0}' -f $_.Exception.Message)
}

exit 0
