#Requires -RunAsAdministrator
<#
    Unregisters VideoPreviewHandler.dll. Must be run elevated.
#>

$ErrorActionPreference = "Stop"

$dll = Join-Path $PSScriptRoot "bin\x64\Release\net48\VideoPreviewHandler.dll"
if (-not (Test-Path $dll)) {
    Write-Error "DLL not found at:`n  $dll"
    exit 1
}

$regasm = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
if (-not (Test-Path $regasm)) {
    Write-Error "RegAsm.exe not found at the expected path."
    exit 1
}

& $regasm $dll /unregister
Write-Host "Unregistered. Restarting Explorer..."
Stop-Process -Name explorer -Force
Start-Process explorer.exe
