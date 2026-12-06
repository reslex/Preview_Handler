# Builds the handler and packs its Release output into a single setup EXE.
# Run after any code change:  powershell -ExecutionPolicy Bypass -File .\Build-Installer.ps1

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$handlerProject = Join-Path $root "VideoPreviewHandler.csproj"
$handlerBin = Join-Path $root "bin\x64\Release\net48"
$installerProject = Join-Path $root "Installer\VideoPreviewHandlerSetup.csproj"
$payload = Join-Path $root "Installer\payload.zip"
$dist = Join-Path $root "dist"

Write-Host "Building preview handler ..."
& dotnet build $handlerProject -c Release -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw "Handler build failed." }

if (Test-Path $payload) { Remove-Item $payload -Force }

Write-Host "Packing handler output into payload.zip ..."
Add-Type -AssemblyName System.IO.Compression.FileSystem
# Symbols and XML docs are left out on purpose: a PDB (and any file that points at one)
# records the absolute build path, which would publish the builder's user name.
$archive = [System.IO.Compression.ZipFile]::Open($payload, 'Create')
try {
    Get-ChildItem -LiteralPath $handlerBin -Recurse -File |
        Where-Object { $_.Extension -ne '.pdb' -and $_.Extension -ne '.xml' } |
        ForEach-Object {
            $relative = $_.FullName.Substring($handlerBin.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $_.FullName, $relative,
                [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
}
finally {
    $archive.Dispose()
}

Write-Host "Building installer ..."
& dotnet build $installerProject -c Release -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw "Installer build failed." }

New-Item -ItemType Directory -Force -Path $dist | Out-Null
$exe = Join-Path $root "Installer\bin\x64\Release\net48\VideoPreviewHandlerSetup.exe"
$output = Join-Path $dist "VideoPreviewHandlerSetup.exe"
Copy-Item $exe $output -Force

Write-Host ""
Write-Host "Installer ready: $output"
Write-Host "Double-click it; it asks for Administrator rights and does everything else."
