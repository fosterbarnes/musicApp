#requires -Version 7.0
param([switch]$Plan, [Alias('n')][switch]$DryRun, [switch]$Agent, [string]$AmendCommit, [Alias('h')][switch]$Help)
if ($Help) {
    Write-Host @'
pushRelease.ps1 -Plan   Inspect the previous release and targets before a bump.
pushRelease.ps1 [-DryRun]: builds the pushed commit and publishes it as a GitHub release.
Run bump.ps1, check.ps1 all -RefreshReadme and push.ps1 first, and write the public notes in release.md.
The files go up as a draft, are verified, then published. Repeat it to resume. -DryRun only checks.
The download buttons and changelog link are added to the notes.
agentPush.ps1 -Release runs the tests and commits too.
'@
    return
}
. "$PSScriptRoot/helpers/scriptHelper.ps1"
trap { closeOut $_; break }
. "$PSScriptRoot/helpers/releaseHelper.ps1"
. "$PSScriptRoot/helpers/docsHelper.ps1"
. "$PSScriptRoot/helpers/packageHelper.ps1"
assertIgnored
if ($projectType -ne 'Published') { throw 'Only Published projects can publish.' }
if ($Plan) {
    assertBuildTools
    if ((github user).login -cne $appPublisher) { throw 'Check the signed-in GitHub account.' }
    $all = @(getReleases)
    return [pscustomobject]@{ Repository=$ghRepo; FirstPublicRelease=!@($all | Where-Object { !$_.draft }).Count
        PreviousTag=(getPreviousTag $all); Targets=$targets.Windows; Version=$versionContents }
}
if ($versionContents -notmatch '^\d+\.\d+\.\d+$') { throw "Only x.y.z versions can be released, not $versionContents." }
assertCodename $versionTagContents

$branch = getPushBranch
$head = invokeGit rev-parse HEAD
$remote = getRemoteHead $branch
assertAncestor $remote
$dirty = [bool](invokeGit --no-optional-locks status --porcelain)
if (-not $Agent -and ($dirty -or $remote -cne $head -or $AmendCommit)) { throw 'Commit and push your changes before releasing.' }

# Only the state file ties a tag or draft to this release. Git and GitHub show how far it got.
$resuming = Test-Path -LiteralPath $stateFile
$amend = [bool]$AmendCommit
if ($resuming) {
    $state = [IO.File]::ReadAllText($stateFile) | ConvertFrom-Json -AsHashtable
    if ($state.version -cne $versionContents -or $state.branch -cne $branch -or $state.commit -cne $head) {
        throw 'releaseState.json does not match this checkout. Look at the pending release.'
    }
    if ($state.codename -cne $versionTagContents) { throw "The codename has to stay $($state.codename)." }
    if ($dirty -and -not $amend) { throw 'There are new changes on top of the pending release. Look at them before continuing.' }
}

if ((github user).login -cne $appPublisher) { throw "Sign in to GitHub CLI as $appPublisher." }
$all = getReleases
$item = @($all | Where-Object tag_name -CEQ $releaseTag)
if ($item.Count -gt 1) { throw "GitHub has several releases for $releaseTag." }
$item = $item[0]
if ($item) {
    if (-not $resuming) { throw "GitHub already has a release or draft for $releaseTag." }
    assertOwned $item
} elseif ($resuming -and $state.draftId) { throw 'The recorded draft is missing from GitHub.' }
$previous = $resuming ? $state.previousTag : (getPreviousTag $all)
if ($previous) {
    $previousCommit = getRemoteTag $previous
    if (-not $previousCommit -or $previous -ceq $releaseTag) { throw "Cannot compare with the previous release '$previous'." }
    assertAncestor $previousCommit
}

