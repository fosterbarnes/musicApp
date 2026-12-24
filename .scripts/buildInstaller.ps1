#requires -Version 7.0
param([Alias('h')][switch]$Help, [string]$Architecture, [Parameter(ValueFromRemainingArguments = $true)][string[]]$BuildArgs)
$ErrorActionPreference = 'Stop'
if ($Help) { Write-Host 'buildInstaller.ps1 [-x86|-x64|-arm64]'; return }
. "$PSScriptRoot\scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot
$targetArchitecture = getArchitecture (@($Architecture) + @($BuildArgs))
if ($targetArchitecture -eq 'help') { Write-Host 'buildInstaller.ps1 [-x86|-x64|-arm64]'; return }
Write-Host "--- building $projectName installer... ---"
$iscc = getInnoSetup
ensureInstallerImages
if (-not $targetArchitecture) { deleteDir $installerOutput }
New-Item -ItemType Directory -Path $installerOutput -Force | Out-Null
$isccDefines = @(
    "/DAppVersion=$versionContents"
    "/DAppVersionTag=$versionTagContents"
    "/DAppPublisher=$appPublisher"
    "/DAppURL=$appURL"
)
foreach ($platform in (getMusicAppBuildPlatforms $targetArchitecture)) {
    setVerBuildPlatform $platform
    $iss = "$installerFolder\musicApp.$platform.installer.iss"
    if (-not (Test-Path -LiteralPath $iss)) { throw "Missing installer script: $iss" }
    runNativeCommand $iscc (@($isccDefines) + $iss) "ISCC $platform"
}
closeOut 3
