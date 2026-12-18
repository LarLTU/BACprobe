# Builds the download a technician gets: the app and the command line, each one self-contained .exe (no .NET install needed),
# plus README and LICENSE, zipped, with a SHA-256 checksum beside it.
# Used by CI and the release workflow; run it locally the same way:  pwsh build/publish.ps1 -Version 0.1.0
param(
    [string]$Version = "0.0.0-local",
    [string]$Out = "artifacts"
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$Out = [System.IO.Path]::GetFullPath((Join-Path (Get-Location) $Out))
$name = "BACprobe-$Version-win-x64"
$stage = Join-Path $Out $name
$zip = Join-Path $Out "$name.zip"

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $stage | Out-Null

# Single file, compressed, native libraries (WPF, SQLite) inside the exe. No trimming: WPF is not trim-safe.
$common = @(
    "-c", "Release", "-r", "win-x64", "--self-contained",
    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none", "-p:Version=$Version", "-nologo"
)

dotnet publish (Join-Path $root "src/BACprobe.App") @common -o $stage
if ($LASTEXITCODE -ne 0) { throw "Publishing the app failed." }
# The CLI goes in its own folder: bacprobe.exe and BACprobe.App.exe would be one name apart on a case-insensitive disk.
dotnet publish (Join-Path $root "src/BACprobe.Cli") @common -o (Join-Path $stage "cli")
if ($LASTEXITCODE -ne 0) { throw "Publishing the command line failed." }

Copy-Item (Join-Path $root "README.md"), (Join-Path $root "LICENSE") $stage

if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash  $name.zip" -NoNewline

Write-Host "Built $zip"
Write-Host "SHA-256 $hash"
if ($env:GITHUB_OUTPUT) {
    Add-Content $env:GITHUB_OUTPUT "zip=$zip"
    Add-Content $env:GITHUB_OUTPUT "name=$name"
}
