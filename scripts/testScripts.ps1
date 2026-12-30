#requires -Version 7.0
# Tests pushing and releasing in a throwaway repo with real Git, a fake GitHub and fake builds.
param([Alias('h')][switch]$Help)
if ($Help) { Write-Host 'testScripts.ps1: tests the push and release scripts. Nothing leaves this PC, and the app is not built.'; return }
$ErrorActionPreference = 'Stop'
$source = Split-Path $PSScriptRoot
$root = Join-Path ([IO.Path]::GetTempPath()) "musicApp-scripts-$([guid]::NewGuid())"
$saved = @{}
foreach ($name in 'PATH', 'GIT_ALLOW_PROTOCOL', 'BASE_BUILD_PIPELINE') { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
$mock = @{ item = $null; latest = $null; builds = 0; tests = 0; compiles = 0; writes = 0; nextId = 10; login = 'fosterbarnes' }

function expect {
    param($Condition, [string]$Message)
    if (-not $Condition) { throw "Test failed: $Message" }
}
function rejects {
    param([scriptblock]$Action, [string]$Pattern)
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected an error matching '$Pattern'"
}
function localGit {
    git @args
    if ($LASTEXITCODE) { throw "git $args failed" }
}
function getHead { localGit rev-parse HEAD }
function getPushed { (localGit ls-remote origin refs/heads/main).Split("`t")[0] }
function getVersion { @(Get-Content VERSION)[0] }
function getCodename { @(Get-Content VERSION)[1] }

# Answers like the GitHub CLI and keeps the release in memory.
function gh {
    $global:LASTEXITCODE = 0
    $path = $args[1]
    $entry = $mock.item
    if ($args -contains '--paginate') {
        foreach ($one in $mock.latest, $entry) { if ($one) { $one | ConvertTo-Json -Depth 5 -Compress } }
        return
    }
    if ($path -eq 'user') { return @{ login = $mock.login } | ConvertTo-Json }
    $method = $args[3]
    if ($method -eq 'GET') { return ($path.EndsWith('/latest') ? $mock.latest : $entry) | ConvertTo-Json -Depth 5 }
    $mock.writes++
    if ($path.StartsWith('https://uploads.github.com/')) {
        $name = $path.Split('=')[-1]
        if ($mock.failUpload -and $name -like '*arm64*') { throw 'Upload interrupted' }
        $hash = (Get-FileHash -LiteralPath $args[5]).Hash.ToLowerInvariant()
        $entry.assets += @{ name = $name; id = $mock.nextId++; state = 'uploaded'; digest = "sha256:$hash" }
    } elseif ($method -eq 'DELETE') {
        $entry.assets = @($entry.assets | Where-Object id -NE $path.Split('/')[-1])
        return
    } else {
        $data = ($input -join '') | ConvertFrom-Json -AsHashtable
        if ($method -eq 'POST') {
            expect ($data.draft -and -not $entry) 'a release must start as a draft'
            $mock.item = $entry = @{ id = 5; assets = @(); html_url = 'https://example.test' }
        }
        foreach ($key in $data.Keys) { $entry[$key] = $data[$key] }
        if (-not $entry.draft) {
            expect ($entry.assets.Count -eq 4) 'published before every upload'
            if ($mock.disconnect) { throw 'Disconnected after publication' }
        }
    }
    $entry | ConvertTo-Json -Depth 5
}

# Stands in for the app compile and the unit tests.
function dotnet {
    $global:LASTEXITCODE = 0
    if ($args[0] -eq 'build') { $mock.compiles++; return }
    $mock.tests++
    if ($mock.failTests) { throw 'Tests failed' }
    if ($mock.editDuringTests) { Set-Content change.txt 'edited during the tests' }
}

Push-Location
try {
    if ($env:GIT_DIR -or $env:GIT_WORK_TREE -or $env:GIT_INDEX_FILE) { throw 'Run outside a Git hook.' }
    $env:GIT_ALLOW_PROTOCOL = 'file'
    # Keeps the scripts from opening the browser or closing the window.
    $env:BASE_BUILD_PIPELINE = '1'
    $repo = Join-Path $root 'test checkout'
    foreach ($folder in 'scripts/helpers', '.md', 'musicApp.info') { New-Item -ItemType Directory -Path "$repo/$folder" -Force | Out-Null }
    Set-Location $repo
    foreach ($file in '.gitignore', '.gitattributes', 'README.md', 'VERSION', '.md/Tasks.md', '.md/Features.md',
        '.md/ToDo.md', '.md/scc.txt', 'musicApp.info/index.html') { Copy-Item "$source/$file" $file }
    foreach ($script in 'config','agentPush','bump','push','pushRelease','pack','check','countCode','syncWeb','taskCounter','updateReadme','writeFeatures',
        'helpers/scriptHelper','helpers/releaseHelper','helpers/docsHelper','helpers/buildHelper') {
        Copy-Item "$PSScriptRoot/$script.ps1" "scripts/$script.ps1"
    }
    # Simulate compilation and Inno. Run the real packaging and payload checks.
    Set-Content scripts/build.ps1 @'
. "$PSScriptRoot/helpers/scriptHelper.ps1"
$mock.builds++
if ($mock.failBuild) { throw 'Build failed' }
if ($mock.editDuringBuild) { Set-Content change.txt 'edited during the build' }
foreach ($arch in $targets.Windows) {
    $folder = "$publishFolder/build/windows-$arch"
    New-Item -ItemType Directory $folder -Force | Out-Null
    Set-Content "$folder/Version" "$versionContents`n$versionTagContents`n$arch"
    if ($mock.staleBuild) { Set-Content "$folder/Version" "0.0.1`noldBuild`n$arch" }
    foreach ($file in 'musicApp.exe','musicApp-updater.exe','musicApp-updater-swap.exe') {
        Set-Content "$folder/$file" "$arch $(git rev-parse HEAD)"
    }
}
'@
    Set-Content scripts/helpers/packageHelper.ps1 @'
function getInnoSetup { 'ISCC.exe' }
function makeInstaller($Platform,$Stage,$Name) { Set-Content "$Stage/$Name" "$Platform $(git rev-parse HEAD)" }
'@
    New-Item -ItemType File -Path "$root/ISCC.exe" | Out-Null
    $env:PATH = "$root;$env:PATH"
    localGit init -q -b main
    localGit config core.hooksPath "$root/no-hooks"
    localGit config commit.gpgSign false
    localGit config core.autocrlf false
    localGit config user.name test
    localGit config user.email test@example.test
    localGit init -q --bare "$root/origin.git"
    $url = 'https://github.com/fosterbarnes/musicApp'
    localGit remote add origin $url
    localGit config "url.$root/origin.git.insteadOf" $url
    localGit add --all
    # Tracked, although .gitignore skips new Markdown files.
    localGit add -f README.md .md
    localGit commit -qm initial
    localGit push -q -u origin main
    $old = getVersion
    $oldName = getCodename
    localGit push -q origin "HEAD:refs/tags/v$old"
    $mock.latest = @{ tag_name = "v$old"; draft = $false; prerelease = $false; id = 1 }
    $agent = './scripts/agentPush.ps1'
    $state = 'scripts/releaseState.json'

    Write-Host '--- ordinary pushes'
    $plan = & ./scripts/pushRelease.ps1 -Plan
    expect ($plan.PreviousTag -eq "v$old" -and $plan.Targets.Count -eq 4 -and !$mock.writes) 'release plan'
    expect (!(Test-Path scripts/remoteHelper.ps1)) 'private tooling excluded'
    $first = getHead
    rejects { & $agent } 'Nothing to commit'
    Set-Content change.txt ordinary
    rejects { & $agent } 'Missing commit.md'
    foreach ($bad in 'bad', '[a > x; b > y; c > z]', "[a > caf$([char]0xe9)]", "[a > $('x' * 95)]", "v$old $oldName [a > b]") {
        Set-Content commit.md $bad
        rejects { & $agent } 'Invalid subject'
    }
    Set-Content commit.md "[a > b]`nno blank line"
    rejects { & $agent } 'blank line'
    Set-Content commit.md '[tests > cover uploads]'
    rejects { & $agent -AmendCommit $first } 'needs -Release'
    localGit add -f commit.md
    rejects { & $agent } 'staged or tracked'
    localGit rm -q --cached commit.md
    & $agent -DryRun
    expect ((getHead) -eq $first -and (Test-Path commit.md)) 'a dry run changes nothing'
    & $agent
    expect (-not (Test-Path commit.md) -and -not $mock.builds -and -not $mock.tests -and -not $mock.compiles) 'an ordinary push only pushes'
    expect ((getHead) -ne $first -and (getHead) -eq (getPushed) -and -not (localGit log -1 --format=%b)) 'ordinary push'
    Set-Content change.txt manual
    & ./scripts/push.ps1 'any message works'
    expect ((localGit log -1 --format=%s) -eq 'any message works' -and (getHead) -eq (getPushed)) 'manual push'
    Set-Content change.txt again
    Set-Content commit.md "manual title`n`nBody"
    & ./scripts/push.ps1
    expect ((localGit log -1 --format=%b) -match 'Body' -and -not (Test-Path commit.md)) 'manual push with commit.md'
    rejects { & ./scripts/push.ps1 -Force } 'Force'

    Write-Host '--- versions'
    foreach ($names in @('major', '+', '-+'), @('minor', '++', '-++'), @('patch', '+++', '-+++')) {
        $results = foreach ($name in $names) { & ./scripts/bump.ps1 $name ggGg; "$(getVersion) $(getCodename)"; localGit restore . }
        expect (@($results | Select-Object -Unique).Count -eq 1 -and $results[0] -match '^\d+\.\d+\.\d+ ggGg$' -and $results[0] -ne "$old ggGg") $names[0]
    }
    foreach ($bad in 'one', 'wittyTeapots1', 'elevenlettrTeapot') { rejects { & ./scripts/bump.ps1 patch $bad } 'Invalid codename' }
    rejects { & ./scripts/bump.ps1 patch ggGg extra } 'Unknown argument'
    rejects { & ./scripts/bump.ps1 patch } 'word list'
    New-Item -ItemType Directory res/exe -Force | Out-Null
    Set-Content res/exe/YapBot.json '["Witty","a","extraordinarily","TEAPOT"]'
    & ./scripts/bump.ps1 patch
    expect ((getCodename) -cmatch '^(witty|teapot)(Witty|Teapot)$') 'a random codename uses only words that fit'
    localGit restore .
    & ./scripts/bump.ps1 name ggGg
    expect ((getVersion) -eq $old -and (getCodename) -ceq 'ggGg') 'a new codename keeps the version'
    localGit restore .

    Write-Host '--- release checks'
    & ./scripts/bump.ps1 patch ggGg
    $v = getVersion
    $before = getHead
    Set-Content commit.md "v$v ggGg [fix > keep queue; feat. > add bar]`n`nPrivate explanation"
    rejects { & $agent } 'version changed'
    Set-Content commit.md "v$v otherName [fix > keep queue]"
    Set-Content release.md '- x'
    rejects { & $agent -Release } 'Invalid subject'
    Remove-Item release.md
    Set-Content commit.md "v$v ggGg [fix > keep queue; feat. > add bar]`n`nPrivate explanation"
    rejects { & $agent -Release } 'empty release.md'
    Set-Content release.md ''
    rejects { & $agent -Release } 'empty release.md'
    Set-Content release.md 'Private explanation'
    rejects { & $agent -Release } 'repeats the commit'
    Set-Content release.md '- Kept the queue in order.'
    rejects { & ./scripts/pushRelease.ps1 } 'Commit and push'
    rejects { & $agent -Release -AmendCommit $before } 'can be amended'
    $mock.login = 'someone-else'
    rejects { & $agent -Release } 'Sign in'
    $mock.login = 'fosterbarnes'
    localGit push -q origin "HEAD:refs/tags/v$v"
    rejects { & $agent -Release } 'already exists on another commit'
    localGit push -q origin ":refs/tags/v$v"
    $mock.item = @{ tag_name = "v$v"; draft = $true; id = 99 }
    rejects { & $agent -Release } 'already has a release'
    $mock.item = $null
    $statusBefore = localGit status --porcelain
    & $agent -Release -DryRun
    expect (-not $mock.writes -and -not $mock.builds -and -not $mock.tests -and -not (Test-Path $state) -and
        "$(localGit status --porcelain)" -eq "$statusBefore") 'a release dry run changes nothing'

    Write-Host '--- failed tests and builds'
    $mock.failTests = $true
    rejects { & $agent -Release } 'Tests failed'
    $mock.failTests = $false
    $mock.editDuringTests = $true
    rejects { & $agent -Release } 'changed during the tests.*change.txt'
    $mock.editDuringTests = $false
    expect ((getHead) -eq $before -and (Test-Path commit.md) -and -not (Test-Path $state) -and
        -not (localGit diff --cached --name-only)) 'nothing is committed before the tests pass'
    $mock.failBuild = $true
    rejects { & $agent -Release } 'Build failed'
    $failed = getHead
    expect ((localGit rev-parse HEAD^) -eq $before -and (getPushed) -eq $before -and -not (Test-Path commit.md) -and
        (Test-Path release.md) -and (Test-Path $state)) 'a failed build leaves an unpushed commit'
    foreach ($file in 'README.md', 'musicApp.info/index.html') {
        expect (localGit show "HEAD:$file" | Select-String "download/v$v/musicApp-v$v-ggGg-x64-installer.exe") "the release commit has the $file links"
    }
    expect ((localGit show HEAD:VERSION)[1] -ceq 'ggGg' -and -not (localGit status --porcelain)) 'a failed build leaves the version files as committed'
    $tests = $mock.tests
    rejects { & $agent -Release } 'Build failed'
    expect ($mock.tests -eq $tests -and (getHead) -eq $failed) 'retrying a build does not repeat the tests'
    rejects { & $agent -Release -AmendCommit $failed } 'there has to be a fix'
    Set-Content change.txt corrected
    rejects { & $agent -Release } 'new changes on top'
    rejects { & $agent -Release -AmendCommit $before } 'can be amended'
    Set-Content VERSION "$v`notherName" -NoNewline
    rejects { & $agent -Release -AmendCommit $failed } 'codename has to stay'
    localGit restore VERSION
    $mock.failBuild = $false
    $mock.editDuringBuild = $true
    rejects { & $agent -Release -AmendCommit $failed } 'Files changed during the release.*change.txt'
    $mock.editDuringBuild = $false
    $released = getHead
    expect ((localGit rev-parse HEAD^) -eq $before -and $released -ne $failed -and $mock.tests -eq $tests + 1 -and
        (localGit show HEAD:change.txt) -eq 'corrected' -and (localGit log -1 --format=%b) -match 'Private') 'amended with the same message'
    expect ((getPushed) -eq $before -and -not $mock.writes) 'files edited during a build are never published'
    localGit restore change.txt
    $mock.staleBuild = $true
    rejects { & $agent -Release } 'from another version'
    $mock.staleBuild = $false

    Write-Host '--- interrupted release'
    localGit config "url.$root/missing.git.pushInsteadOf" $url
    rejects { & $agent -Release } 'push'
    localGit config --unset "url.$root/missing.git.pushInsteadOf"
    expect ((getPushed) -eq $before -and (getHead) -eq $released -and -not $mock.writes) 'a failed push keeps the commit and build'
    rejects { & ./scripts/bump.ps1 } 'Finish the pending release'
    rejects { & ./scripts/push.ps1 } 'Finish the pending release'
    rejects { & $agent } 'Resume the pending release'
    Set-Content change.txt late
    rejects { & $agent -Release -AmendCommit $released } 'can be amended'
    localGit restore change.txt
    $builds = $mock.builds
    $mock.failUpload = $true
    rejects { & $agent -Release } 'Upload interrupted'
    expect ($mock.item.draft -and $mock.builds -eq $builds -and (getPushed) -eq $released) 'resuming reuses the build'
    expect ($mock.item.body.Contains("/compare/v$old...v$v") -and -not $mock.item.body.Contains('Private') -and
        $mock.item.body.IndexOf('</table>') -lt $mock.item.body.IndexOf('- Kept the queue') -and
        $mock.item.name -ceq "musicApp v$v ggGg") 'buttons, separate notes and a changelog link'
    $links = [regex]::Matches($mock.item.body, 'releases/download/[^"]+') | ForEach-Object { $_.Value.Split('/')[-1] }
    Set-Content "publish/musicApp-v$v-ggGg-x64-installer.exe" tampered
    rejects { & $agent -Release } 'Upload interrupted'
    expect ($mock.builds -eq $builds + 1 -and (getHead) -eq $released) 'changed downloads are rebuilt'
    $mock.failUpload = $false
    $mock.item.body = 'needs repair'
    $mock.item.assets[0].digest = 'sha256:wrong'
    $mock.disconnect = $true
    rejects { & $agent -Release } 'Disconnected'
    expect (-not $mock.item.draft -and (Test-Path $state)) 'published, but the reply was lost'
    $writes = $mock.writes
    $mock.item.name = 'changed on GitHub'
    rejects { & $agent -Release } 'title or notes'
    $mock.item.name = "musicApp v$v ggGg"
    & $agent -Release
    expect ($mock.writes -eq $writes -and -not (Test-Path $state) -and -not (Test-Path release.md)) 'a public release is only verified'
    # Installed copies look for exactly these names.
    $names = foreach ($end in 'x64-installer.exe', 'x86-installer.exe', 'arm64-installer.exe', 'portable.zip') { "musicApp-v$v-ggGg-$end" }
    expect (-not (Compare-Object $names $mock.item.assets.name) -and -not (Compare-Object $names $links)) 'file names and buttons match'
    foreach ($asset in $mock.item.assets) {
        $file = "publish/$($asset.name)"
        expect ($asset.digest -eq "sha256:$((Get-FileHash $file).Hash)") "the right $($asset.name) was published"
        if ($file -like '*.zip') { Expand-Archive $file "$root/zip"; $file = "$root/zip/musicApp.exe" }
        expect ((Get-Content $file) -match $released) 'built from the released commit'
    }
    expect (-not (localGit status --porcelain) -and (localGit ls-remote origin "refs/tags/v$v") -match $released) 'tag and clean checkout'

    Write-Host '--- uninterrupted release'
    $mock.disconnect = $false
    $mock.latest = $mock.item
    $mock.item = $null
    $builds = $mock.builds
    & ./scripts/bump.ps1 minor nextBuild
    Set-Content commit.md "v$(getVersion) nextBuild [feat. > show previews]"
    Set-Content release.md '- Added previews.'
    & $agent -Release
    expect ($mock.builds -eq $builds + 1 -and -not $mock.item.draft -and -not (Test-Path $state) -and
        -not (Test-Path commit.md) -and -not (Test-Path release.md)) 'one build, and all drafts removed'

    Write-Host '--- manual release'
    $mock.latest = $mock.item = $null
    & ./scripts/bump.ps1 major lastBuild
    & ./scripts/push.ps1 'only the version'
    Set-Content release.md '- First features.'
    rejects { & ./scripts/pushRelease.ps1 } 'not ready for this version'
    & ./scripts/check.ps1 all -RefreshReadme
    & ./scripts/push.ps1 'manual release'
    $builds = $mock.builds
    & ./scripts/pushRelease.ps1
    expect ($mock.item.body.EndsWith("</table>`n`n- First features.") -and $mock.builds -eq $builds + 1 -and
        $mock.item.name -ceq "musicApp v$(getVersion) lastBuild") 'first release without a changelog link'

    Write-Host 'All script tests passed.' -ForegroundColor Green
} finally {
    Pop-Location
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
