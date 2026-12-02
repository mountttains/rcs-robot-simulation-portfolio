# 按视图启动并截图。视图通过 --view 参数直接打开，不模拟点击。
param(
    [ValidateSet('monitor', 'tasks', 'stats', 'settings')]
    [string]$View = 'monitor',
    [Parameter(Mandatory = $true)][string]$OutFile,
    [int]$WaitMs = 3000,
    [string]$Venue = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ShotViewNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@

[void][ShotViewNative]::SetProcessDPIAware()

$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe'
if (-not (Test-Path $exe)) { throw "未找到可执行文件：$exe" }

Get-Process -Name 'RobotSim.WinForms' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$argList = @('--view', $View)
if ($Venue) { $argList += @('--venue', $Venue) }

$proc = Start-Process -FilePath $exe -ArgumentList $argList -PassThru

for ($i = 0; $i -lt 80; $i++) {
    Start-Sleep -Milliseconds 200
    $proc.Refresh()
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
}

if ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
    $proc.Kill()
    throw '窗口未出现'
}

Start-Sleep -Milliseconds $WaitMs

$h = $proc.MainWindowHandle
$rect = New-Object ShotViewNative+RECT
[void][ShotViewNative]::GetWindowRect($h, [ref]$rect)
$w = $rect.Right - $rect.Left
$hh = $rect.Bottom - $rect.Top

$bmp = New-Object System.Drawing.Bitmap $w, $hh
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[void][ShotViewNative]::PrintWindow($h, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()

$outPath = Join-Path $repo $OutFile
$bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()

Write-Host "shot=$outPath view=$View size=${w}x${hh}"

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Milliseconds 500
if (-not $proc.HasExited) { $proc.Kill() }
