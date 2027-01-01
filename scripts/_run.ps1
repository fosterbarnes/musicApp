#requires -Version 7.0
# This one is musicApp's own, for its library profiles and launch flags. Other copies of the app stay open.
param(
    [Alias('h')]
    [switch]$Help,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$AppLaunchArgs
)
$ErrorActionPreference = 'Stop'
function Show-RunHelp {
    Write-Host @"
Launch flags:
  --help,--h                            Show help (this menu)

Library (see library.ps1):
  --library <name>, --l <name>          Run on a library profile; changes are saved into it

Platform:
  --x86
  --x64
  --arm64
  --portable, --p

Launch menu on startup:
  --settings, --s                       Open Settings menu
  --settings_general , --sg
  --settings_playback , --sp
  --settings_library , --sl
  --settings_shortcuts , --ss
  --settings_theme , --st
  --settings_about , --sa

  --info, --i                           Open Song info menu
  --info_details , --id
  --info_artwork , --ia
  --info_lyrics , --il
  --info_options , --io
  --info_sorting , --is
  --info_file , --if

Run Options:
  q                                    Stop the app and exit the script
  r, Up arrow                          Restart the app
"@
}

. "$PSScriptRoot/core/scriptHelper.ps1"
trap { closeOut $_; break }
Set-Location -LiteralPath $repoRoot
if ($Help) { Show-RunHelp; return }
$RunPlatform = getHostArchitecture
$forward = @()
$data = $env:MUSICAPP_DATA_DIR
$runArgs = @(@($AppLaunchArgs) + @($args) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
for ($i = 0; $i -lt $runArgs.Count; $i++) {
    $a = $runArgs[$i]
    $t = $a.Trim()
    if ($t -match '^(?i)(--library|--l|-library|-l)$') {
        if ($i + 1 -ge $runArgs.Count) { throw "$t needs a library name." }
        $i++
        $data = getLibraryDataDir $runArgs[$i]
        continue
    }
    switch -Regex ($t) {
        '^(?i)(--help|--h|-h)$' { Show-RunHelp; return }
        '^(?i)(--x86|--86|-x86|-86)$' { $RunPlatform = 'x86'; continue }
        '^(?i)(--x64|--64|-x64|-64)$' { $RunPlatform = 'x64'; continue }
        '^(?i)(--arm64|--arm|-arm64|-arm)$' { $RunPlatform = 'arm64'; continue }
        '^(?i)(--portable|--p|-portable|-p)$' { $RunPlatform = 'portable'; continue }
        default { $forward += $a }
    }
}

do {
    $restart = $false
    $bin = "$appRoot/bin/run/$RunPlatform"
    runNativeCommand dotnet @('build',$csproj,'-c','Debug',"-p:Platform=$RunPlatform",'-o',$bin,'-v:q','-nologo') 'Debug build'
    $start = [Diagnostics.ProcessStartInfo]::new("$bin/$projectExeName")
    $start.WorkingDirectory = $bin
    if ($data) { $start.Environment['MUSICAPP_DATA_DIR'] = $data }
    foreach ($argument in $forward) { $start.ArgumentList.Add($argument) }
    $proc = [Diagnostics.Process]::Start($start)
    Write-Host "Running $RunPlatform. Press r or Up to rebuild, q to quit."
    while (!$proc.WaitForExit(150)) {
        if ([Console]::IsInputRedirected -or ![Console]::KeyAvailable) { continue }
        $key = [Console]::ReadKey($true).Key
        if ($key -notin 'Q','R','UpArrow') { continue }
        if (!$proc.CloseMainWindow()) { Write-Warning 'Close the player window to finish.'; continue }
        $restart = $key -ne 'Q'
        $proc.WaitForExit()
        break
    }
    if ($proc.ExitCode) { throw "Player exited with code $($proc.ExitCode)." }
} while ($restart)
closeOut -Seconds 0
