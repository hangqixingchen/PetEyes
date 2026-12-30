#requires -Version 5.1
<#
    把一份人设文本写进模组配置（chat.json 的 Persona 字段），自动备份。
    用法：
        .\apply-persona.ps1                          # 用同目录的「羽毛笔-人设-v2.txt」
        .\apply-persona.ps1 -File .\某人设.txt
        .\apply-persona.ps1 -Revert                  # 恢复最近一次备份
#>
[CmdletBinding()]
param(
    [string]$File = (Join-Path $PSScriptRoot '羽毛笔-人设-v2.txt'),
    [string]$ChatJson = (Join-Path $env:LOCALAPPDATA 'DeepSeekWhale\chat.json'),
    [switch]$Revert
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $ChatJson)) { throw "找不到模组配置：$ChatJson" }

if ($Revert) {
    $bak = Get-ChildItem (Split-Path $ChatJson) -Filter 'chat.json.bak-*' |
           Sort-Object Name -Descending | Select-Object -First 1
    if (-not $bak) { throw '没有可恢复的备份。' }
    Copy-Item $bak.FullName $ChatJson -Force
    Write-Host "✓ 已恢复 $ChatJson ← $($bak.Name)" -ForegroundColor Green
    return
}

if (-not (Test-Path $File)) { throw "找不到人设文件：$File" }
$persona = (Get-Content -LiteralPath $File -Raw -Encoding UTF8).Trim()
if ($persona.Length -lt 50) { throw '人设文本太短，八成读错了编码。' }

if (Get-Process -Name 'VPet-Simulator.Windows' -ErrorAction SilentlyContinue) {
    Write-Host '⚠ VPet 正在运行。请先退出游戏，否则它退出时可能把旧配置写回去。' -ForegroundColor Yellow
    $ans = Read-Host '仍然继续？(y/N)'
    if ($ans -ne 'y') { return }
}

# 备份
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backup = "$ChatJson.bak-$stamp"
Copy-Item $ChatJson $backup -Force

# 改写 Persona（保留其它字段与 DPAPI 加密的 Key）
$json = Get-Content -LiteralPath $ChatJson -Raw -Encoding UTF8 | ConvertFrom-Json
$old = $json.Persona
$json.Persona = $persona
$out = $json | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText($ChatJson, $out, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "✓ 已写入人设：$File" -ForegroundColor Green
Write-Host ("  字数：{0} → {1}（约 {2} tokens）" -f $old.Length, $persona.Length, [int]($persona.Length * 1.1))
Write-Host "  备份：$backup"
Write-Host '  重启 VPet 后生效。'
