#requires -Version 7.0
param([Alias('h')][switch]$Help,
    [Parameter(Position=0,ValueFromRemainingArguments)][string[]]$Target)
if ($Help) { Write-Host 'build.ps1 [x64 x86 arm64 portable | Windows | all]  Build the app and both updater programs. Default is native.'; return }
. "$PSScriptRoot/helpers/scriptHelper.ps1"
trap { closeOut $_; break }
Set-Location -LiteralPath $repoRoot
$selected = @(selectTargets $Target)
. "$PSScriptRoot/helpers/buildHelper.ps1"
foreach ($arch in $selected) { buildTarget $arch }
closeOut
