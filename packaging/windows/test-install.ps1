# Exercise the actual setup EXE only on a clean, disposable GitHub-hosted VM.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    !$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Disposable GitHub Windows runner required' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Administrator required' }

$setup = Join-Path $env:RUNNER_TEMP 'padscreen-setup\PadScreen-1.0.15-Setup-x64-r2.exe'
$zip = Join-Path $env:RUNNER_TEMP 'PadScreen-1.0.15-Windows-x64.zip'
$expected = Join-Path $env:RUNNER_TEMP 'official-Windows'
$dir = Join-Path $env:ProgramFiles 'PadScreen for Windows'
$app = Join-Path $dir 'PadScreen.exe'
$remove = Join-Path $dir 'Uninstall.exe'
$arp = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PadScreen.Windows.1295935098-oss'
$desktop = Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'PadScreen.lnk'
$menu = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'PadScreen.lnk'
$sentinel = Join-Path $dir 'user-data.txt'
# WScript.Shell converts shortcut paths through the active ANSI code page.
# Explorer's ShellLinkObject preserves the full Unicode strings stored by NSIS.
$explorer = New-Object -ComObject Shell.Application
foreach ($item in @($dir, $desktop, $menu, $arp, $expected)) {
    if (Test-Path -LiteralPath $item) { throw "Test requires a clean runner ($item)" }
}
if (Get-Process -Name PadScreen -ErrorAction SilentlyContinue) { throw 'PadScreen is already running' }
$hash = (Get-FileHash -LiteralPath $setup).Hash
if ((Get-Content -LiteralPath "$setup.sha256" -Raw).Trim() -ne "$hash  $(Split-Path $setup -Leaf)") {
    throw 'Installer checksum mismatch'
}
if ((Get-Item -LiteralPath $setup).VersionInfo.FileVersion -ne '1.0.15.2') { throw 'Incorrect setup version' }
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $expected)
$base = Join-Path $expected 'PadScreen\Windows-x64'
$manifest = @{ 'Readme.txt' = (Get-FileHash -LiteralPath "$expected\PadScreen\00-先读我.txt").Hash }
foreach ($file in (Get-ChildItem -LiteralPath $base -Recurse -File)) {
    $manifest[[IO.Path]::GetRelativePath($base, $file.FullName)] = (Get-FileHash -LiteralPath $file.FullName).Hash
}
if ($manifest.Count -ne 35) { throw 'Incorrect reference file count' }

function Invoke-SetupTest([string] $Path, [int] $Code = 0) {
    $p = Start-Process -FilePath $Path -ArgumentList '/S' -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne $Code) { throw "Expected $Code, got $($p.ExitCode) for $Path" }
}

function Assert-NoStage {
    foreach ($name in @('.setup-new', '.setup-restore')) {
        if (Test-Path -LiteralPath (Join-Path $dir $name)) { throw "Left staging files: $name" }
    }
}

function Assert-PadScreenInstalled {
    Assert-NoStage
    foreach ($item in $manifest.GetEnumerator()) {
        if ((Get-FileHash -LiteralPath (Join-Path $dir $item.Key)).Hash -ne $item.Value) {
            throw "Changed content: $($item.Key)"
        }
    }
    if ((Get-Item -LiteralPath $app).VersionInfo.FileVersion -ne '1.0.15.0') { throw 'Incorrect app version' }
    if (!(Test-Path -LiteralPath $remove -PathType Leaf)) { throw 'No uninstaller' }
    foreach ($path in @($desktop, $menu)) {
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "No shortcut at $path" }
        $link = $explorer.NameSpace((Split-Path $path -Parent)).ParseName((Split-Path $path -Leaf)).GetLink
        $icon = [string]::Empty
        $iconIndex = $link.GetIconLocation([ref]$icon)
        if ($link.Path -ne $app -or $link.WorkingDirectory.TrimEnd('\') -ne $dir -or
            $icon -ne $app -or $iconIndex -ne 0 -or $link.Arguments) {
            Write-Host "Expected [$app], directory [$dir]"
            Write-Host "Target [$($link.Path)] working directory [$($link.WorkingDirectory)] icon [$icon,$iconIndex]"
            throw "Bad shortcut: $path"
        }
        $items = @(Get-ChildItem -LiteralPath (Split-Path $path -Parent) -Filter 'PadScreen*.lnk')
        if ($items.Count -ne 1) { throw "Duplicate shortcut: $path" }
    }
    $reg = Get-ItemProperty -LiteralPath $arp
    if ($reg.DisplayVersion -ne '1.0.15' -or $reg.InstallLocation -ne $dir -or
        $reg.DisplayName -ne 'PadScreen for Windows' -or $reg.UninstallString -ne ('"' + $remove + '"') -or
        $reg.QuietUninstallString -ne ('"' + $remove + '" /S') -or $reg.EstimatedSize -lt 60000) {
        throw 'Incorrect installed-app entry'
    }
    if (Get-Process -Name PadScreen -ErrorAction SilentlyContinue) { throw 'Unexpected application launch' }
}

