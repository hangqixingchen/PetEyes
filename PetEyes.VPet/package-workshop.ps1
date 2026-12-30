#requires -Version 5.1
<#
    组装一个可以直接上传创意工坊的 mod 文件夹：workshop\PetEyes
    用法：.\package-workshop.ps1
    产物：workshop\PetEyes\（info.lps / icon.png / preview.png / README.md / LICENSE / plugin\PetEyes.dll）
#>
[CmdletBinding()]
param([string]$Version = '1.0.0')

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'workshop\PetEyes'
$dist = Join-Path $root 'dist'

Write-Host '=== 1/4 编译插件 ===' -ForegroundColor Cyan
Push-Location $root
dotnet publish -c Release -r win-x64 --self-contained false -o dist -v q --nologo
Pop-Location
if (-not (Test-Path (Join-Path $dist 'PetEyes.dll'))) { throw '编译失败：没有 dist\PetEyes.dll' }

Write-Host '=== 2/4 组装目录 ===' -ForegroundColor Cyan
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $out 'plugin') | Out-Null
Copy-Item (Join-Path $dist 'PetEyes.dll') (Join-Path $out 'plugin') -Force
# 代理作为库一起带上（插件会在游戏进程内启动它）
$proxySrc = Join-Path (Split-Path $root -Parent) 'PetEyesProxy\bin\Release\net10.0-windows\PetEyesProxy.dll'
if (Test-Path $proxySrc) {
    Copy-Item $proxySrc (Join-Path $out 'plugin') -Force
} elseif (Test-Path (Join-Path $dist 'PetEyesProxy.dll')) {
    Copy-Item (Join-Path $dist 'PetEyesProxy.dll') (Join-Path $out 'plugin') -Force
}

# info.lps（上工坊时 itemid 由 VPet 上传流程填写，这里先放 1）
$info = @(
    'vupmod#PetEyes:|author#PetEyes Proxy:|gamever#11083:|ver#100:|',
    "intro#每隔几分钟瞄一眼屏幕，主动说一句话；还会自己找活干（工作/学习/玩）。v${Version}:|",
    'authorid#1909920707:|',
    'itemid#1:|'
)
[IO.File]::WriteAllLines((Join-Path $out 'info.lps'), $info, (New-Object System.Text.UTF8Encoding($false)))

Write-Host '=== 3/4 生成图标与预览图 ===' -ForegroundColor Cyan
Add-Type -AssemblyName System.Drawing
function New-Eye([int]$size, [string]$path) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::FromArgb(24, 28, 38))
    $k = $size / 512.0
    $b = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70, 140, 255))
    $g.FillEllipse($b, [int](40*$k), [int](40*$k), [int](432*$k), [int](432*$k))
    $g.FillEllipse([System.Drawing.Brushes]::White, [int](120*$k), [int](180*$k), [int](272*$k), [int](140*$k))
    $p = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(20, 26, 36))
    $g.FillEllipse($p, [int](220*$k), [int](196*$k), [int](88*$k), [int](108*$k))
    $g.Dispose(); $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
New-Eye 512 (Join-Path $out 'icon.png')
New-Eye 1024 (Join-Path $out 'preview.png')

Write-Host '=== 4/4 复制说明与许可 ===' -ForegroundColor Cyan
Copy-Item (Join-Path $root 'workshop\README.md') (Join-Path $out 'README.md') -Force
Copy-Item (Join-Path $root 'workshop\LICENSE') (Join-Path $out 'LICENSE') -Force

Write-Host ''
Write-Host "✓ 已生成：$out" -ForegroundColor Green
Get-ChildItem $out -Recurse | Select-Object FullName, Length | Format-Table -AutoSize
Write-Host '上传方式：在 VPet 的 MOD 管理里选中 PetEyes → 上传至 Steam。' -ForegroundColor Yellow
