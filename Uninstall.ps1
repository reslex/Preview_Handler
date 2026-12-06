#Requires -RunAsAdministrator
<#
    Unregisters VideoPreviewHandler.dll. Preview handler associations are only removed
    when they still point at this handler, so any other registered handler is left
    untouched. Must be run elevated.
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

$previewHandlerGuid = "{8895b1c6-b41f-4c1c-a562-0d564250836f}"

function Add-AssociationTargets {
    param($Attribute, $Targets)

    switch ($Attribute.AssociationType.ToString()) {
        "AllFiles"            { $Targets.Add("*"); return }
        "Directory"           { $Targets.Add("Directory"); return }
        "Folder"              { $Targets.Add("Folder"); return }
        "Drive"               { $Targets.Add("Drive"); return }
        "AllFilesAndFolders"  { $Targets.Add("*"); $Targets.Add("Directory"); return }
        "DirectoryBackground" { $Targets.Add("Directory\Background"); return }
        "DesktopBackground"   { $Targets.Add("DesktopBackground"); return }
    }

    foreach ($association in $Attribute.Associations) {
        if (-not [string]::IsNullOrWhiteSpace($association)) {
            $Targets.Add($association)
        }
    }
}

function Get-ShellTargets {
    param([string]$AssemblyPath)

    # Load bytes rather than LoadFrom so this session does not keep the DLL locked.
    $folder = Split-Path -Parent $AssemblyPath
    [AppDomain]::CurrentDomain.add_AssemblyResolve({
        param($sender, $eventArgs)
        $name = (New-Object System.Reflection.AssemblyName($eventArgs.Name)).Name
        $candidate = Join-Path $folder "$name.dll"
        if (Test-Path $candidate) { return [System.Reflection.Assembly]::LoadFrom($candidate) }
        return $null
    })

    $assembly = [System.Reflection.Assembly]::Load(
        [System.IO.File]::ReadAllBytes($AssemblyPath))
    $handler = $assembly.GetType("VideoPreviewHandler.VideoPreviewHandler", $true)

    $clsid = $null
    $targets = New-Object System.Collections.Generic.List[string]

    foreach ($attribute in $handler.GetCustomAttributes($false)) {
        $name = $attribute.GetType().Name

        if ($name -eq "GuidAttribute") {
            $clsid = "{" + $attribute.Value + "}"
        }
        elseif ($name -eq "COMServerAssociationAttribute") {
            Add-AssociationTargets -Attribute $attribute -Targets $targets
        }
    }

    if (-not $clsid) { throw "The handler class has no Guid attribute." }

    [pscustomobject]@{
        Clsid   = $clsid
        Targets = $targets
    }
}

Write-Host "Reading handler associations from $dll ..."
$info = Get-ShellTargets -AssemblyPath $dll

Write-Host "Removing preview handler associations ..."
$classes = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::ClassesRoot,
    [Microsoft.Win32.RegistryView]::Registry64)
$machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::LocalMachine,
    [Microsoft.Win32.RegistryView]::Registry64)
foreach ($target in $info.Targets) {
    $shellex = $classes.OpenSubKey("$target\shellex", $true)
    if ($shellex -eq $null) { continue }

    try {
        $existing = $shellex.OpenSubKey($previewHandlerGuid)
        if ($existing -ne $null) {
            $current = $existing.GetValue("")
            $existing.Close()

            if ([string]::Equals($current, $info.Clsid, [System.StringComparison]::OrdinalIgnoreCase)) {
                $shellex.DeleteSubKeyTree($previewHandlerGuid, $false)
            }
        }
    }
    finally {
        $shellex.Close()
    }
}

$approved = $machine.OpenSubKey(
    "SOFTWARE\Microsoft\Windows\CurrentVersion\PreviewHandlers", $true)
if ($approved -ne $null) {
    try {
        if ($approved.GetValue($info.Clsid) -ne $null) {
            $approved.DeleteValue($info.Clsid, $false)
        }
    }
    finally {
        $approved.Close()
    }
}

$clsidKey = $classes.OpenSubKey("CLSID\$($info.Clsid)", $true)
if ($clsidKey -ne $null) {
    try {
        if ($clsidKey.GetValue("DisableLowILProcessIsolation") -ne $null) {
            $clsidKey.DeleteValue("DisableLowILProcessIsolation", $false)
        }
    }
    finally {
        $clsidKey.Close()
    }
}

# The setup falls back to the per-user class key when the machine key cannot be
# written, so the flag has to be removed there too.
$userClasses = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::CurrentUser,
    [Microsoft.Win32.RegistryView]::Registry64)
$userClsidKey = $userClasses.OpenSubKey("Software\Classes\CLSID\$($info.Clsid)", $true)
if ($userClsidKey -ne $null) {
    try {
        if ($userClsidKey.GetValue("DisableLowILProcessIsolation") -ne $null) {
            $userClsidKey.DeleteValue("DisableLowILProcessIsolation", $false)
        }
    }
    finally {
        $userClsidKey.Close()
    }
}
$userClasses.Close()

$machine.Close()
$classes.Close()

& $regasm $dll /unregister
Write-Host "Unregistered. Restarting Explorer..."
Stop-Process -Name explorer -Force
Start-Process explorer.exe
