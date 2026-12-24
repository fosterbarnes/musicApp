#requires -Version 7.0
param([Alias('h')][switch]$Help, [string]$Architecture, [Parameter(ValueFromRemainingArguments = $true)][string[]]$BuildArgs)
$ErrorActionPreference = 'Stop'
if ($Help) { Write-Host 'build.ps1 [-x86|-x64|-arm64]'; return }
. "$PSScriptRoot\scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot
$targetArchitecture = getArchitecture (@($Architecture) + @($BuildArgs))
if ($targetArchitecture -eq 'help') { Write-Host 'build.ps1 [-x86|-x64|-arm64]'; return }
Write-Host "=== building $projectName... ==="
removeMacMetadata
checkVerBuild $targetArchitecture
runNativeCommand dotnet @('restore', $csproj) 'dotnet restore'
foreach ($platform in (getMusicAppBuildPlatforms $targetArchitecture)) {
    setVerBuildPlatform $platform
    runNativeCommand dotnet @('clean', $csproj, '-c', 'Release', "-p:Platform=$platform") "dotnet clean $platform"
    runNativeCommand dotnet @('build', $csproj, '-c', 'Release', "-p:Platform=$platform", '--no-restore') "dotnet build $platform"
}
$updaterArgs = @()
if ($targetArchitecture) { $updaterArgs = @($targetArchitecture) }
& "$PSScriptRoot\buildUpdater.ps1" @updaterArgs
if ($LASTEXITCODE) { throw 'buildUpdater.ps1 failed.' }
closeOut 3
