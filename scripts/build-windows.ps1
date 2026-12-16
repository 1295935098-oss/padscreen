#requires -Version 5.1
<#
    构建 PadScreen Windows 单文件版并打包 zip。
    需要 .NET 8 SDK；没有 Mac 也能构建 Windows 端。
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$Version = "1.0.10"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\PadScreen.Windows\PadScreen.Windows.csproj"
$out = Join-Path $root "dist\PadScreen-$Runtime"
$zip = Join-Path $root "dist\PadScreen-$Runtime-v$Version.zip"

Write-Host "清理输出 ..." -ForegroundColor Cyan
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zip -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $out | Out-Null

Write-Host "发布自包含单文件版本 ..." -ForegroundColor Cyan
dotnet publish $project -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败" }

Copy-Item (Join-Path $root "runtime\*") $out -Force
Copy-Item (Join-Path $root "src\PadScreen.Windows\Assets\padscreen.ico") $out -Force
$usbDir = Join-Path $root "tools\usb"
if (Test-Path $usbDir) {
    Copy-Item $usbDir (Join-Path $out "usb") -Recurse -Force
}
$vddDir = Join-Path $root "tools\vdd"
$vddSetup = Join-Path $vddDir "ParsecVDisplay-setup.exe"
if (-not (Test-Path $vddSetup)) {
    Write-Host "下载虚拟显示器驱动（仅源码构建时，打包版已内置）..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $vddDir | Out-Null
    & curl.exe -L --connect-timeout 20 --max-time 300 -o $vddSetup "https://github.com/nomi-san/parsec-vdd/releases/download/v0.45.1/ParsecVDisplay-v0.45-setup.exe"
    if (-not (Test-Path $vddSetup) -or (Get-Item $vddSetup).Length -lt 2000000) {
        throw "虚拟显示器驱动下载失败；请手动把 ParsecVDisplay-setup.exe 放到 tools\vdd\"
    }
}
if (Test-Path $vddDir) {
    Copy-Item $vddDir (Join-Path $out "vdd") -Recurse -Force
}
Copy-Item (Join-Path $root "scripts\install-virtual-display.ps1") $out -Force
Copy-Item (Join-Path $root "scripts\allow-firewall.ps1") $out -Force
Copy-Item (Join-Path $root "README.md") (Join-Path $out "使用说明.md") -Force
$docsDir = Join-Path $root "docs"
if (Test-Path $docsDir) {
    Copy-Item $docsDir (Join-Path $out "docs") -Recurse -Force
}
$license = Join-Path $root "LICENSE"
if (Test-Path $license) { Copy-Item $license $out -Force }

Write-Host "打包 zip ..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip -CompressionLevel Optimal
Write-Host ""
Write-Host ("完成：" + $zip) -ForegroundColor Green
$sizeMb = (Get-Item $zip).Length / 1MB
Write-Host ("大小：" + $sizeMb.ToString("N1") + " MB") -ForegroundColor Green