function Assert-PadScreenRemoved {
    Assert-NoStage
    foreach ($item in @($desktop, $menu, $arp, $remove)) {
        if (Test-Path -LiteralPath $item) { throw "Left an installer-owned item: $item" }
    }
    foreach ($key in $manifest.Keys) {
        if (Test-Path -LiteralPath (Join-Path $dir $key)) { throw "Not removed: $key" }
    }
}

Write-Host 'Reject a running app and reject an unrelated shortcut'
$mutex = [System.Threading.Mutex]::new($false, 'PadScreen.SingleInstance.v1')
try {
    Invoke-SetupTest $setup 1618
    Assert-PadScreenRemoved
} finally { $mutex.Dispose() }
[IO.File]::WriteAllText($desktop, 'unrelated file')
$guardHash = (Get-FileHash -LiteralPath $desktop).Hash
Invoke-SetupTest $setup 1638
if ((Get-FileHash -LiteralPath $desktop).Hash -ne $guardHash -or (Test-Path -LiteralPath $dir)) {
    throw 'Shortcut conflict was not preserved'
}
Remove-Item -LiteralPath $desktop

Write-Host 'Install and verify all 35 original files, both links and the Add/Remove Programs entry'
Invoke-SetupTest $setup
Assert-PadScreenInstalled
[IO.File]::WriteAllText($sentinel, 'keep this file')

Write-Host 'Lock an installed file during repair and uninstall, then verify rollback'
$lock = [IO.File]::Open((Join-Path $dir 'usb\iproxy.exe'), 'Open', 'Read', 'Read')
try {
    Invoke-SetupTest $setup 1603
    Assert-PadScreenInstalled
    # The NSIS uninstaller relaunches a temporary copy. Check the final state as well.
    $p = Start-Process -FilePath $remove -ArgumentList '/S' -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -notin @(0, 1603)) { throw "Unexpected uninstall result $($p.ExitCode)" }
    Assert-PadScreenInstalled
} finally { $lock.Dispose() }

Write-Host 'Repair a missing file and a missing shortcut without duplication'
Remove-Item -LiteralPath (Join-Path $dir 'Readme.txt')
Remove-Item -LiteralPath $menu
Invoke-SetupTest $setup
Assert-PadScreenInstalled

Write-Host 'Uninstall without deleting an unrelated file'
Invoke-SetupTest $remove
Assert-PadScreenRemoved
if ([IO.File]::ReadAllText($sentinel) -ne 'keep this file') { throw 'Lost user data' }
Remove-Item -LiteralPath $sentinel
[IO.Directory]::Delete($dir, $false)

Write-Host 'Reinstall and check complete removal in the absence of user data'
Invoke-SetupTest $setup
Assert-PadScreenInstalled
Invoke-SetupTest $remove
Assert-PadScreenRemoved
if (Test-Path -LiteralPath $dir) { throw 'Install directory should be gone' }

. "$PSScriptRoot/test-directory.ps1"

Write-Host 'Start PadScreen via the relocated desktop shortcut on the disposable runner'
Assert-PadScreenInstalled
Start-Process -FilePath $desktop -WindowStyle Hidden
$ready = $false
for ($i = 0; $i -lt 45; $i++) {
    Start-Sleep -Seconds 1
    try {
        $status = Invoke-RestMethod -Uri 'http://127.0.0.1:8765/health' -TimeoutSec 3 -NoProxy
        $web = Invoke-WebRequest -Uri 'http://127.0.0.1:8765/' -TimeoutSec 3 -NoProxy
    } catch { continue }
    $processes = @(Get-Process -Name PadScreen -ErrorAction SilentlyContinue | Where-Object Path -EQ $app)
    if ($processes.Count -eq 1 -and $status.app -eq 'PadScreen' -and $status.ok -and
        $status.version -eq '1.0.15' -and $web.StatusCode -eq 200 -and $web.Content -match 'PadScreen') {
        $ready = $true
        break
    }
}
if (!$ready) { throw 'The desktop link did not start the installed PadScreen web server' }
if ((Get-FileHash -LiteralPath $setup).Hash -ne $hash) { throw 'Installer hash changed during tests' }
Write-Host "PASS: install, directory UI, move, repair, rollback, uninstall, shortcut launch, local web client. SHA-256 $hash"
