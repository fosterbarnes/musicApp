#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/helpers/scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot

$siteIndex = "$repoRoot\musicApp.info\index.html"
if (-not (Test-Path -LiteralPath $siteIndex)) {
    throw "Website index not found: $siteIndex"
}

$releaseTagSegment = getReleaseTagSegment -Tag $versionTagContents
$base = "https://github.com/fosterbarnes/musicApp/releases/download/$releaseTag/musicApp-$releaseTag-$releaseTagSegment"
$downloads = @(
    [pscustomobject]@{ Label = 'Download x64 installer (.exe)'; Url = "$base-x64-installer.exe" }
    [pscustomobject]@{ Label = 'Download x86 installer (.exe)'; Url = "$base-x86-installer.exe" }
    [pscustomobject]@{ Label = 'Download ARM64 installer (.exe)'; Url = "$base-arm64-installer.exe" }
    [pscustomobject]@{ Label = 'Download portable (.zip)'; Url = "$base-portable.zip" }
)

$html = [IO.File]::ReadAllText($siteIndex)
$originalHtml = $html
foreach ($download in $downloads) {
    $suffix = '" aria-label="' + $download.Label + '"'
    $pattern = '(?<=<a class="home-download-btn" href=")[^"]+(?=' + [regex]::Escape($suffix) + ')'
    $match = [regex]::Match($html, $pattern)
    if (-not $match.Success) {
        throw "Website download link not found: $($download.Label)"
    }

    $html = $html.Remove($match.Index, $match.Length).Insert($match.Index, $download.Url)
}

$releasePattern = '<a class="home-release" href="[^"]+" title="Release notes">[^<]+</a>'
if (-not [regex]::IsMatch($html, $releasePattern)) {
    throw 'Website release link not found'
}
$releaseUrl = "https://github.com/fosterbarnes/musicApp/releases/tag/$releaseTag"
$releaseLink = "<a class=`"home-release`" href=`"$releaseUrl`" title=`"Release notes`">$releaseTag</a>"
$html = [regex]::Replace($html, $releasePattern, $releaseLink.Replace('$', '$$'))

if ($html -ne $originalHtml) {
    writeFileNoBom -LiteralPath $siteIndex -Content $html
}
