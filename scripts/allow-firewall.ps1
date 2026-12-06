#requires -Version 5.1
<#
    给 PadScreen 添加 Windows 防火墙入站规则（TCP 8765）。
    需要管理员权限；脚本会自动请求 UAC。
#>
[CmdletBinding()]
param([int]$Port = 8765)

$ErrorActionPreference = "Stop"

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
Write-Host "已添加防火墙规则：$name（仅专用/域网络）" -ForegroundColor Green
Read-Host "按 Enter 退出"
