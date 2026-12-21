#requires -Version 5.1
<#
    Package the Windows x64 app into a clean directory. Supply the AMF DLL and
    matching license as in build-windows.yml for hardware H.264 support.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [ValidateSet('win-x64')][string]$Runtime = 'win-x64',
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version = '1.0.16',
    [switch]$RequireAmf,
    [switch]$SkipZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\PadScreen.Windows\PadScreen.Windows.csproj'
$sourceVersion = ([xml](Get-Content -Raw -Encoding UTF8 -LiteralPath $project)).Project.PropertyGroup.Version
if ($Version -ne $sourceVersion) { throw "Requested version $Version does not match project $sourceVersion" }

# Never package a previous installation, settings, logs or locally added tools.
$run = Join-Path $root ('dist\build-' + [Guid]::NewGuid().ToString('N'))
$out = Join-Path $run 'PadScreen\Windows-x64'
$zip = Join-Path $run "PadScreen-$Version-Windows-x64.zip"
New-Item -ItemType Directory -Path $out -Force | Out-Null
& dotnet publish $project -c $Configuration -r $Runtime --self-contained true -o $out
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
$app = Get-Item -LiteralPath (Join-Path $out 'PadScreen.exe')
if ($app.Length -lt 20000000 -or $app.VersionInfo.FileVersion -ne "$Version.0") {
    throw "Unexpected PadScreen executable version or size"
}

$amf = Join-Path $root 'PadScreen.Amf.dll'
$amfLicense = Join-Path $root 'amd-sdk\LICENSE.txt'
if (-not (Test-Path -LiteralPath $amfLicense)) { $amfLicense = Join-Path $root 'AMD-AMF-LICENSE.txt' }
if (Test-Path -LiteralPath $amf) {
    if (-not (Test-Path -LiteralPath $amfLicense)) { throw 'Missing AMD-AMF-LICENSE.txt or amd-sdk/LICENSE.txt' }
    Copy-Item -LiteralPath $amf -Destination $out
    Copy-Item -LiteralPath $amfLicense -Destination (Join-Path $out 'AMD-AMF-LICENSE.txt')
} elseif ($RequireAmf) {
    throw 'Missing PadScreen.Amf.dll'
} else {
    Write-Warning 'No AMF bridge. This local build uses the JPEG compatibility path.'
}

$mf = Join-Path $root 'PadScreen.Mf.dll'
if (Test-Path -LiteralPath $mf) {
    Copy-Item -LiteralPath $mf -Destination $out
} elseif ($RequireAmf) {
    throw 'Missing PadScreen.Mf.dll'
}

$usb = Join-Path $out 'usb'
$vdd = Join-Path $out 'vdd'
New-Item -ItemType Directory -Path $usb,$vdd | Out-Null
foreach ($file in 'getopt.dll','imobiledevice-net-lighthouse.dll','iproxy.exe','plist.dll','usbmuxd.dll','vcruntime140.dll','README.txt') {
    Copy-Item -LiteralPath (Join-Path $root "tools\usb\$file") -Destination $usb
}
foreach ($file in 'turbojpeg.dll','THIRD-PARTY-NOTICES.md','TurboJPEG-LICENSE.txt') {
    Copy-Item -LiteralPath (Join-Path $root "runtime\$file") -Destination $out
}
foreach ($file in 'src\PadScreen.Windows\Assets\padscreen.ico','LICENSE','scripts\allow-firewall.ps1','scripts\install-virtual-display.ps1') {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $out
}
Copy-Item -LiteralPath (Join-Path $root '使用说明.txt') -Destination (Join-Path $run 'PadScreen\00-先读我.txt')
Copy-Item -LiteralPath (Join-Path $root 'docs\third-party.md') -Destination $out
Copy-Item -LiteralPath (Join-Path $root 'tools\vdd\README.txt') -Destination $vdd

# Only the exact installer checked against upstream v0.45.1 may enter the build.
$src = Join-Path $root 'tools\vdd\ParsecVDisplay-setup.exe'
$setup = Join-Path $vdd 'ParsecVDisplay-setup.exe'
$uri = 'https://github.com/nomi-san/parsec-vdd/releases/download/v0.45.1/ParsecVDisplay-v0.45-setup.exe'
if (Test-Path -LiteralPath $src) {
    Copy-Item -LiteralPath $src -Destination $setup
} else {
    & curl.exe --fail --silent --show-error --location --retry 3 --connect-timeout 20 --max-time 300 --output $setup $uri
    if ($LASTEXITCODE -ne 0) { throw 'Virtual display installer download failed' }
}
if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne '4f317796e092ffa5420f6f1341242f085e8a7bf57a67878192e5fcd89816b759') {
    throw 'Unexpected SHA-256 for ParsecVDisplay v0.45.1'
}
Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256
if (-not $SkipZip) {
    Compress-Archive -LiteralPath (Join-Path $run 'PadScreen') -DestinationPath $zip -CompressionLevel Optimal
    Get-FileHash -LiteralPath $zip -Algorithm SHA256
}
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GITHUB_OUTPUT) {
    "artifact_dir=$run\PadScreen" | Out-File -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8 -Append
}
Write-Host "Output directory: $out"
