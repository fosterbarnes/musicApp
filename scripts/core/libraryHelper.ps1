# The library profiles that _run.ps1, shot.ps1 and library.ps1 use.
$librariesRoot = "$repoRoot/.libraries"
$realDataDir = "$env:APPDATA/musicApp"

function getLibraryDataDir([Parameter(Mandatory)][string]$Name) {
    if ($Name -eq 'mine') { return $realDataDir }
    $folder = "$librariesRoot/$Name/data"
    if (!(Test-Path -LiteralPath $folder)) {
        throw "Library '$Name' not found ($folder). List them: scripts/library.ps1. Make the sample: scripts/library.ps1 -Sample."
    }
    $folder
}

function deleteDir([Parameter(Mandatory)][string]$Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
}
