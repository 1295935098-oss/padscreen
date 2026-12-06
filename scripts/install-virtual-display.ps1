#requires -Version 5.1
<#
    安装 Parsec 虚拟显示器（PadScreen 扩展模式）
    - 自动请求管理员权限
    - 从官方 GitHub Release 下载带签名的安装包并静默安装
    - 安装完成后 vdd.exe 会被 PadScreen 自动检测到
#>
[CmdletBinding()]
param(
    [string]$Version = "v0.45.1"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Host "需要管理员权限来安装虚拟显示器驱动，正在请求 UAC ..." -ForegroundColor Yellow
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Version $Version"
    try {
        Start-Process -FilePath "powershell.exe" -ArgumentList $arguments -Verb RunAs -Wait
    } catch {
        Write-Host "已取消管理员授权。" -ForegroundColor Red
    }
    exit
}

Write-Host ""
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host "  PadScreen 扩展模式 · 虚拟显示器安装" -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "将安装开源的 Parsec Virtual Display Driver（MIT License）。" -ForegroundColor Gray
Write-Host "来源：https://github.com/nomi-san/parsec-vdd" -ForegroundColor DarkGray
Write-Host ""

$work = Join-Path $env:TEMP "PadScreen-VDD"
New-Item -ItemType Directory -Force -Path $work | Out-Null
$setup = Join-Path $work "ParsecVDisplay-setup.exe"
$headers = @{ "User-Agent" = "PadScreen" }

$setupAsset = $null
$zipAsset = $null
try {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/nomi-san/parsec-vdd/releases/tags/$Version" -Headers $headers -TimeoutSec 30
    $setupAsset = $release.assets | Where-Object { $_.name -like "*-setup.exe" } | Select-Object -First 1
    $zipAsset = $release.assets | Where-Object { $_.name -like "*-portable.zip" } | Select-Object -First 1
} catch {
    Write-Host "查询 Release 失败，尝试已知下载地址。" -ForegroundColor DarkYellow
    $setupAsset = [pscustomobject]@{ browser_download_url = "https://github.com/nomi-san/parsec-vdd/releases/download/$Version/ParsecVDisplay-v0.45-setup.exe" }
}

$downloaded = $false
if ($setupAsset) {
    try {
        Write-Host ("下载：" + $setupAsset.browser_download_url) -ForegroundColor Gray
        Invoke-WebRequest -Uri $setupAsset.browser_download_url -OutFile $setup -UseBasicParsing -TimeoutSec 300
        if ((Get-Item $setup).Length -gt 500KB) { $downloaded = $true }
    } catch {
        Write-Host ("安装包下载失败：" + $_.Exception.Message) -ForegroundColor DarkYellow
    }
}

if (-not $downloaded) {
    $zip = Join-Path $work "vdd.zip"
    $zipUrl = if ($zipAsset) { $zipAsset.browser_download_url } else { "https://github.com/nomi-san/parsec-vdd/releases/download/$Version/ParsecVDisplay-v0.45-portable.zip" }
    Write-Host ("安装包下载失败，尝试 portable 包：" + $zipUrl) -ForegroundColor DarkYellow
    Invoke-WebRequest -Uri $zipUrl -OutFile $zip -UseBasicParsing -TimeoutSec 300
    $extract = Join-Path $work "portable"
    Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Path $zip -DestinationPath $extract -Force
    $driver = Get-ChildItem $extract -Filter "parsec-vdd-*.exe" | Select-Object -First 1
    if (-not $driver) { throw "压缩包里没有找到驱动安装程序。" }
    Write-Host "静默安装虚拟显示器驱动 ..." -ForegroundColor Cyan
    $p = Start-Process -FilePath $driver.FullName -ArgumentList "/S" -Wait -PassThru
    Write-Host ("驱动安装退出码：" + $p.ExitCode) -ForegroundColor Gray
    Start-Process -FilePath (Join-Path $extract "ParsecVDisplay.exe")
    Write-Host ""
    Write-Host "已安装驱动并打开控制面板。请点 Add display 添加虚拟屏。" -ForegroundColor Green
    Write-Host "然后回到 PadScreen 点刷新列表。" -ForegroundColor Green
    Read-Host "按 Enter 退出"
    exit
}

Write-Host "静默安装（约 10-30 秒）..." -ForegroundColor Cyan
$install = Start-Process -FilePath $setup -ArgumentList "/S" -Wait -PassThru
Write-Host ("安装程序退出码：" + $install.ExitCode) -ForegroundColor Gray

$candidates = @(
    (Join-Path $env:ProgramFiles "ParsecVDisplay\vdd.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "ParsecVDisplay\vdd.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\ParsecVDisplay\vdd.exe"),
    (Join-Path $env:LOCALAPPDATA "ParsecVDisplay\vdd.exe")
)
$vdd = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($vdd) {
    Write-Host ""
    Write-Host ("安装成功：" + $vdd) -ForegroundColor Green
    try { & $vdd -v } catch { }
    Write-Host ""
    Write-Host "接下来：" -ForegroundColor Yellow
    Write-Host "  1. 回到 PadScreen，点刷新列表"
    Write-Host "  2. 点添加虚拟屏"
    Write-Host "  3. 在 Windows 显示设置里确认是扩展这些显示器"
    Write-Host "  4. 在 PadScreen 的显示器里选择带虚拟标记的那块屏"
} else {
    Write-Host ""
    Write-Host "安装程序已结束，但没有找到 vdd.exe。" -ForegroundColor Yellow
    Write-Host "请打开开始菜单里的 ParsecVDisplay，点 Add display 添加虚拟屏。" -ForegroundColor Yellow
    $panel = Get-ChildItem $env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA "Programs") -Filter "ParsecVDisplay.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($panel) { Start-Process $panel.FullName }
}

Write-Host ""
Read-Host "按 Enter 退出"
