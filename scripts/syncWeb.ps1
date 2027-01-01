#requires -Version 7.0
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/core/scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot

$siteIndex = "$repoRoot\musicApp.info\index.html"
if (-not (Test-Path -LiteralPath $siteIndex)) {
    throw "Website index not found: $siteIndex"
}

$base = "$appURL/releases/download/$tag"
$downloads = @(
    [pscustomobject]@{ Label = 'Download x64 installer (.exe)'; Url = "$base/$($downloads.x64)" }
    [pscustomobject]@{ Label = 'Download x86 installer (.exe)'; Url = "$base/$($downloads.x86)" }
    [pscustomobject]@{ Label = 'Download ARM64 installer (.exe)'; Url = "$base/$($downloads.arm64)" }
    [pscustomobject]@{ Label = 'Download portable (.zip)'; Url = "$base/$($downloads.portable)" }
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
$releaseUrl = "$appURL/releases/tag/$tag"
$releaseLink = "<a class=`"home-release`" href=`"$releaseUrl`" title=`"Release notes`">$tag</a>"
$html = [regex]::Replace($html, $releasePattern, $releaseLink.Replace('$', '$$'))

if ($html -ne $originalHtml) {
    writeFile $siteIndex $html
}
