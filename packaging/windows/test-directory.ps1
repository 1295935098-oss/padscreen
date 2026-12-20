# Run in the same disposable machine as test-install.ps1, after the clean uninstall.
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
    !$IsWindows -or !(Test-Path variable:manifest)) { throw 'Use the Windows verification workflow' }

function Set-TestLocation([string]$Folder) {
    $script:dir = $Folder
    $script:app = Join-Path $Folder 'PadScreen.exe'
    $script:remove = Join-Path $Folder 'Uninstall.exe'
    $script:sentinel = Join-Path $Folder 'user-data.txt'
}

function Invoke-InstallAt([string]$Target, [int]$Code = 0) {
    # NSIS expects /D as the final, unquoted option even for paths with spaces.
    $p = Start-Process -FilePath $setup -ArgumentList "/S /D=$Target" -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne $Code) { throw "Expected $Code, got $($p.ExitCode) for $Target" }
}

$firstDir = $dir
$drive = [IO.DriveInfo]::GetDrives() |
    Where-Object { $_.DriveType -eq 'Fixed' -and $_.IsReady -and $_.DriveFormat -eq 'NTFS' -and
        $_.Name -ne [IO.Path]::GetPathRoot($dir) -and $_.AvailableFreeSpace -gt 400MB } |
    Select-Object -First 1
$testBase = if ($drive) { $drive.RootDirectory.FullName } else { $env:RUNNER_TEMP }
$parent = Join-Path $testBase "PadScreen 测试 $env:GITHUB_RUN_ID"
$custom = Join-Path $parent '应用 目录\PadScreen for Windows'
$finalDir = Join-Path $parent '自定义文件夹 (x64)'
$occupied = Join-Path $parent 'keep this folder'
$old = Join-Path $env:RUNNER_TEMP 'PadScreen-1.0.15-Setup-x64.exe'
if ((Get-FileHash -LiteralPath $old).Hash -ne 'f02b65dd53ce3e25413aa657666ced3cb8acc0fdbb67a8045b5d1495543db049') {
    throw 'The original installer does not match the published SHA-256'
}
if (Test-Path -LiteralPath $parent) { throw 'Test directory exists' }
New-Item -ItemType Directory -Path $occupied | Out-Null
$keep = Join-Path $occupied 'Readme.txt'
[IO.File]::WriteAllText($keep, 'unrelated')
Write-Host 'Reject conflicting folders and a junction, including in silent mode'
Invoke-InstallAt $occupied 1638
if ([IO.File]::ReadAllText($keep) -ne 'unrelated') { throw 'Folder conflict did not preserve user data' }
$junction = Join-Path $parent 'redirect'
New-Item -ItemType Junction -Path $junction -Target $occupied | Out-Null
Invoke-InstallAt (Join-Path $junction 'app') 1638
if (Test-Path -LiteralPath (Join-Path $occupied 'app')) { throw 'Followed a directory junction' }
Assert-PadScreenRemoved

Write-Host 'Verify the actual directory page and cancel before changing anything'
. "$PSScriptRoot/test-directory-ui.ps1"
Invoke-DirectoryUI -Expected $firstDir
Assert-PadScreenRemoved

Write-Host "Migrate the exact previous installer to a Chinese folder on $([IO.Path]::GetPathRoot($custom))"
Invoke-SetupTest $old
Assert-PadScreenInstalled
Invoke-InstallAt (Join-Path $firstDir 'child') 1638
Assert-PadScreenInstalled
[IO.File]::WriteAllText($sentinel, 'leave in place')
$oldData = $sentinel
$hold = [IO.File]::Open((Join-Path $dir 'usb\iproxy.exe'), 'Open', 'Read', 'Read')
try {
    Invoke-InstallAt $custom 1603
    Assert-PadScreenInstalled
    if (Test-Path -LiteralPath $custom) { throw 'New folder left behind after failed move' }
} finally { $hold.Dispose() }

Write-Host "Original installation verified after locked move. Moving via the directory page to $custom"
Invoke-DirectoryUI -Expected $firstDir -Choose $custom
if ((Test-Path -LiteralPath $app) -or (Test-Path -LiteralPath $remove) -or
    [IO.File]::ReadAllText($oldData) -ne 'leave in place') { throw 'Unexpected state in the old folder' }
Set-TestLocation $custom
Assert-PadScreenInstalled
if (!$((Get-Acl -LiteralPath $dir).AreAccessRulesProtected)) { throw 'Custom app directory has inherited write access' }

Write-Host 'Verify the new directory is remembered for interactive and silent repair'
Invoke-DirectoryUI -Expected $custom
Invoke-SetupTest $setup
Assert-PadScreenInstalled
if (Test-Path -LiteralPath (Join-Path $firstDir 'PadScreen.exe')) { throw 'Second install created' }

Write-Host 'Uninstall from custom path, then install from scratch into a different folder'
Invoke-SetupTest $remove
Assert-PadScreenRemoved
if (Test-Path -LiteralPath $custom) { throw 'Custom installation left files behind' }
Invoke-InstallAt $finalDir
Set-TestLocation $finalDir
Assert-PadScreenInstalled
if ([IO.File]::ReadAllText($oldData) -ne 'leave in place' -or
    [IO.File]::ReadAllText($keep) -ne 'unrelated') { throw 'Lost unrelated data' }
Write-Host 'PASS: chooser, cancellation, previous-version migration, rollback, registration and custom paths'
