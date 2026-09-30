#Requires -RunAsAdministrator
<#
    Registers VideoPreviewHandler.dll as a COM Preview Handler using RegAsm
    (the classic .NET Framework COM registration tool). Must be run elevated.
#>

$ErrorActionPreference = "Stop"

$dll = Join-Path $PSScriptRoot "bin\x64\Release\net48\VideoPreviewHandler.dll"
if (-not (Test-Path $dll)) {
    Write-Error "Build not found at:`n  $dll`nBuild the project first: dotnet build -c Release -p:Platform=x64"
    exit 1
}

$regasm = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
if (-not (Test-Path $regasm)) {
    Write-Error "RegAsm.exe not found at the expected path. Locate the 64-bit RegAsm.exe for .NET Framework 4.x on this machine and update this script."
    exit 1
}

Write-Host "Registering $dll ..."
& $regasm $dll /codebase
if ($LASTEXITCODE -ne 0) {
    Write-Error "RegAsm failed with exit code $LASTEXITCODE"
    exit 1
}

Write-Host "Registered successfully. Restarting Explorer so it picks up the new handler..."
Stop-Process -Name explorer -Force
Start-Process explorer.exe

Write-Host ""
Write-Host "Done. Open File Explorer, turn on the Preview Pane (Alt+P), and select a video, GIF, or image file."
