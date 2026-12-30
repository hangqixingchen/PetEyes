#requires -Version 5.1
<#
    安装 PetEyes Proxy：复制程序 → 读 Key → 切模组 API 地址（自动备份）→ 启动
    用法：
        .\install.ps1                 安装并启动
        .\install.ps1 -Autostart      同时加入开机自启
        .\install.ps1 -Port 19002     换端口
        .\install.ps1 -NoPatchMod     不动模组配置（只装代理）
#>
[CmdletBinding()]
param(
    [int]$Port = 19001,
    [switch]$Autostart,
    [switch]$NoPatchMod
)

$ErrorActionPreference = 'Stop'
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $src 'PetEyesProxy.exe'
if (-not (Test-Path $exe)) { throw "找不到 PetEyesProxy.exe，请在发布目录里运行本脚本。" }

$dataDir = Join-Path $env:LOCALAPPDATA 'DeepSeekWhale\eyes'
$appDir = Join-Path $dataDir 'app'

Write-Host '=== 1/5 检查 .NET 运行时 ===' -ForegroundColor Cyan
$runtimes = & dotnet --list-runtimes 2>$null
if (-not ($runtimes -match 'Microsoft\.WindowsDesktop\.App 10\.')) {
    Write-Host '✗ 没找到 .NET 10 Desktop Runtime。' -ForegroundColor Red
    Write-Host '  请安装 https://dotnet.microsoft.com/download/dotnet/10.0 的 Desktop Runtime 后重试。'
    exit 1
}
Write-Host '✓ 运行时正常'

Write-Host '=== 2/5 停止旧进程、复制文件 ===' -ForegroundColor Cyan
Get-Process -Name PetEyesProxy -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
Copy-Item -Path (Join-Path $src '*') -Destination $appDir -Recurse -Force
Write-Host "✓ 已安装到 $appDir"

$appExe = Join-Path $appDir 'PetEyesProxy.exe'

Write-Host '=== 3/5 读取模组配置里的 API Key ===' -ForegroundColor Cyan
$setupArgs = @('--setup', '--data', $dataDir, '--port', $Port)
if (-not $NoPatchMod) { $setupArgs += '--patch-mod' }
& $appExe @setupArgs | Out-Host
if ($LASTEXITCODE -ne 0) {
    Write-Host '✗ 初始化失败，请先在 VPet 的 MOD 设置里填好 API Key，再重新运行本脚本。' -ForegroundColor Red
    exit $LASTEXITCODE
}

if ($Autostart) {
    Write-Host '=== 4/5 添加开机自启 ===' -ForegroundColor Cyan
    $startup = [Environment]::GetFolderPath('Startup')
    $lnk = Join-Path $startup 'PetEyes Proxy.lnk'
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($lnk)
    $sc.TargetPath = $appExe
    $sc.Arguments = "--data `"$dataDir`" --port $Port"
    $sc.WorkingDirectory = $appDir
    $sc.WindowStyle = 7
    $sc.Description = 'PetEyes Proxy（VPet 看屏幕 + 联网）'
    $sc.Save()
    Write-Host "✓ 已创建：$lnk"
} else {
    Write-Host '=== 4/5 跳过开机自启（需要的话加 -Autostart） ===' -ForegroundColor DarkGray
}

Write-Host '=== 5/5 启动 ===' -ForegroundColor Cyan
Start-Process -FilePath $appExe -ArgumentList @('--data', "`"$dataDir`"", '--port', $Port) -WorkingDirectory $appDir
Start-Sleep -Seconds 2

try {
    $health = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/health" -TimeoutSec 5
    Write-Host '✓ 代理已运行' -ForegroundColor Green
    Write-Host ("  端口 {0} / 今日花费 ¥{1} / 预算 ¥{2}" -f $health.port, $health.today.spent, $health.today.budget)
    Write-Host ("  当前前台：{0}（self={1}）" -f $health.activity.process, $health.activity.self)
} catch {
    Write-Host "✗ 代理没起来，请手动运行：$appExe --console" -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host '接下来：' -ForegroundColor Yellow
Write-Host '  1) 重启 VPet（模组的 API 地址已改，重启才生效）'
Write-Host '  2) 在 VPet 里问它：「我在干嘛？」试试看'
Write-Host '  3) 托盘出现蓝色眼睛图标；Ctrl+Alt+Shift+P 可以一键闭眼'
Write-Host ''
Write-Host "  日志：$dataDir\peteyes.log"
Write-Host "  回滚：PetEyesProxy.exe --restore-mod"
