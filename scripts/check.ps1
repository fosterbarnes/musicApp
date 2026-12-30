#requires -Version 7.0
param([switch]$RefreshReadme, [Alias('h')][switch]$Help,
    [Parameter(Position=0,ValueFromRemainingArguments)][string[]]$Target)
if ($Help) { Write-Host 'check.ps1 [targets] [-RefreshReadme]  Compile the app, run tests once and optionally update documentation and website links.'; return }
. "$PSScriptRoot/helpers/scriptHelper.ps1"
trap { closeOut $_; break }
Set-Location -LiteralPath $repoRoot
$selected = @(selectTargets $Target)
foreach ($platform in $selected) {
    runNativeCommand dotnet @('build', $csproj, '-c', 'Debug', "-p:Platform=$platform", "-p:OutDir=$appRoot/obj/check/$platform/", '-nologo', '-v:q') "Check $platform"
}
runNativeCommand dotnet @('test', "$repoRoot/musicApp.Tests/musicApp.Tests.csproj", '-nologo') 'Tests'
if ($RefreshReadme) {
    . "$PSScriptRoot/helpers/docsHelper.ps1"
    updateGeneratedFiles
}
closeOut
