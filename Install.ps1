#Requires -RunAsAdministrator
<#
    Registers VideoPreviewHandler.dll as a COM preview handler and wires the preview
    handler associations the assembly declares (wildcard "*" plus every extension).
    RegAsm handles the COM class entries; the shell association keys are written here
    explicitly so the wildcard registration is always present. Must be run elevated.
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

    # Load a private copy of the bytes and resolve dependencies from the build folder.
    # Assembly::LoadFrom would lock the DLL until this PowerShell session exits, which
    # then blocks rebuilding it while the window stays open.
    $folder = Split-Path -Parent $AssemblyPath
    $resolve = {
        param($sender, $eventArgs)
        $name = (New-Object System.Reflection.AssemblyName($eventArgs.Name)).Name
        $candidate = Join-Path $folder "$name.dll"
        if (Test-Path $candidate) { return [System.Reflection.Assembly]::LoadFrom($candidate) }
        return $null
    }

    [AppDomain]::CurrentDomain.add_AssemblyResolve($resolve)

    $assembly = [System.Reflection.Assembly]::Load(
        [System.IO.File]::ReadAllBytes($AssemblyPath))

    $handler = $assembly.GetType("VideoPreviewHandler.VideoPreviewHandler", $true)

    $clsid = $null
    $displayName = $null
    $targets = New-Object System.Collections.Generic.List[string]

    foreach ($attribute in $handler.GetCustomAttributes($false)) {
        $name = $attribute.GetType().Name

        if ($name -eq "GuidAttribute") {
            $clsid = "{" + $attribute.Value + "}"
        }
        elseif ($name -eq "DisplayNameAttribute") {
            $displayName = $attribute.DisplayName
        }
        elseif ($name -eq "COMServerAssociationAttribute") {
            Add-AssociationTargets -Attribute $attribute -Targets $targets
        }
    }

    if (-not $clsid) { throw "The handler class has no Guid attribute." }
    if (-not $displayName) { $displayName = "Video Hover Preview" }

    [pscustomobject]@{
        Clsid       = $clsid
        DisplayName = $displayName
        Targets     = $targets
    }
}

Write-Host "Reading handler associations from $dll ..."
$info = Get-ShellTargets -AssemblyPath $dll
Write-Host ("  CLSID:  " + $info.Clsid)
Write-Host ("  name:   " + $info.DisplayName)
Write-Host ("  types:  " + $info.Targets.Count + " association(s)")

Write-Host "Registering COM class ..."
& $regasm $dll /codebase
if ($LASTEXITCODE -ne 0) {
    Write-Error "RegAsm failed with exit code $LASTEXITCODE"
    exit 1
}

Write-Host "Writing preview handler associations ..."
# Explicit 64-bit views: a 32-bit PowerShell host would otherwise write into the
# redirected WOW6432Node view and the shell would never see it.
$classes = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::ClassesRoot,
    [Microsoft.Win32.RegistryView]::Registry64)
$machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::LocalMachine,
    [Microsoft.Win32.RegistryView]::Registry64)

foreach ($target in $info.Targets) {
    $key = $classes.CreateSubKey("$target\shellex\$previewHandlerGuid")
    if ($key -ne $null) {
        $key.SetValue("", $info.Clsid)
        $key.Close()
    }
}

$approved = $machine.CreateSubKey(
    "SOFTWARE\Microsoft\Windows\CurrentVersion\PreviewHandlers")
$approved.SetValue($info.Clsid, $info.DisplayName)
$approved.Close()

# RegAsm does not write this flag from the PreviewHandler attribute. Without it the
# handler is hosted in the low-integrity prevhost surrogate, where writing tags to
# %APPDATA% and to the previewed file fails with "Access is denied". The shell only
# honours the machine value, so write HKLM directly: a write through HKCR is
# redirected into HKCU whenever a per-user class key exists.
$clsidPath = "SOFTWARE\Classes\CLSID\$($info.Clsid)"
$clsidKey = $machine.CreateSubKey($clsidPath)
if ($clsidKey -eq $null) {
    throw "Could not create HKLM\$clsidPath"
}
$clsidKey.SetValue("DisableLowILProcessIsolation", 1,
    [Microsoft.Win32.RegistryValueKind]::DWord)
$stored = $clsidKey.GetValue("DisableLowILProcessIsolation")
$clsidKey.Close()

$userClasses = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
    [Microsoft.Win32.RegistryHive]::CurrentUser,
    [Microsoft.Win32.RegistryView]::Registry64)
$userClsidKey = $userClasses.OpenSubKey("Software\Classes\CLSID\$($info.Clsid)", $true)
if ($userClsidKey -ne $null) {
    if ($userClsidKey.GetValue("DisableLowILProcessIsolation") -ne $null) {
        $userClsidKey.DeleteValue("DisableLowILProcessIsolation", $false)
        Write-Host "  removed stale per-user DisableLowILProcessIsolation"
    }
    $userClsidKey.Close()
}
$userClasses.Close()

$machine.Close()
$classes.Close()

if ($stored -ne 1) {
    throw "DisableLowILProcessIsolation could not be verified at HKLM\$clsidPath"
}
Write-Host "  DisableLowILProcessIsolation = $stored"

Write-Host "Registered successfully. Restarting Explorer so it picks up the new handler..."
Stop-Process -Name explorer -Force
Start-Process explorer.exe

Write-Host ""
Write-Host "Done. Open File Explorer, turn on the Preview Pane (Alt+P), and select a file."
