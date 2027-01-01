#requires -Version 7.0
# Regenerates Features.md from Tasks.md (README is not modified).
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/core/scriptHelper.ps1"
Set-Location -LiteralPath $repoRoot
. "$PSScriptRoot/core/docsHelper.ps1"
$tasksRaw = [IO.File]::ReadAllText($tasks)
$featuresRaw = [IO.File]::ReadAllText($features)

$newLine = "`n"
$taskLines = Trim-TrailingBlankLines (Normalize-MarkdownLineArray -Lines $tasksRaw)
$featureLines = Trim-TrailingBlankLines (Normalize-MarkdownLineArray -Lines $featuresRaw)
$renderedLines = Trim-TrailingBlankLines (Merge-FeaturesFromTasks -TaskLines $taskLines -FeatureLines $featureLines)

if (-not ($featureLines -match '^\s*##\s+Settings Menu\s*$')) {
    $settingsLines = @(Get-MarkdownTopLevelSectionLines -Lines $taskLines -SectionTitle 'Settings Menu')
    if ($settingsLines.Count -gt 0) {
        $renderedLines = Trim-TrailingBlankLines @($renderedLines; ''; $settingsLines)
    }
}

$newFeatureText = (($renderedLines -join $newLine) -replace '~~', '')
writeFile $features ($newFeatureText + $newLine)
