#requires -Version 7.0
param([switch]$ChecksOnly, [Alias('h')][switch]$Help, [Parameter(ValueFromRemainingArguments = $true)][string[]]$BuildArgs)
if ($Help) {
    Write-Host @'
prePush.ps1 [-x86|-x64|-arm64]   Tests, generated files, then the app and installers
prePush.ps1 -ChecksOnly          Only the tests and generated files. pushRelease.ps1 builds after the commit.
Generated files: README, task lists, line count, website links and the version files' platform.
'@
    return
}
. "$PSScriptRoot\scriptHelper.ps1"
$architecture = getArchitecture $BuildArgs
if ($architecture -eq 'help') { & $PSCommandPath -Help; return }
runTests
updateGeneratedFiles
if (-not $ChecksOnly) { buildAll $architecture }
Write-Host "$projectName $versionContents passed$($ChecksOnly ? '' : ' and is built'). Nothing was committed or pushed."
closeOut 3
