<#
.SYNOPSIS
    Packages Picture Organizer for release distribution.
.DESCRIPTION
    Builds and packages Picture Organizer into:
    1. Standalone self-contained Windows x64 distribution (.NET runtime included, ReadyToRun precompiled).
    2. Framework-dependent portable Windows x64 distribution (compact, requires .NET 10 Desktop Runtime).
    Generates .zip archives and SHA-256 checksums.
#>
[CmdletBinding()]
param (
    [string]$Version = "1.0.0",
    [string]$Configuration = "Release",
    [string]$OutputDir = "artifacts\dist"
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $repoRoot

$distRoot = Join-Path $repoRoot $OutputDir
if (Test-Path $distRoot) {
    Write-Host "Cleaning existing dist directory: $distRoot" -ForegroundColor Yellow
    Remove-Item $distRoot -Recurse -Force
}
New-Item -ItemType Directory -Path $distRoot -Force | Out-Null

$appProjectPath = Join-Path $repoRoot "src\PictureOrganizer.App\PictureOrganizer.App.csproj"

# 1. Publish Standalone Self-Contained
Write-Host "Publishing Standalone Self-Contained (win-x64)..." -ForegroundColor Cyan
$standaloneDir = Join-Path $distRoot "PictureOrganizer-v$Version-win-x64-standalone"
dotnet publish $appProjectPath `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishReadyToRun=true `
    -p:PublishSingleFile=false `
    -o $standaloneDir

# 2. Publish Framework-Dependent Portable
Write-Host "Publishing Framework-Dependent Portable (win-x64)..." -ForegroundColor Cyan
$portableDir = Join-Path $distRoot "PictureOrganizer-v$Version-win-x64-portable"
dotnet publish $appProjectPath `
    -c $Configuration `
    -r win-x64 `
    --no-self-contained `
    -p:PublishSingleFile=false `
    -o $portableDir

# 3. Stage Documentation into distributions
$docsToInclude = @(
    "README.md",
    "docs\distribution.md",
    "docs\security-and-privacy.md",
    "docs\local-ai.md"
)

foreach ($target in @($standaloneDir, $portableDir)) {
    $docsDest = Join-Path $target "docs"
    New-Item -ItemType Directory -Path $docsDest -Force | Out-Null
    foreach ($doc in $docsToInclude) {
        $sourceDoc = Join-Path $repoRoot $doc
        if (Test-Path $sourceDoc) {
            Copy-Item -Path $sourceDoc -Destination (Join-Path $docsDest (Split-Path $doc -Leaf)) -Force
        }
    }
}

# 4. Create Zip Archives
Write-Host "Creating zip archives..." -ForegroundColor Cyan
$standaloneZip = Join-Path $distRoot "PictureOrganizer-v$Version-win-x64-standalone.zip"
$portableZip = Join-Path $distRoot "PictureOrganizer-v$Version-win-x64-portable.zip"

Compress-Archive -Path "$standaloneDir\*" -DestinationPath $standaloneZip -CompressionLevel Optimal
Compress-Archive -Path "$portableDir\*" -DestinationPath $portableZip -CompressionLevel Optimal

# 5. Compute SHA-256 Checksums
Write-Host "Computing SHA-256 checksums..." -ForegroundColor Cyan
$checksumFile = Join-Path $distRoot "SHA256SUMS.txt"
$hashes = @()

foreach ($zipFile in @($standaloneZip, $portableZip)) {
    if (Test-Path $zipFile) {
        $hash = (Get-FileHash -Path $zipFile -Algorithm SHA256).Hash.ToLowerInvariant()
        $fileName = Split-Path $zipFile -Leaf
        $hashes += "$hash  $fileName"
    }
}

$hashes | Set-Content -Path $checksumFile -Encoding utf8

Write-Host "Release packaging completed successfully!" -ForegroundColor Green
Write-Host "Output artifacts in: $distRoot" -ForegroundColor Green
Get-ChildItem -Path $distRoot -File | Select-Object Name, Length
