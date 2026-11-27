# 逐行找出内容区的左右边界（非 Shell 底色的最左/最右像素），聚合成卡片矩形。
# Shell 底色 = (244,245,247)。卡片、文字、滑块都算「非底色」。
param(
    [string]$InFile = 'docs\07-assets\ui-template\settings-check2.png',
    [int]$RailEnd = 120,
    [int]$MinSpan = 600
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo = Split-Path -Parent $PSScriptRoot
$src = Join-Path $repo $InFile
if (-not (Test-Path $src)) { throw "未找到截图：$src" }

$img = [System.Drawing.Bitmap]::FromFile($src)

function Is-Shell($c) {
    return [Math]::Abs($c.R - 244) -le 3 -and [Math]::Abs($c.G - 245) -le 3 -and [Math]::Abs($c.B - 247) -le 3
}

try {
    $w = $img.Width
    $h = $img.Height
    Write-Host "image=${w}x${h}"

    $spans = @{}
    for ($y = 0; $y -lt $h; $y++) {
        $left = -1
        $right = -1
        for ($x = $RailEnd; $x -lt $w; $x++) {
            if (-not (Is-Shell $img.GetPixel($x, $y))) { if ($left -lt 0) { $left = $x }; $right = $x }
        }
        if ($left -ge 0 -and ($right - $left) -ge $MinSpan) {
            $spans[$y] = [pscustomobject]@{ L = $left; R = $right }
        }
    }

    $bands = New-Object System.Collections.ArrayList
    $prev = -10
    foreach ($y in ($spans.Keys | Sort-Object)) {
        $s = $spans[$y]
        if ($y - $prev -gt 2) {
            [void]$bands.Add([pscustomobject]@{ Top = $y; Bottom = $y; L = $s.L; R = $s.R })
        }
        else {
            $last = $bands[$bands.Count - 1]
            [void]$bands.RemoveAt($bands.Count - 1)
            [void]$bands.Add([pscustomobject]@{ Top = $last.Top; Bottom = $y; L = [Math]::Min($last.L, $s.L); R = [Math]::Max($last.R, $s.R) })
        }
        $prev = $y
    }

    Write-Host '--- content bands (left/right真实边界) ---'
    $bands | ForEach-Object {
        "top={0,5} bottom={1,5} height={2,4} left={3,5} right={4,5} width={5,5}" -f $_.Top, $_.Bottom, ($_.Bottom - $_.Top + 1), $_.L, $_.R, ($_.R - $_.L + 1)
    }

    Write-Host '--- 卡片内文字最低行距卡片底边 ---'
    $i = 0
    foreach ($b in $bands) {
        if (($b.Bottom - $b.Top) -lt 60) { continue }
        $i++
        $lastText = -1
        for ($y = $b.Top + 2; $y -lt $b.Bottom - 1; $y++) {
            for ($x = $b.L + 4; $x -lt $b.R - 4; $x++) {
                $c = $img.GetPixel($x, $y)
                if ($c.R -lt 190 -and $c.G -lt 190 -and $c.B -lt 190) { $lastText = $y; break }
            }
        }
        $clear = if ($lastText -lt 0) { 'none' } else { $b.Bottom - $lastText }
        "band#{0} top={1} bottom={2} height={3} lastTextY={4} 距底={5}" -f $i, $b.Top, $b.Bottom, ($b.Bottom - $b.Top + 1), $lastText, $clear
    }
}
finally {
    $img.Dispose()
}
