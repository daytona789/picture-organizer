# Validation script — runs the full Milestone acceptance checks

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot/..

dotnet --info
dotnet restore PictureOrganizer.sln
dotnet format PictureOrganizer.sln --verify-no-changes
dotnet build PictureOrganizer.sln --configuration Debug
dotnet test PictureOrganizer.sln --configuration Debug
dotnet build PictureOrganizer.sln --configuration Release

Write-Host "All validation steps completed." -ForegroundColor Green
