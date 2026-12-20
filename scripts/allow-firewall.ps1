#requires -Version 5.1
<#
    给 PadScreen 添加 Windows 防火墙入站规则（TCP 8765）。
    需要管理员权限；脚本会自动请求 UAC。
#>
[CmdletBinding()]
param([int]$Port = 8765)

$ErrorActionPreference = "Stop"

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
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Port $Port"
    Start-Process -FilePath "powershell.exe" -ArgumentList $arguments -Verb RunAs -Wait
    exit
}

$name = "PadScreen (TCP $Port)"
netsh advfirewall firewall delete rule name="$name" | Out-Null
netsh advfirewall firewall add rule name="$name" dir=in action=allow protocol=TCP localport=$Port profile=private,domain | Out-Null
Write-Host (Get-PadScreenText "已添加防火墙规则：$name（仅专用/域网络）" "Added firewall rule $name (private and domain networks only).") -ForegroundColor Green
Read-Host (Get-PadScreenText "按 Enter 退出" "Press Enter to exit")
