<#
.SYNOPSIS
    Builds, tests, and packages Orbit as both Portable ZIP and Inno Setup Installer,
    generating SHA256SUMS.txt using the single source version in Directory.Build.props.
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [ValidatePattern('^[a-z0-9]+-[a-z0-9]+$')]
    [string]$Runtime = "win-x64",
    [string]$ArtifactsDirectory = (Join-Path $PSScriptRoot "artifacts"),
    [switch]$SelfContained = $true,
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

[xml]$props = Get-Content (Join-Path $root "Directory.Build.props")
$version = $props.Project.PropertyGroup.VersionPrefix | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "Could not read VersionPrefix from Directory.Build.props" }

Write-Host "=== Releasing Orbit v$version ($Runtime, $Configuration) ===" -ForegroundColor Cyan

if (-not $SkipTests) {
    & (Join-Path $root "build.ps1") -Configuration $Configuration
}

$artifactsDir = [System.IO.Path]::GetFullPath($ArtifactsDirectory)
$workspacePrefix = [System.IO.Path]::GetFullPath($root).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
if (-not $artifactsDir.StartsWith($workspacePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "ArtifactsDirectory must be inside the repository workspace."
}
$publishDir = Join-Path $artifactsDir "publish\$Runtime"
$portableStaging = Join-Path $artifactsDir "portable-staging"

# Validate the absolute target before removing a previous staging directory.
$stagingAbsolute = [System.IO.Path]::GetFullPath($portableStaging)
$artifactsPrefix = $artifactsDir.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
if (-not $stagingAbsolute.StartsWith($artifactsPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Staging directory escapes the artifact directory."
}
for ($ancestor = $stagingAbsolute; $ancestor -and $ancestor -ne $root; $ancestor = Split-Path -Parent $ancestor) {
    if ((Test-Path -LiteralPath $ancestor) -and
        ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
        throw "Artifact paths must not contain links or junctions: $ancestor"
    }
}
if (Test-Path -LiteralPath $stagingAbsolute) { Remove-Item -LiteralPath $stagingAbsolute -Recurse -Force }
New-Item -ItemType Directory -Force -Path $artifactsDir, $publishDir, $portableStaging | Out-Null

$scFlag = if ($SelfContained) { "true" } else { "false" }

Write-Host "Publishing Orbit.UI ($Runtime)..." -ForegroundColor Cyan
& dotnet publish (Join-Path $root "src\Orbit.UI\Orbit.UI.csproj") `
    -c $Configuration `
    -r $Runtime `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $portableStaging
if ($LASTEXITCODE -ne 0) { throw "UI publish failed ($LASTEXITCODE)" }

Write-Host "Publishing Orbit.Service ($Runtime)..." -ForegroundColor Cyan
& dotnet publish (Join-Path $root "src\Orbit.Service\Orbit.Service.csproj") `
    -c $Configuration `
    -r $Runtime `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $portableStaging
if ($LASTEXITCODE -ne 0) { throw "Service publish failed ($LASTEXITCODE)" }

# The portable archive and installed application contain only the two bundled executables.
$runtimeFiles = @("ORBIT.exe", "ORBIT.Service.exe")
$unexpectedFiles = @(Get-ChildItem -LiteralPath $portableStaging -Force | Where-Object { $_.PSIsContainer -or $_.Name -notin $runtimeFiles })
if ($unexpectedFiles.Count -gt 0) {
    throw "Unexpected publish output: $($unexpectedFiles.Name -join ', '). Check bundling before packaging."
}
foreach ($fileName in $runtimeFiles) {
    $source = Join-Path $portableStaging $fileName
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing executable: $source" }
    Copy-Item -LiteralPath $source -Destination (Join-Path $publishDir $fileName) -Force -ErrorAction Stop
}

$zipName = "ORBIT-$version-$Runtime-portable.zip"
$zipPath = Join-Path $artifactsDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path (Join-Path $portableStaging "*") -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "Portable ZIP created: $zipPath" -ForegroundColor Green

$releaseFiles = @($zipPath)

# Build Inno Setup Installer if ISCC is available
if (-not $SkipInstaller) {
    $isccExe = $null
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) {
        $isccExe = $cmd.Source
    }
    if (-not $isccExe) {
        $candidates = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        )
        $isccExe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }

    if ($isccExe) {
        Write-Host "Compiling Inno Setup installer..." -ForegroundColor Cyan
        $iss = Join-Path $root "installer\ORBIT.iss"
        & $isccExe "/DMyAppVersion=$version" "/DPublishDir=$portableStaging" "/DOutputDir=$artifactsDir" $iss
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup build failed ($LASTEXITCODE)" }

        $setupExe = Join-Path $artifactsDir "ORBIT-Setup-$version-$Runtime.exe"
        if (Test-Path $setupExe) {
            $releaseFiles += $setupExe
            # The 2.0 updater requires its historical asset name for the one-time handoff to ORBIT.
            $legacyProduct = 'VpnZapretTray'
            $legacySetup = Join-Path $artifactsDir "$legacyProduct-Setup-$version-$Runtime.exe"
            Copy-Item -LiteralPath $setupExe -Destination $legacySetup -Force
            $releaseFiles += $legacySetup
            Write-Host "Installer created: $setupExe" -ForegroundColor Green
        }
    } else {
        Write-Warning "Inno Setup (ISCC.exe) not found; skipping installer compilation."
    }
}

# Generate SHA256SUMS.txt
$sumsPath = Join-Path $artifactsDir "SHA256SUMS.txt"
$lines = foreach ($f in $releaseFiles) {
    $hash = (Get-FileHash -Path $f -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $f)"
}
$lines | Set-Content -Path $sumsPath -Encoding ascii
Write-Host "Generated checksums: $sumsPath" -ForegroundColor Green
Get-Content $sumsPath
