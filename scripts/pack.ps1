#requires -Version 7.0
param([Alias('h')][switch]$Help,
    [Parameter(Position=0,ValueFromRemainingArguments)][string[]]$Target)
if ($Help) { Write-Host 'pack.ps1 [x64 x86 arm64 portable | Windows | all]  Build installers or the portable ZIP in publish/. Default is native.'; return }
. "$PSScriptRoot/helpers/scriptHelper.ps1"
trap { closeOut $_; break }
Set-Location -LiteralPath $repoRoot
$selected = @(selectTargets $Target)
. "$PSScriptRoot/helpers/buildHelper.ps1"
. "$PSScriptRoot/helpers/packageHelper.ps1"
& "$PSScriptRoot/build.ps1" @selected
$stage = (New-Item -ItemType Directory -Path "$publishFolder/.pack-$([guid]::NewGuid())" -Force).FullName
try {
    $names = @()
    foreach ($platform in $selected) {
        assertPayload $platform
        if ($platform -eq 'portable') {
            $name = buildAssetName Portable portable
            [IO.Compression.ZipFile]::CreateFromDirectory("$publishFolder/build/windows-portable", "$stage/$name")
        } else {
            $name = buildAssetName Installer $platform
            makeInstaller $platform $stage $name
        }
        if (!(Get-Item -LiteralPath "$stage/$name").Length) { throw "Missing $name" }
        $names += $name
    }
    foreach ($name in $names) {
        [IO.File]::Move("$stage/$name", "$publishFolder/$name", $true)
        Write-Host "Made publish/$name"
    }
} finally { deleteDir $stage }
closeOut
