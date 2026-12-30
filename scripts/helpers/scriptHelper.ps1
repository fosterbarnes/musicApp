#requires -Version 7.0
$ErrorActionPreference = 'Stop'

$scriptsDir = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent $scriptsDir
. "$scriptsDir/config.ps1"
$projectExeName = "$projectName.exe"
$appRoot = "$repoRoot\musicApp"
$csproj = "$appRoot\musicApp.csproj"
$updaterCsproj = "$appRoot\.updater\musicApp.Updater.csproj"
$updaterSwapCsproj = "$appRoot\.updater.swap\musicApp.Updater.Swap.csproj"
$dotnetFramework = 'net10.0-windows'
$tasks = "$repoRoot\.md\Tasks.md"
$features = "$repoRoot\.md\Features.md"
$siteIndex = "$repoRoot\musicApp.info\index.html"
$yapWords = "$repoRoot\res\exe\YapBot.json"
$version = "$repoRoot/VERSION"
$commitFile = "$repoRoot\commit.md"
$releaseFile = "$repoRoot\release.md"
$stateFile = "$scriptsDir\releaseState.json"
$readme = "$repoRoot\README.md"
$installerFolder = "$repoRoot\installer"
$publishFolder = "$repoRoot\publish"
$iconDir = "$repoRoot\res\icon"
$iconPng = "$iconDir\musicApp Icon.png"
$iconIco = "$iconDir\musicApp Icon.ico"
$wizardSmallPng = "$iconDir\installer-wizard-small.png"
$wizardLargePng = "$iconDir\installer-wizard-large.png"
$appURL = "https://github.com/$appPublisher/$projectName"
$ghRepo = "$appPublisher/$projectName"
$imageSizes = @(16, 32, 48, 64, 128, 256)
$pngInstallerSizes = @(512, 256, 128, 64, 32)
$noBom = New-Object System.Text.UTF8Encoding $false

function readVerFile {
    param([string]$LiteralPath = $version)
    $lines = @(([IO.File]::ReadAllText($LiteralPath) -split '\r?\n' | ForEach-Object { $_.Trim() }))
    while ($lines.Count -lt 3) { $lines += '' }
    $lines
}

function writeFileNoBom {
    param([Parameter(Mandatory)][string]$LiteralPath, [Parameter(Mandatory)][string]$Content)
    [IO.File]::WriteAllText($LiteralPath, $Content, $noBom)
}

# A random codename from the word list on this PC, in the format releases need.
function getCodename {
    if (-not (Test-Path -LiteralPath $yapWords)) { throw 'The codename word list is only on some PCs. Add a codename, like: bump.ps1 patch wittyTeapot' }
    $words = @(Get-Content -LiteralPath $yapWords -Raw | ConvertFrom-Json | Where-Object { $_ -match '^[A-Za-z]{2,10}$' })
    if (-not $words.Count) { throw "No usable words found in $yapWords." }
    $first, $second = 1..2 | ForEach-Object { $words[[Security.Cryptography.RandomNumberGenerator]::GetInt32($words.Count)].ToLowerInvariant() }
    $first + $second.Substring(0, 1).ToUpperInvariant() + $second.Substring(1)
}

function assertCodename {
    param([string]$Codename)
    if ($Codename -cnotmatch '^[a-z]{2,10}[A-Z][a-z]{1,9}$') { throw "Invalid codename '$Codename'. Expected two words like wittyTeapot, 2 to 10 letters each." }
}

function getReleaseTagSegment {
    param([string]$Tag)
    $clean = ($Tag ?? '').Trim()
    if ([string]::IsNullOrWhiteSpace($clean)) { return 'untagged' }
    return $clean
}

$librariesRoot = "$repoRoot\.libraries"
$realDataDir = "$env:APPDATA\musicApp"

function getLibraryDataDir {
    param([Parameter(Mandatory)][string]$Name)
    if ($Name -eq 'mine') { return $realDataDir }
    $dir = "$librariesRoot\$Name\data"
    if (-not (Test-Path -LiteralPath $dir)) {
        throw "Library '$Name' not found ($dir). List them: scripts\library.ps1. Make the sample: scripts\library.ps1 -Sample."
    }
    return $dir
}

