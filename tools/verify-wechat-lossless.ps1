# 验证：最长回复是否被完整推送（零丢失）。
# 判据：把各段拼回去后，逐行比对原文，确认没有丢行、没有断在代码块中间。
$ErrorActionPreference = 'Stop'

$tool = Join-Path $PSScriptRoot 'verify-wechat-notify.ps1'
$stateFile = Join-Path $env:TEMP 'libiao-copilot-wechatnotify.state'

# 找到最长的最终回复所在会话与轮次
$best = [pscustomobject]@{ File = $null; Index = -1; Bytes = 0; Text = '' }
$files = Get-ChildItem (Join-Path $env:APPDATA 'Code/User/workspaceStorage') -Recurse -Filter '*.jsonl' -ErrorAction SilentlyContinue |
	Where-Object { $_.FullName -match 'copilot-chat[\\/]transcripts[\\/]' -and $_.Length -gt 20000 }

foreach ($file in $files) {
	$turns = [ordered]@{}
	$lastTs = $null; $lastA = $null
	foreach ($line in [System.IO.File]::ReadLines($file.FullName)) {
		if ($line -notmatch '"type"\s*:\s*"(user|assistant)\.message"') { continue }
		$m = [regex]::Match($line, '"timestamp"\s*:\s*"([^"]+)"')
		if (-not $m.Success) { continue }
		try { $e = $line | ConvertFrom-Json } catch { continue }
		if ($e.type -eq 'user.message') { $lastTs = $m.Groups[1].Value; $lastA = $null }
		elseif ($e.type -eq 'assistant.message') { $c = [string] $e.data.content; if ($c) { $lastA = $c } }
		if ($lastA -and $lastTs) { $turns[$lastTs] = $lastA }
	}
	$index = 0
	$keys = @($turns.Keys)
	for ($i = $keys.Count - 1; $i -ge 0; $i--) {
		$text = $turns[$keys[$i]]
		$bytes = [System.Text.Encoding]::UTF8.GetByteCount($text)
		if ($bytes -gt $best.Bytes) {
			$best = [pscustomobject]@{ File = $file.FullName; Index = $index; Bytes = $bytes; Text = $text }
		}
		$index++
	}
}

Write-Host ("最长回复：{0} 字节，位于轮次倒数第 {1} 个" -f $best.Bytes, $best.Index)
Write-Host ("文件：{0}" -f (Split-Path $best.File -Leaf))

Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
Get-ChildItem -Path $env:TEMP -Filter 'notify-out-*.md' -ErrorAction SilentlyContinue | Remove-Item -Force
$output = & pwsh -NoProfile -File $tool $best.File $best.Index 2>&1
$output | Select-String '卡\d+｜' | ForEach-Object { $_.ToString() }
$verdict = ($output | Select-String 'PASS|FAIL' | Select-Object -First 1).ToString()
Write-Host $verdict

# 把各段拼回，去掉本 hook 自己加的东西，再与原文比对行序。
# 只剥三层：分页标记行、首段元信息行、代码块续接时补的围栏。
# 不能按「以 > 开头」去剥元信息——原文自己就可能以 > 开头（引用块），
# 那样会把正文一起删掉，比对结果全是假失败。
$chunkFiles = Get-ChildItem -Path $env:TEMP -Filter 'notify-out-*.md' | Sort-Object {
	[int] ([regex]::Match($_.Name, '\d+').Value)
}
$rebuilt = [System.Text.StringBuilder]::new()
$first = $true
foreach ($f in $chunkFiles) {
	$c = Get-Content $f.FullName -Raw -Encoding utf8
	# 剥分页标记（形如 **〔1/9〕** 后跟一个空行）
	$c = $c -replace '(?m)^\*\*〔\d+/\d+〕\*\*[ \t]*\r?\n(\r?\n)?', ''
	if ($first) {
		# 剥首段元信息：只去掉与脚本生成的元信息完全同形的那一行
		$c = $c -replace '(?m)^> [^\r\n｜]*｜\d{2}-\d{2} \d{2}:\d{2}｜耗时[^\r\n]*\r?\n(\r?\n)?', ''
		$first = $false
	}
	[void] $rebuilt.AppendLine($c.Trim())
}
$rebuiltText = $rebuilt.ToString()

# 原文也做同样的路径清洗，才能公平比对
$expected = $best.Text -replace "`r`n", "`n"
$expected = $expected -replace '(?i)[a-z]:\\[^\s`"''）)]*[\\/]', ''
$expected = $expected.Trim()

function Get-ContentLines([string] $Text) {
	return @($Text -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}
$expectedLines = Get-ContentLines $expected
$actualLines = Get-ContentLines $rebuiltText

# 比对：原文每一行是否都能在重建结果里按顺序找到（忽略补充的围栏标记）
$missing = [System.Collections.Generic.List[string]]::new()
$ai = 0
foreach ($line in $expectedLines) {
	$found = $false
	while ($ai -lt $actualLines.Count) {
		if ($actualLines[$ai] -eq $line) { $found = $true; $ai++; break }
		$ai++
	}
	if (-not $found) { $missing.Add($line) }
}

Write-Host ''
Write-Host ("原文有效行 {0}，重建有效行 {1}" -f $expectedLines.Count, $actualLines.Count)
if ($missing.Count -eq 0) {
	Write-Host 'PASS：原文所有内容行都被完整推送，零丢失'
} else {
	Write-Host ("FAIL：有 {0} 行未能按顺序匹配，前 5 行：" -f $missing.Count)
	$missing | Select-Object -First 5 | ForEach-Object { Write-Host ("  [{0}]" -f $_) }
	exit 1
}
