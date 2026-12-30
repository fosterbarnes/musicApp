#requires -Version 7.0
param(
    [Alias('h')][switch]$Help,
    [switch]$Sample,
    [string]$Save
)
$ErrorActionPreference = 'Stop'
if ($Help) {
    Write-Host @'
library.ps1                 List library profiles (.libraries\<name>) plus 'mine' (%APPDATA%\musicApp)
library.ps1 -Sample         Build .libraries\sample from the albums in sampleAlbums.txt (hardlinks to your real
                            files: no extra disk space)
library.ps1 -Save <name>    Copy your real library data (not the music) into .libraries\<name>

Use a profile:  run.ps1 --library <name>   (stage it: changes are saved into the profile)
                shot.ps1 -Library <name>    (screenshots use a throwaway copy, never change it)
'@
    return
}
. "$PSScriptRoot/helpers/scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot

if ($Sample) {
    $root = "$librariesRoot\sample"
    if (Test-Path -LiteralPath $root) { throw "$root already exists. Delete it to rebuild." }
    $tracks = (Get-Content -LiteralPath "$realDataDir\library.json" -Raw | ConvertFrom-Json).tracks
    $folders = (Get-Content -LiteralPath "$realDataDir\libraryFolders.json" -Raw | ConvertFrom-Json).musicFolders
    $music = "$root\music"
    $count = 0
    foreach ($line in Get-Content -LiteralPath "$PSScriptRoot\sampleAlbums.txt") {
        if ($line -match '^\s*(#|$)') { continue }
        $artist, $album = $line.Split('|').Trim()
        $matched = @($tracks | Where-Object {
                $_.album -eq $album -and ("$($_.artist)`0$($_.albumArtist)" -like "*$artist*")
            })
        if ($matched.Count -eq 0) { throw "No tracks for '$line' in your library." }
        foreach ($t in $matched) {
            $folder = $folders | Where-Object { $t.filePath.StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
            if (-not $folder) { throw "$($t.filePath) is not under a library folder." }
            $link = "$music\$($t.filePath.Substring($folder.Length + 1))"
            New-Item -ItemType Directory -Path (Split-Path -LiteralPath $link) -Force | Out-Null
            # Same file, so Date Added (creation time) and tags match the real library.
            New-Item -ItemType HardLink -Path $link -Target $t.filePath | Out-Null
        }
        $count += $matched.Count
        Write-Host ('{0,3}  {1} - {2}' -f $matched.Count, $artist, $album)
    }

    $data = "$root\data"
    New-Item -ItemType Directory -Path $data | Out-Null
    writeFileNoBom "$data\libraryFolders.json" (@{ musicFolders = @($music) } | ConvertTo-Json)
    # Auto-add off: the real drop folder must never import into a profile.
    writeFileNoBom "$data\preferences.json" (@{ general = @{ checkForUpdates = $false }; library = @{ autoAddEnabled = $false } } | ConvertTo-Json)
    writeFileNoBom "$data\settings.json" (@{ lastActiveView = 'Albums' } | ConvertTo-Json)
    Write-Host "sample: $count tracks -> $root"
    return
}

if ($Save) {
    $target = "$librariesRoot\$Save"
    if ($Save -eq 'mine' -or (Test-Path -LiteralPath $target)) { throw "Library '$Save' already exists ($target). Pick another name." }
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -LiteralPath $realDataDir -Destination "$target\data" -Recurse
    Write-Host "saved $realDataDir -> $target\data"
    return
}

Write-Host "mine     $realDataDir"
if (Test-Path -LiteralPath $librariesRoot) {
    foreach ($dir in Get-ChildItem -LiteralPath $librariesRoot -Directory) {
        if (Test-Path -LiteralPath "$($dir.FullName)\data") { Write-Host ('{0,-8} {1}\data' -f $dir.Name, $dir.FullName) }
    }
}
