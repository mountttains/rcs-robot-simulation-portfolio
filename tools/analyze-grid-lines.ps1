param([string]$Path)

Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap $Path
$W = $bmp.Width; $H = $bmp.Height
function Lum($c) { return 0.299 * $c.R + 0.587 * $c.G + 0.114 * $c.B }

$lum = New-Object 'double[][]' $H
for ($y = 0; $y -lt $H; $y++) { $lum[$y] = New-Object 'double[]' $W }
for ($y = 0; $y -lt $H; $y++) { for ($x = 0; $x -lt $W; $x++) { $lum[$y][$x] = Lum $bmp.GetPixel($x, $y) } }

# 收集所有“线”位置（亮度<238）。
function GetLinePositions([double[]]$values) {
    $pos = @(); $in = $false
    for ($i = 0; $i -lt $values.Length; $i++) {
        $isLine = $values[$i] -lt 238
        if ($isLine -and -not $in) { $pos += $i; $in = $true } elseif (-not $isLine) { $in = $false }
    }
    return , $pos
}
# 取“相邻间距都在 [minGap,maxGap] 内”的最长连续子序列，过滤掉窗体框架等干扰。
function LongestUniformRun($pos, $minGap, $maxGap) {
    $bestStart = -1; $bestLen = 0
    $i = 0
    while ($i -lt $pos.Count) {
        $j = $i
        while ($j + 1 -lt $pos.Count) {
            $g = $pos[$j + 1] - $pos[$j]
            if ($g -ge $minGap -and $g -le $maxGap) { $j++ } else { break }
        }
        $len = $j - $i + 1
        if ($len -gt $bestLen) { $bestLen = $len; $bestStart = $i }
        $i = $j + 1
    }
    if ($bestStart -lt 0) { return , @() }
    return , $pos[$bestStart..($bestStart + $bestLen - 1)]
}

# --- 竖直网格线 ---
$bestV = @()
for ($k = 1; $k -le 29; $k++) {
    $y = [int]($H * $k / 30.0)
    $vals = New-Object 'double[]' $W
    for ($x = 0; $x -lt $W; $x++) { $vals[$x] = $lum[$y][$x] }
    $run = LongestUniformRun (GetLinePositions $vals) 15 45
    if ($run.Count -gt $bestV.Count) { $bestV = $run }
}
# --- 水平网格线 ---
$bestH = @()
for ($k = 1; $k -le 29; $k++) {
    $x = [int]($W * $k / 30.0)
    $vals = New-Object 'double[]' $H
    for ($y = 0; $y -lt $H; $y++) { $vals[$y] = $lum[$y][$x] }
    $run = LongestUniformRun (GetLinePositions $vals) 15 45
    if ($run.Count -gt $bestH.Count) { $bestH = $run }
}

Write-Host "vertical grid lines   : $($bestV.Count)   [expect 31]"
Write-Host "horizontal grid lines : $($bestH.Count)   [expect 31]"
if ($bestV.Count -ge 2) {
    $g = @(); for ($i = 1; $i -lt $bestV.Count; $i++) { $g += ($bestV[$i] - $bestV[$i - 1]) }
    Write-Host "vertical pitch: distinct=$($g | Sort-Object -Unique | ForEach-Object { $_ }) mean=$([Math]::Round(($g|Measure-Object -Average).Average,2))"
    Write-Host "map width (px) = $($bestV[-1] - $bestV[0]); implied ppm = $([Math]::Round(($bestV[-1]-$bestV[0])/16.5,2))"
}
if ($bestH.Count -ge 2) {
    $g = @(); for ($i = 1; $i -lt $bestH.Count; $i++) { $g += ($bestH[$i] - $bestH[$i - 1]) }
    Write-Host "horizontal pitch: distinct=$($g | Sort-Object -Unique | ForEach-Object { $_ }) mean=$([Math]::Round(($g|Measure-Object -Average).Average,2))"
    Write-Host "map height (px) = $($bestH[-1] - $bestH[0]); implied ppm = $([Math]::Round(($bestH[-1]-$bestH[0])/16.5,2))"
}
$bmp.Dispose()
