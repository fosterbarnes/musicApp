#requires -Version 7.0
. "$PSScriptRoot\scriptHelper.ps1"
# Changes the version and codename together, once per release.
# $args instead of param(), because PowerShell doesn't pass flags like -++ through.
$flag, $codename, $extra = @($args | ForEach-Object { "$_".Trim() })
$flag = "$flag"
# At a prompt PowerShell drops a lone --, so look for it in what was typed.
if ($flag -ne '--' -and "$($MyInvocation.Statement)" -match '\s--(\s|$)') { $flag, $codename, $extra = '--', $flag, $codename }
if ($extra) { throw "Unknown argument: $extra" }
if ($flag -in '-h', '--help') {
    Write-Host @'
newVersion.ps1 [size] [codename]    Without a size, a patch bump. Without a codename, a random one
newVersion.ps1 major / + / -+       Major bump
newVersion.ps1 minor / ++ / -++     Minor bump
newVersion.ps1 patch / +++ / -+++   Patch bump
newVersion.ps1 -                    Major bump down
newVersion.ps1 --                   Minor bump down
newVersion.ps1 ---                  Patch bump down
newVersion.ps1 name [codename]      Same version, new codename
'@
    return
}
$names = @{ major = '+'; minor = '++'; patch = '+++' }
if ($names[$flag]) { $flag = $names[$flag] }
if ($flag -notmatch '^(name|-?\+{1,3}|-{1,3}|)$') { throw "Unknown argument: $flag" }
if (Test-Path -LiteralPath $stateFile) { throw 'Finish the pending release before changing the version.' }
if ($versionContents -notmatch '^\d+\.\d+\.\d+$') { throw "Not a version: $versionContents" }

if ($codename) { assertCodename $codename } else { $codename = getCodename }

$parts = [int[]]($versionContents -split '\.')
if ($flag -ne 'name') {
    $down = $flag -match '^-+$'
    $size = $flag ? $flag.Length - [int]($flag.StartsWith('-+')) : 3
    if (-not $down) { $parts[$size - 1]++ } elseif ($parts[$size - 1] -gt 0) { $parts[$size - 1]-- } else { throw "$versionContents can't go down there." }
    for ($i = $size; $i -lt 3; $i++) { $parts[$i] = 0 }
}
writeVerFile -SemVer ($parts -join '.') -Tag $codename -Build $versionBuildContents
Write-Host "Version $versionContents $versionTagContents -> $($parts -join '.') $codename"
closeOut 0
