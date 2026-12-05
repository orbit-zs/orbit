<#
.SYNOPSIS
    Builds Orbit solution and executes unit tests.
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$sln = Join-Path $root "ORBIT.sln"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet SDK 10.0 is required (see global.json). Install from https://dotnet.microsoft.com/download/dotnet/10.0"
}

Write-Host "Restoring packages..." -ForegroundColor Cyan
& dotnet restore $sln --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet restore failed ($LASTEXITCODE)" }

Write-Host "Building ORBIT.sln ($Configuration)..." -ForegroundColor Cyan
& dotnet build $sln -c $Configuration --no-restore --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

if (-not $SkipTests) {
    Write-Host "Running unit tests..." -ForegroundColor Cyan
    & dotnet test $sln -c $Configuration --no-build --nologo --verbosity normal
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed ($LASTEXITCODE)" }
}

Write-Host "Build succeeded." -ForegroundColor Green
