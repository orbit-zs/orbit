[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ($env:CI -ne 'true') { throw 'This destructive service smoke test must run on an isolated CI Windows runner.' }
$orbitRepo = Split-Path -Parent $PSScriptRoot
$orbitWork = Join-Path $orbitRepo 'artifacts/update-smoke'
$orbitApp = Join-Path $orbitWork 'portable'
$orbitPublished = Join-Path $orbitRepo 'artifacts/portable-staging'
[xml]$orbitProps = Get-Content (Join-Path $orbitRepo 'Directory.Build.props')
$orbitVersion = $orbitProps.Project.PropertyGroup.VersionPrefix | Select-Object -First 1
$orbitInstaller = Join-Path $orbitRepo "artifacts/ORBIT-Setup-$orbitVersion-win-x64.exe"
New-Item -ItemType Directory -Path $orbitApp -Force | Out-Null
# Pin the previous release independently of the binaries bundled in this checkout.
$legacy = 'VpnZapretTray'
$legacyPackage = Join-Path $orbitWork 'legacy-2.0.0.zip'
Invoke-WebRequest -Uri "https://github.com/orbit-zs/orbit/releases/download/v2.0.0/$legacy-2.0.0-win-x64-portable.zip" -OutFile $legacyPackage
if ((Get-FileHash -LiteralPath $legacyPackage).Hash -ne '1546f65e40706430c153f68501e2d2c5939cf3755bf32f14e22bc523fce3ae5a') { throw 'Legacy fixture hash mismatch' }
$orbitLegacyApp = Join-Path $orbitWork 'legacy-portable'
Expand-Archive -LiteralPath $legacyPackage -DestinationPath $orbitLegacyApp -Force
$orbitBaseline = Join-Path $orbitWork 'previous-release'
New-Item -ItemType Directory -Force -Path $orbitBaseline | Out-Null
Copy-Item -LiteralPath (Join-Path $orbitLegacyApp "$legacy.exe") -Destination (Join-Path $orbitBaseline 'ORBIT.exe')
Copy-Item -LiteralPath (Join-Path $orbitLegacyApp "$legacy.Service.exe") -Destination (Join-Path $orbitBaseline 'ORBIT.Service.exe')
$orbitCanary = Join-Path $orbitApp 'README.md'
$orbitCustom = Join-Path $orbitApp 'custom-strategy.bat'
Set-Content -LiteralPath $orbitCanary -Value 'keep repository files'
Set-Content -LiteralPath $orbitCustom -Value 'keep custom strategy'
$orbitCanaryHash = (Get-FileHash -LiteralPath $orbitCanary).Hash
$orbitCustomHash = (Get-FileHash -LiteralPath $orbitCustom).Hash
$orbitFiles = @('ORBIT.exe', 'ORBIT.Service.exe')
foreach ($orbitName in $orbitFiles) { Copy-Item -LiteralPath (Join-Path $orbitBaseline $orbitName) -Destination (Join-Path $orbitApp $orbitName) }
function Invoke-OrbitUpdate([string]$File, [string]$Log) {
    $orbitPlanPath = Join-Path (Split-Path -Parent $File) 'smoke-plan.json'
    @{
        InstallerPath = $File; ExpectedSha256 = (Get-FileHash -LiteralPath $File).Hash
        InstallDirectory = $orbitApp; DataDirectory = (Join-Path $orbitWork 'profile')
        OriginalProcessId = $PID; Portable = $true
    } | ConvertTo-Json | Set-Content -LiteralPath $orbitPlanPath
    $orbitProcess = Start-Process -FilePath (Join-Path $orbitPublished 'ORBIT.Service.exe') -ArgumentList @('--coordinate-update', ('"' + $orbitPlanPath + '"')) -WindowStyle Hidden -PassThru
    if (-not $orbitProcess.WaitForExit(90000)) { throw 'Update smoke timed out' }
    $orbitSetupLog = Join-Path (Split-Path -Parent $File) 'setup.log'
    if (Test-Path -LiteralPath $orbitSetupLog) { Copy-Item -LiteralPath $orbitSetupLog -Destination $Log -Force }
    return $orbitProcess.ExitCode
}
try {
    $orbitCode = Invoke-OrbitUpdate $orbitInstaller (Join-Path $orbitWork 'success.log')
    if ($orbitCode -ne 0) { throw "Installer failed: $orbitCode" }
    if ((Get-FileHash -LiteralPath $orbitCanary).Hash -ne $orbitCanaryHash -or (Get-FileHash -LiteralPath $orbitCustom).Hash -ne $orbitCustomHash) { throw 'Update changed user files' }
    if (Test-Path -LiteralPath (Join-Path $orbitApp 'unins000.exe')) { throw 'Portable update created an uninstaller' }
    foreach ($orbitName in $orbitFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $orbitApp $orbitName)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitPublished $orbitName)).Hash) { throw "Wrong updated file: $orbitName" }
    }
    # Restore a real previous release as the baseline for the failure/rollback case.
    foreach ($orbitName in $orbitFiles) { Copy-Item -LiteralPath (Join-Path $orbitBaseline $orbitName) -Destination (Join-Path $orbitApp $orbitName) -Force }
    $orbitOldHelper = Start-Process -FilePath (Join-Path $orbitBaseline 'ORBIT.Service.exe') -ArgumentList '--install' -WindowStyle Hidden -Wait -PassThru
    if ($orbitOldHelper.ExitCode -ne 0) { throw 'Could not prepare previous helper' }
    $orbitCompiler = (Get-Command iscc -ErrorAction SilentlyContinue).Source
    if (-not $orbitCompiler) { $orbitCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe' }
    $orbitBadOutput = Join-Path $orbitWork 'failure-package'
    New-Item -ItemType Directory -Path $orbitBadOutput -Force | Out-Null
    & $orbitCompiler "/DMyAppVersion=$orbitVersion" "/DPublishDir=$orbitPublished" "/DOutputDir=$orbitBadOutput" '/DUpdateSmokeFailCheck=1' (Join-Path $orbitRepo 'installer/ORBIT.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Failure smoke installer compilation failed' }
    $orbitBadInstaller = Join-Path $orbitBadOutput "ORBIT-Setup-$orbitVersion-win-x64.exe"
    $orbitCode = Invoke-OrbitUpdate $orbitBadInstaller (Join-Path $orbitWork 'rollback.log')
    if ($orbitCode -eq 0) { throw 'Failure injection unexpectedly succeeded' }
    foreach ($orbitName in $orbitFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $orbitApp $orbitName)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitBaseline $orbitName)).Hash) { throw "Rollback failed: $orbitName" }
    }
    $orbitProtectedHelper = ((Get-ItemProperty 'HKLM:/SYSTEM/CurrentControlSet/Services/VpnZapretTraySvc').ImagePath).Trim('"')
    if ((Get-FileHash -LiteralPath $orbitProtectedHelper).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitBaseline 'ORBIT.Service.exe')).Hash) { throw 'Helper rollback failed' }
    if ((Get-Service VpnZapretTraySvc).Status -ne 'Running') { throw 'Restored helper is not running' }
    if ((Get-FileHash -LiteralPath $orbitCanary).Hash -ne $orbitCanaryHash -or (Get-FileHash -LiteralPath $orbitCustom).Hash -ne $orbitCustomHash) { throw 'Rollback changed user files' }
    # Exercise privileged rollback separately: the user worker cannot repair Program Files.
    $orbitApp = Join-Path $env:ProgramFiles ('ORBIT.UpdateSmoke-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $orbitApp | Out-Null
    foreach ($orbitName in $orbitFiles) { Copy-Item -LiteralPath (Join-Path $orbitBaseline $orbitName) -Destination (Join-Path $orbitApp $orbitName) }
    & icacls $orbitApp /setowner '*S-1-5-32-544' /T /Q
    if ($LASTEXITCODE -ne 0) { throw 'Cannot protect the installed smoke target' }
    $orbitTrust = Start-Process -FilePath (Join-Path $orbitPublished 'ORBIT.Service.exe') -ArgumentList @('--backup-app', ('"' + $orbitApp + '"')) -WindowStyle Hidden -Wait -PassThru
    if ($orbitTrust.ExitCode -ne 0) { throw 'Installed target is not trusted' }
    foreach ($orbitSmoke in @(@{ File = $orbitInstaller; Log = 'installed-success.log'; Fail = $false }, @{ File = $orbitBadInstaller; Log = 'installed-rollback.log'; Fail = $true })) {
        if ($orbitSmoke.Fail) {
            foreach ($orbitName in $orbitFiles) { Copy-Item -LiteralPath (Join-Path $orbitBaseline $orbitName) -Destination (Join-Path $orbitApp $orbitName) -Force }
            $orbitOldHelper = Start-Process -FilePath (Join-Path $orbitBaseline 'ORBIT.Service.exe') -ArgumentList '--install' -WindowStyle Hidden -Wait -PassThru
            if ($orbitOldHelper.ExitCode -ne 0) { throw 'Could not reset previous helper' }
        }
        $orbitLog = Join-Path $orbitWork $orbitSmoke.Log
        $orbitProcess = Start-Process -FilePath $orbitSmoke.File -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/ORBITUPDATE=1', '/PORTABLEUPDATE=0', '/NOICONS', '/TASKS=', ('/DIR="' + $orbitApp + '"'), ('/LOG="' + $orbitLog + '"')) -WindowStyle Hidden -PassThru
        if (-not $orbitProcess.WaitForExit(90000)) { throw 'Installed update timed out' }
        if (($orbitProcess.ExitCode -eq 0) -eq $orbitSmoke.Fail) { throw "Unexpected installed update exit: $($orbitProcess.ExitCode)" }
        $orbitExpected = if ($orbitSmoke.Fail) { $orbitBaseline } else { $orbitPublished }
        foreach ($orbitName in $orbitFiles) {
            if ((Get-FileHash -LiteralPath (Join-Path $orbitApp $orbitName)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitExpected $orbitName)).Hash) { throw "Installed update/rollback failed: $orbitName" }
        }
        $orbitProtectedHelper = ((Get-ItemProperty 'HKLM:/SYSTEM/CurrentControlSet/Services/VpnZapretTraySvc').ImagePath).Trim('"')
        if ((Get-FileHash -LiteralPath $orbitProtectedHelper).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitExpected 'ORBIT.Service.exe')).Hash) { throw 'Installed helper mismatch' }
        if ((Get-Service VpnZapretTraySvc).Status -ne 'Running') { throw 'Installed helper is not running' }
    }
    # Exercise the actual 2.0.0 updater, not a reconstruction of its old naming rules.
    $orbitLegacyData = Join-Path $orbitWork 'legacy-profile'
    New-Item -ItemType Directory -Force -Path $orbitLegacyData | Out-Null
    $orbitLegacySettings = Join-Path $orbitLegacyData 'settings.json'
    '{"schemaVersion":2,"firstRunCompleted":true,"setupRevision":1,"checkAppUpdatesAutomatically":false,"enableVpnMode":false,"enableZapretMode":false,"enableHybridMode":false,"strategy":"custom.bat","futureSetting":42}' | Set-Content -LiteralPath $orbitLegacySettings
    $orbitLegacyHash = (Get-FileHash -LiteralPath $orbitLegacySettings).Hash
    $orbitLegacyPlan = Join-Path $orbitWork 'legacy-plan.json'
    @{
        InstallerPath = $orbitInstaller; ExpectedSha256 = (Get-FileHash -LiteralPath $orbitInstaller).Hash
        InstallDirectory = $orbitLegacyApp; DataDirectory = $orbitLegacyData
        OriginalProcessId = $PID; Portable = $true
    } | ConvertTo-Json | Set-Content -LiteralPath $orbitLegacyPlan
    $orbitLegacyWorker = Join-Path $orbitWork 'LegacyUpdateWorker.exe'
    Copy-Item -LiteralPath (Join-Path $orbitLegacyApp "$legacy.Service.exe") -Destination $orbitLegacyWorker
    $orbitLegacyOriginalUI = (Get-FileHash -LiteralPath (Join-Path $orbitLegacyApp "$legacy.exe")).Hash
    $orbitLegacyFailurePlan = Join-Path $orbitWork 'legacy-failure-plan.json'
    @{
        InstallerPath = $orbitBadInstaller; ExpectedSha256 = (Get-FileHash -LiteralPath $orbitBadInstaller).Hash
        InstallDirectory = $orbitLegacyApp; DataDirectory = $orbitLegacyData
        OriginalProcessId = $PID; Portable = $true
    } | ConvertTo-Json | Set-Content -LiteralPath $orbitLegacyFailurePlan
    $orbitProcess = Start-Process -FilePath $orbitLegacyWorker -ArgumentList @('--coordinate-update', ('"' + $orbitLegacyFailurePlan + '"')) -WindowStyle Hidden -PassThru
    if (-not $orbitProcess.WaitForExit(120000) -or $orbitProcess.ExitCode -eq 0) { throw 'Real 2.0.0 rollback did not report the injected failure' }
    foreach ($orbitName in $orbitFiles) {
        if (Test-Path -LiteralPath (Join-Path $orbitLegacyApp $orbitName)) { throw "Legacy rollback left a newly introduced $orbitName" }
    }
    if ((Get-FileHash -LiteralPath (Join-Path $orbitLegacyApp "$legacy.exe")).Hash -ne $orbitLegacyOriginalUI) { throw 'Legacy rollback did not restore the previous UI' }
    if ((Get-FileHash -LiteralPath $orbitLegacySettings).Hash -ne $orbitLegacyHash) { throw 'Legacy rollback changed settings' }
    $orbitProcess = Start-Process -FilePath $orbitLegacyWorker -ArgumentList @('--coordinate-update', ('"' + $orbitLegacyPlan + '"')) -WindowStyle Hidden -PassThru
    if (-not $orbitProcess.WaitForExit(120000) -or $orbitProcess.ExitCode -ne 0) { throw 'Real 2.0.0 update coordinator could not upgrade to ORBIT' }
    foreach ($orbitName in $orbitFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $orbitLegacyApp $orbitName)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitPublished $orbitName)).Hash) { throw "Legacy upgrade missing $orbitName" }
    }
    if ((Get-FileHash -LiteralPath $orbitLegacySettings).Hash -ne $orbitLegacyHash) { throw 'Legacy upgrade changed settings' }
    if ((Get-FileHash -LiteralPath (Join-Path $orbitLegacyApp "$legacy.exe")).Hash -ne (Get-FileHash -LiteralPath (Join-Path $orbitPublished 'ORBIT.exe')).Hash) { throw 'Legacy relaunch handoff was not installed' }
    Write-Output 'Installer smoke passed: portable/installed update and rollback, plus upgrade using the real 2.0.0 update worker with exact settings preservation.'

}
finally {
    $orbitCleanup = Start-Process -FilePath (Join-Path $orbitPublished 'ORBIT.Service.exe') -ArgumentList '--uninstall' -WindowStyle Hidden -Wait -PassThru
}