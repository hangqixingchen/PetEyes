#requires -Version 5.1
<#
    卸载 PetEyes Proxy：停进程 → 删开机自启 → 恢复模组配置
    用法：
        .\uninstall.ps1           保留数据（日志/账本/配置）
        .\uninstall.ps1 -Purge    连数据目录一起删
#>
[CmdletBinding()]
param([switch]$Purge)

$ErrorActionPreference = 'Continue'
$dataDir = Join-Path $env:LOCALAPPDATA 'DeepSeekWhale\eyes'
$appDir = Join-Path $dataDir 'app'
$appExe = Join-Path $appDir 'PetEyesProxy.exe'

Write-Host '=== 1/3 停止进程 ===' -ForegroundColor Cyan
Get-Process -Name PetEyesProxy -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400
Write-Host '✓ 已停止'

Write-Host '=== 2/3 删除开机自启 ===' -ForegroundColor Cyan
$lnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'PetEyes Proxy.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force; Write-Host "✓ 已删除 $lnk" } else { Write-Host '（没有自启项）' }

Write-Host '=== 3/3 恢复模组配置 ===' -ForegroundColor Cyan
if (Test-Path $appExe) {
    & $appExe --restore-mod --data $dataDir | Out-Host
} else {
    Write-Host "找不到 $appExe，将手工查找备份："
    $chat = Join-Path $env:LOCALAPPDATA 'DeepSeekWhale\chat.json'
    $backup = Get-ChildItem (Split-Path $chat) -Filter 'chat.json.bak-*' -ErrorAction SilentlyContinue |
              Sort-Object Name -Descending | Select-Object -First 1
    if ($backup) {
        Copy-Item $backup.FullName $chat -Force
        Write-Host "✓ 已恢复 $chat ← $($backup.Name)"
    } else {
        Write-Host '✗ 没找到备份，请手动把模组的 API 地址改回 https://api.deepseek.com/v1'
    }
}

if ($Purge) {
    Write-Host '=== 清理数据目录 ===' -ForegroundColor Cyan
    if (Test-Path $dataDir) { Remove-Item $dataDir -Recurse -Force; Write-Host "✓ 已删除 $dataDir" }
}

Write-Host ''
Write-Host '完成。重启 VPet 后，模组会连回官方接口。' -ForegroundColor Green
