#requires -Version 5.1
<#
    把 PetEyes 插件装进 VPet 的本地 mod 目录，并在 Setting.lps 里启用。
    用法：先完全退出 VPet，再运行本脚本。
        .\install-plugin.ps1
        .\install-plugin.ps1 -GameDir "D:\Steam\steamapps\common\VPet"
#>
[CmdletBinding()]
param([string]$GameDir = 'D:\Steam\steamapps\common\VPet')

$ErrorActionPreference = 'Stop'
$dist = Join-Path $PSScriptRoot 'dist'
$dll = Join-Path $dist 'PetEyes.dll'
if (-not (Test-Path $dll)) { throw "找不到 $dll，请先运行 dotnet publish。" }

if (Get-Process -Name 'VPet-Simulator.Windows' -ErrorAction SilentlyContinue) {
    Write-Host '✗ VPet 正在运行：插件 DLL 被占用，且游戏退出时会重写 Setting.lps。' -ForegroundColor Red
    Write-Host '  请完全退出游戏后重新运行本脚本。'
    exit 1
}

$modDir = Join-Path $GameDir 'mod\PetEyes'
$pluginDir = Join-Path $modDir 'plugin'
New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
Copy-Item (Join-Path $dist '*.dll') $pluginDir -Force
$proxy = Join-Path (Split-Path $PSScriptRoot -Parent) 'PetEyesProxy\bin\Release\net10.0-windows\PetEyesProxy.dll'
if (Test-Path $proxy) { Copy-Item $proxy $pluginDir -Force; Write-Host '✓ 内置代理 DLL 已同步' }
Write-Host "✓ 插件已复制到 $pluginDir"

# info.lps：字段集与官方/DeepSeek 模组保持一致（不要加裸文本的 lang 行，会让 VPet 判“已损坏”）
$info = @(
    'vupmod#PetEyes:|author#PetEyes Proxy:|gamever#11083:|ver#100:|',
    'intro#每隔几分钟瞄一眼屏幕，主动说一句话；还会自己找活干（工作/学习/玩）。:|',
    'authorid#1909920707:|',
    'itemid#1:|'
)
[IO.File]::WriteAllLines((Join-Path $modDir 'info.lps'), $info, (New-Object System.Text.UTF8Encoding($false)))
Write-Host '✓ 已写 info.lps'

# icon.png
$iconPath = Join-Path $modDir 'icon.png'
if (-not (Test-Path $iconPath)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap 512, 512
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::FromArgb(30, 34, 44))
    $b = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 140, 255))
    $g.FillEllipse($b, 40, 40, 432, 432)
    $g.FillEllipse([System.Drawing.Brushes]::White, 120, 180, 272, 140)
    $p = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(20, 26, 36))
    $g.FillEllipse($p, 220, 196, 88, 108)
    $g.Dispose(); $bmp.Save($iconPath, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    Write-Host '✓ 已生成 icon.png'
}

# Setting.lps：注意 LPS 格式是 onmod:<子项>|<子项>，不是 onmod#
$setting = Join-Path $GameDir 'Setting.lps'
$text = [IO.File]::ReadAllText($setting, [Text.Encoding]::UTF8)
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
Copy-Item $setting "$setting.bak-$stamp" -Force

foreach ($field in @('onmod:', 'passmod:')) {
    if ($text -match "(?m)^$([regex]::Escape($field)).*peteyes") { continue }   # 已有
    $text = [regex]::Replace($text, "(?m)^($([regex]::Escape($field)))([^\r\n]*)", '$1$2peteyes:|')
}
[IO.File]::WriteAllText($setting, $text, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "✓ 已在 Setting.lps 里启用 PetEyes（备份：Setting.lps.bak-$stamp）"

Write-Host ''
Write-Host '完成。启动 VPet → 设置 → MOD 管理，确认 PetEyes 已启用且允许代码。' -ForegroundColor Yellow
Write-Host "日志：$env:LOCALAPPDATA\DeepSeekWhale\eyes\plugin.log"
