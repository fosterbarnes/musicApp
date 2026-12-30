#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/helpers/scriptHelper.ps1"
trap { closeOut $_; break }
Set-Location -LiteralPath $repoRoot
if (-not (Test-Path -LiteralPath $readme)) { throw "README not found: $readme" }
$text = [IO.File]::ReadAllText($readme)
foreach ($platform in $targets.Windows) {
    $kind = $platform -eq 'portable' ? 'Portable' : 'Installer'
    $suffix = $kind -eq 'Portable' ? 'portable.zip' : "$platform-installer.exe"
    $pattern = [regex]::Escape("$appURL/releases/download/") + 'v[\d.]+/musicApp-v[\d.]+-[A-Za-z]+-' + [regex]::Escape($suffix)
    if ($text -notmatch $pattern) { throw "Missing README link for $platform." }
    $text = [regex]::Replace($text, $pattern, "$appURL/releases/download/$releaseTag/$(buildAssetName $kind $platform)")
}
writeFileNoBom $readme $text
closeOut