function deleteDir {
    param([Parameter(Mandatory)][string]$Path)
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
}

function runNativeCommand {
    param([Parameter(Mandatory)][string]$FilePath, [Parameter(Mandatory)]$ArgumentList, [Parameter(Mandatory)][string]$Name)
    & $FilePath @ArgumentList
    if ($LASTEXITCODE) { throw "$Name failed (exit $LASTEXITCODE)." }
}

function testOwnWindow {
    param([string]$Script)
    if (-not $Script -or -not $IsWindows -or [Console]::IsInputRedirected -or [Console]::IsOutputRedirected) { return $false }
    $launch = [Environment]::GetCommandLineArgs() | Select-Object -Skip 1
    if ($launch -match '^[-/]noni') { return $false }
    if (-not ($launch -match "(?<![\w.-])$([regex]::Escape((Split-Path -Leaf $Script)))(?![\w.-])")) { return $false }
    # A terminal that was already open shares its console with this process.
    $native = Add-Type -PassThru -Namespace BaseScripts -Name Console -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern uint GetConsoleProcessList(uint[] ids, uint count);
'@
    $ids = [uint[]]::new(256)
    $count = $native::GetConsoleProcessList($ids, $ids.Length)
    $count -gt 0 -and (Get-Process -Id $PID).Parent.Id -notin $ids
}

# Closes the window a script was opened in, and does nothing in any other window.
#   closeOut             Last line of a script: a short countdown, then closes.
#   closeOut -Seconds 0  Closes right away.
#   closeOut $_          In the script's trap: shows the error and waits for Enter.
function closeOut {
    param([Management.Automation.ErrorRecord]$Failure, [int]$Seconds = 3)
    $script = $MyInvocation.PSCommandPath
    if (-not (testOwnWindow $script)) { return }
    if ($Failure) {
        $Failure | Out-Host
        Write-Host "`n$(Split-Path -Leaf $script) failed. Press Enter to close." -ForegroundColor Red
        # Forget keys that were pressed while the script was still running.
        while ([Console]::KeyAvailable) { [void][Console]::ReadKey($true) }
        [void][Console]::ReadLine()
    } else {
        for ($left = $Seconds; $left -gt 0; $left--) {
            Write-Host "`rClosing in $left..." -NoNewline
            Start-Sleep -Seconds 1
        }
    }
    # Also closes a window that was opened with -NoExit.
    [Environment]::Exit([int][bool]$Failure)
}

function openUrl {
    param([Parameter(Mandatory)][string]$Url)
    if ([string]::IsNullOrWhiteSpace($Url)) { throw 'openUrl requires a URL.' }
    Start-Process $Url
}

function buildAssetName {
    param([Parameter(Mandatory)][ValidateSet('Installer', 'Portable')][string]$Kind, [Parameter(Mandatory)][string]$Architecture)
    $segment = getReleaseTagSegment -Tag $versionTagContents
    if ($Kind -eq 'Installer') { return "musicApp-v${versionContents}-${segment}-$Architecture-installer.exe" }
    "musicApp-v${versionContents}-${segment}-portable.zip"
}

$buildTargets = @($targets.Windows | Where-Object { $_ -ne 'portable' } | ForEach-Object { @{ Architecture = $_ } })
$versionLines = readVerFile
$versionContents = $versionLines[0].Trim()
$versionTagContents = $versionLines[1].Trim()

