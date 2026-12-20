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

$useChinese = $PSUICulture -match '^zh(?:-|$)'
try {
    $config = Join-Path $env:LOCALAPPDATA 'PadScreen\settings.json'
    if (Test-Path -LiteralPath $config -PathType Leaf) {
        $language = (Get-Content -LiteralPath $config -Raw -Encoding UTF8 | ConvertFrom-Json).Language
        if ($language -in 'zh','en') { $useChinese = $language -eq 'zh' }
    }
} catch { }

function Get-PadScreenText([string]$Chinese, [string]$English) {
    if ($useChinese) { return $Chinese }
    return $English
}

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $p = New-Object Security.Principal.WindowsPrincipal($id)
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin)) {
    Write-Host (Get-PadScreenText "需要管理员权限来安装虚拟显示器驱动，正在请求 UAC ..." "Windows needs administrator approval to install the virtual display driver…") -ForegroundColor Yellow
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Version $Version"
    try {
        Start-Process -FilePath "powershell.exe" -ArgumentList $arguments -Verb RunAs -Wait
    } catch {
        Write-Host (Get-PadScreenText "已取消管理员授权。" "Administrator approval was canceled.") -ForegroundColor Red
    }
    exit
}

Write-Host ""
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host (Get-PadScreenText "  PadScreen 扩展模式 · 虚拟显示器安装" "  PadScreen · Virtual display setup for Extend mode") -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host ""
Write-Host (Get-PadScreenText "将安装 Parsec 虚拟显示器驱动。" "Setup will install Parsec Virtual Display Driver.") -ForegroundColor Gray
Write-Host (Get-PadScreenText "来源：https://github.com/nomi-san/parsec-vdd" "Source: https://github.com/nomi-san/parsec-vdd") -ForegroundColor DarkGray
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
    Write-Host (Get-PadScreenText "查询 Release 失败，尝试已知下载地址。" "Could not look up the release. Trying the standard download URL.") -ForegroundColor DarkYellow
    $setupAsset = [pscustomobject]@{ browser_download_url = "https://github.com/nomi-san/parsec-vdd/releases/download/$Version/ParsecVDisplay-v0.45-setup.exe" }
}

$downloaded = $false
if ($setupAsset) {
    try {
        Write-Host ((Get-PadScreenText "下载：" "Download: ") + $setupAsset.browser_download_url) -ForegroundColor Gray
        Invoke-WebRequest -Uri $setupAsset.browser_download_url -OutFile $setup -UseBasicParsing -TimeoutSec 300
        if ((Get-Item $setup).Length -gt 500KB) { $downloaded = $true }
    } catch {
        Write-Host ((Get-PadScreenText "安装包下载失败：" "Could not download the installer: ") + $_.Exception.Message) -ForegroundColor DarkYellow
    }
}

if (-not $downloaded) {
    $zip = Join-Path $work "vdd.zip"
    $zipUrl = if ($zipAsset) { $zipAsset.browser_download_url } else { "https://github.com/nomi-san/parsec-vdd/releases/download/$Version/ParsecVDisplay-v0.45-portable.zip" }
    Write-Host ((Get-PadScreenText "安装包下载失败，尝试 portable 包：" "Trying the portable package: ") + $zipUrl) -ForegroundColor DarkYellow
    Invoke-WebRequest -Uri $zipUrl -OutFile $zip -UseBasicParsing -TimeoutSec 300
    $extract = Join-Path $work "portable"
    Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
    Expand-Archive -Path $zip -DestinationPath $extract -Force
    $driver = Get-ChildItem $extract -Filter "parsec-vdd-*.exe" | Select-Object -First 1
    if (-not $driver) { throw (Get-PadScreenText "压缩包里没有找到驱动安装程序。" "Driver installer not found in the archive.") }
    Write-Host (Get-PadScreenText "静默安装虚拟显示器驱动 ..." "Installing the virtual display driver…") -ForegroundColor Cyan
    $p = Start-Process -FilePath $driver.FullName -ArgumentList "/S" -Wait -PassThru
    Write-Host ((Get-PadScreenText "驱动安装退出码：" "Driver exit code: ") + $p.ExitCode) -ForegroundColor Gray
    Start-Process -FilePath (Join-Path $extract "ParsecVDisplay.exe")
    Write-Host ""
    Write-Host (Get-PadScreenText "已安装驱动并打开控制面板。请点 Add display 添加虚拟屏。" "Driver setup finished. Click Add display in the control panel.") -ForegroundColor Green
    Write-Host (Get-PadScreenText "然后回到 PadScreen 点刷新列表。" "Return to PadScreen and click Refresh.") -ForegroundColor Green
    Read-Host (Get-PadScreenText "按 Enter 退出" "Press Enter to exit")
    exit
}

Write-Host (Get-PadScreenText "静默安装（约 10-30 秒）..." "Installing in the background (about 10–30 seconds)…") -ForegroundColor Cyan
$install = Start-Process -FilePath $setup -ArgumentList "/S" -Wait -PassThru
Write-Host ((Get-PadScreenText "安装程序退出码：" "Installer exit code: ") + $install.ExitCode) -ForegroundColor Gray

$candidates = @(
    (Join-Path $env:ProgramFiles "ParsecVDisplay\vdd.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "ParsecVDisplay\vdd.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\ParsecVDisplay\vdd.exe"),
    (Join-Path $env:LOCALAPPDATA "ParsecVDisplay\vdd.exe")
)
$vdd = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($vdd) {
    Write-Host ""
    Write-Host ((Get-PadScreenText "安装成功：" "Installed: ") + $vdd) -ForegroundColor Green
    try { & $vdd -v } catch { }
    Write-Host ""
    Write-Host (Get-PadScreenText "接下来：" "Next steps") -ForegroundColor Yellow
    Write-Host (Get-PadScreenText "  1. 回到 PadScreen，点刷新列表" "  1. Return to PadScreen and click Refresh.")
    Write-Host (Get-PadScreenText "  2. 点添加虚拟屏" "  2. Click Add display.")
    Write-Host (Get-PadScreenText "  3. 在 Windows 显示设置里确认是扩展这些显示器" "  3. In Windows Display settings, select Extend these displays.")
    Write-Host (Get-PadScreenText "  4. 在 PadScreen 的显示器里选择带虚拟标记的那块屏" "  4. Select the new screen marked Virtual in PadScreen.")
} else {
    Write-Host ""
    Write-Host (Get-PadScreenText "安装程序已结束，但没有找到 vdd.exe。" "The installer finished, but vdd.exe was not found.") -ForegroundColor Yellow
    Write-Host (Get-PadScreenText "请打开开始菜单里的 ParsecVDisplay，点 Add display 添加虚拟屏。" "Open ParsecVDisplay from the Start menu and click Add display.") -ForegroundColor Yellow
    $panel = Get-ChildItem $env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA "Programs") -Filter "ParsecVDisplay.exe" -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($panel) { Start-Process $panel.FullName }
}

Write-Host ""
Read-Host (Get-PadScreenText "按 Enter 退出" "Press Enter to exit")
