<#
    Removes the "Mark of the Web" (the Zone.Identifier marker Windows attaches to files
    downloaded from the internet) from every file in a folder, recursively.

    Why this exists: since the October 2025 Windows security update, File Explorer's
    Preview Pane refuses to preview ANY file - regardless of which preview handler is
    registered for it, including this project's - if that file is marked as coming from
    the internet. This is enforced by Explorer itself, before your preview handler is
    even instantiated, so no amount of code in the handler can work around it. The only
    real fix is removing the mark from files you trust.

    This does NOT disable the security feature system-wide (that's not something you'd
    want to do lightly - it exists to prevent a real NTLM-credential-leak attack via
    malicious file previews). It only clears the flag on the specific files you point it
    at, which is the same as right-clicking each file individually and choosing
    Properties > Unblock, just in bulk.

    Usage:
        .\Unblock-Videos.ps1 -Path "$env:USERPROFILE\Downloads"
        .\Unblock-Videos.ps1 -Path "$env:USERPROFILE\Downloads" -Extensions ".mp4",".mkv"
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Path,

    [string[]]$Extensions = @(".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm",
                               ".flv", ".gif", ".jpg", ".jpeg", ".png", ".bmp")
)

if (-not (Test-Path $Path)) {
    Write-Error "Path not found: $Path"
    exit 1
}

$files = Get-ChildItem -Path $Path -Recurse -File | Where-Object { $Extensions -contains $_.Extension.ToLower() }

if ($files.Count -eq 0) {
    Write-Host "No matching files found under $Path."
    exit 0
}

Write-Host "Unblocking $($files.Count) file(s) under $Path ..."
$files | Unblock-File

Write-Host "Done. If previews still show the security warning right after this, restart"
Write-Host "Explorer once (Windows caches the zone per-session due to a known bug):"
Write-Host "  Stop-Process -Name explorer -Force; Start-Process explorer.exe"
