$ErrorActionPreference='Stop'
if([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 18765){ throw 'Close the running PadScreen USB session before running the fixture' }
$folder=Join-Path $PSScriptRoot ('bin/trust-'+[Guid]::NewGuid().ToString('N'))
$usb=Join-Path $folder 'usb'
dotnet build "$PSScriptRoot/PadScreen.Tests.csproj" -c Release --no-restore -p:Scenario=Trust -o $folder
if($LASTEXITCODE){ throw 'Trust test build failed' }
New-Item -ItemType Directory -Path $usb | Out-Null
New-Item -ItemType File -Path "$usb/fixture-only" | Out-Null
$exe = Join-Path $usb 'iproxy.exe'
$source = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'fixtures\TrustBridge.cs')).Path
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:exe "/out:$exe" $source
if($LASTEXITCODE){ throw 'Bridge build failed' }
& "$folder/PadScreen.Tests.exe"
if($LASTEXITCODE){ throw 'USB recovery regression' }