if ($versionContents -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION must start with x.y.z.' }
assertCodename $versionTagContents
$releaseTag = "v$versionContents"


function invokeGit { runNativeCommand git $args "git $args" }

# The drafts and the release state may never end up in a commit.
function assertIgnored {
    $files = 'commit.md', 'release.md', 'scripts/releaseState.json', 'scripts/releaseState.json.tmp', 'scripts/remoteHelper.ps1'
    if (invokeGit ls-files @files) { throw 'A draft or release state file is staged or tracked.' }
    foreach ($file in $files) {
        git check-ignore -q $file
        if ($LASTEXITCODE) { throw "Missing ignore rule for $file." }
    }
}

# commit.md is the next commit message: a subject, a blank line and an optional body.
function readCommit {
    if (-not (Test-Path -LiteralPath $commitFile)) { return }
    $lines = [IO.File]::ReadAllLines($commitFile)
    if (-not $lines.Count -or -not $lines[0].Trim()) { throw 'Empty commit.md.' }
    if ($lines.Count -gt 1 -and $lines[1].Trim()) { throw 'commit.md needs a blank line after the first line.' }
    @{ Subject = $lines[0].Trim(); Body = (($lines | Select-Object -Skip 2) -join "`n").Trim() }
}

function assertSubject {
    param([Parameter(Mandatory)][string]$Subject, [switch]$Release)
    $prefix = $Release ? "$([regex]::Escape("$releaseTag $versionTagContents")) " : ''
    $part = '[a-z]+\.? > (?! )[^\[\]>;]+(?<! )'
    if ($Subject.Length -gt 100 -or $Subject -match '[^\x20-\x7E]' -or $Subject -cnotmatch "^$prefix\[$part(?:; $part)?\]$") {
        throw "Invalid subject. Expected $($Release ? "$releaseTag $versionTagContents " : '')[label > summary] with up to two labels, in 100 plain characters or fewer."
    }
}

function saveCommit {
    param([Parameter(Mandatory)][hashtable]$Notes, [switch]$Amend)
    invokeGit add --all
    assertIgnored
    $options = @(if ($Amend) { '--amend' }; '-m', $Notes.Subject; if ($Notes.Body) { '-m', $Notes.Body })
    invokeGit commit @options
}

# The branch that is checked out, as long as origin is this project on GitHub.
function getPushBranch {
    $origin = @(git config --get-all remote.origin.pushurl)
    if (-not $origin) { $origin = @(git config --get-all remote.origin.url) }
    if ($origin.Count -ne 1 -or $origin[0] -notmatch "^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)$([regex]::Escape($ghRepo))(\.git)?/?$") {
        throw "Expected origin to push to $ghRepo on GitHub."
    }
    $branch = invokeGit branch --show-current
    if (-not $branch) { throw 'No branch is checked out.' }
    $branch
}

function getRemoteHead {
    param([Parameter(Mandatory)][string]$Branch)
    $ref = invokeGit ls-remote origin "refs/heads/$Branch"
    if (-not $ref) { throw "origin has no $Branch branch yet. Push it with push.ps1 first." }
    ($ref -split '\s')[0]
}

function assertAncestor {
    param([Parameter(Mandatory)][string]$Hash)
    git merge-base --is-ancestor $Hash HEAD
    if ($LASTEXITCODE) { throw "This branch does not contain $Hash. Fetch, and check whether the history has split." }
}

function assertPushed {
    param([Parameter(Mandatory)][string]$Branch)
    if ((getRemoteHead $Branch) -cne (invokeGit rev-parse HEAD)) { throw "origin/$Branch does not have the latest commit." }
}

function pushBranch {
    param([Parameter(Mandatory)][string]$Branch)
    invokeGit push --set-upstream origin "HEAD:refs/heads/$Branch"
    assertPushed $Branch
}

Set-Location -LiteralPath $repoRoot

function pushedVersionAt($Commit) {
    # The first migration push can still have the old version path upstream.
    $path = if (invokeGit ls-tree --name-only $Commit -- VERSION) { 'VERSION' } else { '.version/version' }
    @(invokeGit show "$($Commit):$path")[0..1]
}

function selectTargets($Selection) {
    if (!$IsWindows) { throw 'musicApp requires Windows.' }
    if (!$Selection) { $Selection = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant() }
    $result = foreach ($item in $Selection) {
        if ($item -in 'all','Windows') { $targets.Windows; continue }
        $arch = ($item -replace '^Windows-', '').ToLowerInvariant()
        if ($arch -notin $targets.Windows) { throw "Unknown target $item. Choose $($targets.Windows -join ', ') or all." }
        $arch
    }
    $result | Select-Object -Unique
}