$tagged = getRemoteTag $releaseTag
# Only a release commit made here, that never got a build or left this PC, may be replaced.
if ($amend -and (-not $dirty -or -not $resuming -or -not $state.canAmend -or $state.commit -cne $AmendCommit -or
        $state.artifacts.Count -or $remote -ceq $head -or $tagged -or $item)) {
    throw 'Only an unpushed release commit whose build failed can be amended, and there has to be a fix.'
}
$linked = testGeneratedFiles
if (-not $Agent -and -not $linked) { throw 'The README and website are not ready for this version. Run check.ps1 all -RefreshReadme and push that.' }
$needsCommit = $amend -or ($Agent -and -not $resuming -and ($dirty -or -not $linked))
if ($tagged -and ($tagged -cne $head -or $needsCommit)) { throw "The tag $releaseTag already exists on another commit." }
if ($item -and -not $tagged) { throw "The tag $releaseTag is missing from GitHub." }

$notes = $needsCommit ? (readCommit) : $null
if ($needsCommit -and -not $amend -and -not $notes) { throw 'Missing commit.md.' }
$notes ??= @{ Subject = invokeGit log -1 --format=%s; Body = (invokeGit log -1 --format=%b) -join "`n" }
if ($Agent) {
    assertSubject $notes.Subject -Release
    $pushedVersion = @(pushedVersionAt $remote)[0].Trim()
    if (($needsCommit -or $remote -cne $head) -and [version]$versionContents -le [version]$pushedVersion) {
        throw "A release needs a version newer than $pushedVersion. Run bump.ps1."
    }
}
# Installed copies read the codename from this title to work out the file names. Keep the format.
$title = "$projectName $releaseTag $versionTagContents"
$body = getReleaseBody $notes.Body $previous
Write-Host "`nCommit: $($notes.Subject)`n$($notes.Body)`n`nRelease: $title`n$body`n`nFiles:`n$($assets -join "`n")`n"

$published = $item -and -not $item.draft
$ready = $published -or ($resuming -and (testDownloads))
$needsChecks = $Agent -and (-not $resuming -or $amend)
if (-not $ready) { assertBuildTools }
if ($DryRun) {
    if ($needsChecks) { Write-Host 'Would run the tests' }
    if ($needsCommit) { Write-Host "Would update the README, task lists, website, then $($amend ? 'amend the release commit' : 'commit everything')" }
    if (-not $published) { Write-Host ($ready ? 'Would reuse the finished build' : 'Would build the installers and portable ZIP') }
    if ($needsCommit -or $remote -cne $head) { Write-Host "Would push to origin/$branch" }
    Write-Host ($published ? 'Would verify the published release' : "Would tag $releaseTag, then upload, verify and publish a draft")
    return
}

if (-not $published) {
    if ($needsChecks) {
        $before = getSourceTree
        & "$scriptsDir/check.ps1" all -RefreshReadme:$needsCommit
        $checked = getSourceTree
        $edited = @(invokeGit diff-tree -r --name-only $before $checked) | Where-Object { $_ -cnotin $generatedFiles }
        if ($edited) { throw "Files changed during the tests. Run this again. $($edited -join ', ')" }
        if ((invokeGit rev-parse HEAD) -cne $head -or (getPushBranch) -cne $branch -or (getRemoteHead $branch) -cne $remote) {
            throw 'The branch changed during the tests. Run this again.'
        }
    }
    if ($needsCommit) {
        saveCommit $notes -Amend:$amend
        if ((invokeGit rev-parse 'HEAD^{tree}') -cne $checked) { throw 'The commit is not what was tested. Look at it before continuing.' }
    }
    if (-not $resuming -or $amend) {
        $state = @{ version = $versionContents; codename = $versionTagContents; branch = $branch; previousTag = $previous
            commit = invokeGit rev-parse HEAD; canAmend = $needsCommit; artifacts = @{}; draftId = $null }
        saveState
    }
    if ($needsCommit -and (Test-Path -LiteralPath $commitFile)) { Remove-Item -LiteralPath $commitFile }
    if (-not $ready) { buildRelease }
    if ($remote -cne $state.commit) { pushBranch $branch }
    if (-not $tagged) { invokeGit push origin "$($state.commit):refs/tags/$releaseTag" }
    if ((getRemoteTag $releaseTag) -cne $state.commit) { throw "Could not verify the tag $releaseTag." }
    publishDraft
}
assertPublished
Remove-Item -LiteralPath $releaseFile, $stateFile
if (-not $Agent -and -not $env:BASE_BUILD_PIPELINE) { openUrl "$appURL/releases/tag/$releaseTag" }
closeOut
