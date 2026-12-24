#requires -Version 7.0
param(
    [Alias('h')][switch]$Help,
    [Parameter(Position = 0)][string[]]$View = @('albums'),
    [string]$Size = 'default',
    [string]$Library = 'sample',
    [ValidateSet('none', 'playing', 'paused')][string]$State = 'none',
    [string]$Song,
    [string]$At,
    [ValidateSet('window', 'render')][string]$Capture = 'window',
    [double]$Scale,
    [double]$Wait,
    [string]$OutDir,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
if ($Help) {
    Write-Host @'
shot.ps1 [-View] <view>[,<view>...] [options]     Builds the current code, then one PNG per view.

Views:    songs, albums, recentlyAdded, genres, playlists, recentlyPlayed, queue, miniplayer,
          visualizer, fractal, julia,
          artists[/list|albums]   (picks the playing or first song's artist; -Song also opens its album)
          settings[/general|playback|library|shortcuts|theme|about],
          info[/details|artwork|lyrics|options|sorting|file]   (the -Song, else the playing or first song)
-Size     default (as a normal launch leaves it) | max | WxH in window units, e.g. 1280x800
          (a window capture comes out at monitor scale: 1280x800 at 150% is 1920x1200 px)
-Library  sample (default) | mine | a name from library.ps1. Each shot runs on a fresh copy.
-State    none | playing | paused   (playback is muted; the title bar shows the saved volume)
-Song     search text (title, then artist/album); default the library's first song
-At       position, 1:23 or 83 (default 1:00)
-Capture  window: the real composited pixels (default) | render: WPF redraws it, no native title bar
          or visualizer, -Scale n for any resolution
-Wait     seconds before checking that the view stopped changing (visualizers: default 6, no check)
-OutDir   default .screenshots; files are named <view>_<size>_<state>.png
-NoBuild  reuse the last build

Shots open behind your other windows without focus, so your work is not interrupted.
'@
    return
}
. "$PSScriptRoot\scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot

# pwsh -File passes "a,b" as one string.
$View = @($View | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$sourceData = getLibraryDataDir $Library
if (-not $OutDir) { $OutDir = "$repoRoot\.screenshots" }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$shotBin = "$appRoot\bin\shot"
$exe = "$shotBin\$projectExeName"
$workDir = "$env:TEMP\musicApp.shot"

if (-not $NoBuild) {
    # Own output folder, so a running .run.ps1 build does not lock the exe.
    setVerBuildPlatform portable
    runNativeCommand dotnet @('build', $csproj, '-c', 'Release', '-p:Platform=portable', "-p:OutDir=$shotBin\", '-v', 'q', '-nologo') 'dotnet build'
}
if (-not (Test-Path -LiteralPath $exe)) { throw "No shot build at $exe. Run without -NoBuild." }

$atSeconds = $null
if ($At) {
    $parts = $At.Split(':')
    $atSeconds = if ($parts.Count -eq 2) { [int]$parts[0] * 60 + [double]$parts[1] } else { [double]$At }
}

foreach ($v in $View) {
    $name = ($v -replace '[/>:]', '-') + "_$Size" + "_$State" + $(if ($Capture -eq 'render' -and $Scale) { "@$($Scale)x" } else { '' })
    $out = "$OutDir\$name.png"
    $log = "$workDir\log.txt"

    deleteDir $workDir
    if (Test-Path -LiteralPath $workDir) { throw "Could not clear $workDir." }
    New-Item -ItemType Directory -Path $workDir | Out-Null
    Copy-Item -LiteralPath $sourceData -Destination "$workDir\data" -Recurse
    if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Force }

    $psi = [Diagnostics.ProcessStartInfo]::new($exe)
    $psi.Environment['MUSICAPP_DATA_DIR'] = "$workDir\data"
    $appArgs = @('--shot', $v, '--shot-out', $out, '--shot-log', $log, '--shot-size', $Size,
        '--shot-capture', $Capture, '--shot-state', $State)
    if ($Song) { $appArgs += '--shot-song', $Song }
    if ($null -ne $atSeconds) { $appArgs += '--shot-at', $atSeconds.ToString([cultureinfo]::InvariantCulture) }
    if ($Scale) { $appArgs += '--shot-scale', $Scale.ToString([cultureinfo]::InvariantCulture) }
    if ($Wait) { $appArgs += '--shot-wait', $Wait.ToString([cultureinfo]::InvariantCulture) }
    foreach ($a in $appArgs) { $psi.ArgumentList.Add($a) }

    $proc = [Diagnostics.Process]::Start($psi)
    if (-not $proc.WaitForExit(120000)) {
        $proc.Kill()
        throw "$v timed out after 120 s (killed). Log:`n$(Get-Content -LiteralPath $log -Raw -ErrorAction SilentlyContinue)"
    }
    $report = (Get-Content -LiteralPath $log -ErrorAction SilentlyContinue) -join "`n"
    switch ($proc.ExitCode) {
        0 { Write-Host "$v -> $out" }
        2 { Write-Warning "$v -> $out (saved, but the view was still changing after 20 s)" }
        default { throw "$v failed (exit $($proc.ExitCode)):`n$report" }
    }
}
