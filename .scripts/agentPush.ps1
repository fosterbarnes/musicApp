#requires -Version 7.0
# Commit and push for the agent-push skill.
param([switch]$Release, [Alias('n')][switch]$DryRun, [string]$AmendCommit, [Alias('h')][switch]$Help)
if ($Help) {
    Write-Host @'
agentPush.ps1            Commits everything with commit.md and pushes. The version has to stay the same.
agentPush.ps1 -Release   Releases the version newVersion.ps1 prepared, using commit.md and release.md:
                         tests, generated files, commit, build, push, publish. Repeat it to resume.
-DryRun                  Checks and shows what would happen. Changes and builds nothing.
-AmendCommit <hash>      With -Release, after a failed build: puts the fix into that unpushed release
                         commit. Takes the full hash. commit.md is only needed to change the message.

commit.md    A subject, a blank line and an optional body. Never used as release notes.
             Subject: [label > summary], or vX.Y.Z codename [label > summary] for a release.
release.md   What changed for the people using the app. The download buttons and changelog link are added.
Both go in the project root, are ignored by Git, and are deleted once they are used.
Everything that isn't ignored gets committed, so review the changes first.
'@
    return
}
. "$PSScriptRoot\scriptHelper.ps1"
assertIgnored
if ($AmendCommit -and -not $Release) { throw '-AmendCommit needs -Release.' }

$branch = getPushBranch
$base = getRemoteHead $branch
assertAncestor $base
$outgoing = @(invokeGit log --reverse --format='%h %s' "$base..HEAD")
$changes = @(invokeGit --no-optional-locks status --short --untracked-files=all)
Write-Host "$branch -> origin/$branch, outgoing commits and changes:"
$outgoing
$changes
if ($Release) {
    & "$PSScriptRoot\pushRelease.ps1" -Agent -DryRun:$DryRun -AmendCommit $AmendCommit
    return
}

if (Test-Path -LiteralPath $stateFile) { throw 'Resume the pending release with -Release.' }
$pushedVersion = @(invokeGit show "${base}:.version/version")[0..1] -join ' '
$currentVersion = "$versionContents $versionTagContents"
if ($currentVersion -cne $pushedVersion) { throw "The version changed ($pushedVersion to $currentVersion). Use -Release." }
if (-not $changes -and -not $outgoing) { throw 'Nothing to commit or push.' }
if ($changes) {
    $notes = readCommit
    if (-not $notes) { throw 'Missing commit.md.' }
    assertSubject $notes.Subject
    Write-Host "$($notes.Subject)`n$($notes.Body)"
    if (-not $DryRun) {
        saveCommit $notes
        Remove-Item -LiteralPath $commitFile
    }
}
if ($DryRun) { Write-Host "Would push to origin/$branch"; return }
pushBranch $branch
