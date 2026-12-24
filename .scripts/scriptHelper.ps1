#requires -Version 7.0
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Path $PSScriptRoot -Parent
$projectName = 'musicApp'
$projectExeName = "$projectName.exe"
$appRoot = "$repoRoot\musicApp"
$csproj = "$appRoot\musicApp.csproj"
$updaterCsproj = "$appRoot\.updater\musicApp.Updater.csproj"
$updaterSwapCsproj = "$appRoot\.updater.swap\musicApp.Updater.Swap.csproj"
$dotnetFramework = 'net10.0-windows'
$tasks = "$repoRoot\.md\Tasks.md"
$features = "$repoRoot\.md\Features.md"
$siteIndex = "$repoRoot\musicApp.info\index.html"
$yapWords = "$repoRoot\.res\exe\YapBot.json"
$versionFolder = "$repoRoot\.version"
$version = "$versionFolder\version"
$versionBuild = "$versionFolder\versionBuild"
$commitFile = "$repoRoot\commit.md"
$releaseFile = "$repoRoot\release.md"
$stateFile = "$PSScriptRoot\releaseState.json"
$readme = "$repoRoot\README.md"
$installerFolder = "$repoRoot\.installer"
$installerOutput = "$installerFolder\Output"
$publishFolder = "$repoRoot\publish"
$iconDir = "$repoRoot\.res\icon"
$iconPng = "$iconDir\musicApp Icon.png"
$iconIco = "$iconDir\musicApp Icon.ico"
$wizardSmallPng = "$iconDir\installer-wizard-small.png"
$wizardLargePng = "$iconDir\installer-wizard-large.png"
$appPublisher = 'fosterbarnes'
$appURL = "https://github.com/$appPublisher/$projectName"
$ghRepo = "$appPublisher/$projectName"
$imageSizes = @(16, 32, 48, 64, 128, 256)
$pngInstallerSizes = @(512, 256, 128, 64, 32)
$buildTargets = @(
    @{ Architecture = 'x86'; RuntimeIdentifier = 'win-x86'; BinFolder = "$appRoot\bin\x86\Release\net10.0-windows"; ExePath = "$appRoot\bin\x86\Release\net10.0-windows\$projectExeName"; InstallerName = 'musicApp-x86-installer.exe'; InstallerScript = "$installerFolder\musicApp.x86.installer.iss" }
    @{ Architecture = 'x64'; RuntimeIdentifier = 'win-x64'; BinFolder = "$appRoot\bin\x64\Release\net10.0-windows"; ExePath = "$appRoot\bin\x64\Release\net10.0-windows\$projectExeName"; InstallerName = 'musicApp-x64-installer.exe'; InstallerScript = "$installerFolder\musicApp.x64.installer.iss" }
    @{ Architecture = 'arm64'; RuntimeIdentifier = 'win-arm64'; BinFolder = "$appRoot\bin\arm64\Release\net10.0-windows"; ExePath = "$appRoot\bin\arm64\Release\net10.0-windows\$projectExeName"; InstallerName = 'musicApp-arm64-installer.exe'; InstallerScript = "$installerFolder\musicApp.arm64.installer.iss" }
)
$noBom = New-Object System.Text.UTF8Encoding $false
$weztermExe = (Get-Command wezterm.exe -ErrorAction SilentlyContinue)?.Source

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

function writeVerFile {
    param(
        [Parameter(Mandatory)][string]$SemVer,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Tag,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Build
    )
    writeFileNoBom -LiteralPath $version -Content (($SemVer.Trim(), $Tag.Trim(), $Build.Trim()) -join "`n")
}

function setVerBuild {
    param([Parameter(Mandatory)][string]$Platform)
    writeFileNoBom -LiteralPath $versionBuild -Content ($Platform.Trim() + "`n")
}

function setVerBuildPlatform {
    param([Parameter(Mandatory)][string]$Platform)
    $lines = readVerFile
    writeVerFile -SemVer $lines[0] -Tag $lines[1] -Build $Platform
    setVerBuild $Platform
    $script:versionBuildContents = $Platform.Trim()
}

# A random codename from the word list on this PC, in the format releases need.
function getCodename {
    if (-not (Test-Path -LiteralPath $yapWords)) { throw 'The codename word list is only on some PCs. Add a codename, like: newVersion.ps1 patch wittyTeapot' }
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

function getMusicAppBuildPlatforms {
    param([string]$Architecture)
    if ($Architecture) { return @($Architecture) }
    @('x64', 'x86', 'arm64', 'portable')
}

function checkVerBuild {
    param([string]$Architecture)
    if (Test-Path -LiteralPath $versionBuild) { return }
    setVerBuild ($Architecture ?? 'x64')
}

function getArchitecture {
    param([string[]]$FlagArgs)
    $found = @()
    foreach ($arg in @($FlagArgs)) {
        if ([string]::IsNullOrWhiteSpace("$arg")) { continue }
        switch -Regex ("$arg".Trim()) {
            '(?i)^(x86|--x86|-x86|--86|-86)$' { $found += 'x86' }
            '(?i)^(x64|--x64|-x64|--64|-64)$' { $found += 'x64' }
            '(?i)^(arm64|--arm64|-arm64|--arm|-arm)$' { $found += 'arm64' }
            '(?i)^(--help|-h)$' { return 'help' }
            default { throw "Unknown architecture flag: $arg" }
        }
    }
    $unique = @($found | Select-Object -Unique)
    if ($unique.Count -gt 1) { throw "Conflicting architecture flags: $($unique -join ', ')" }
    if ($unique.Count -eq 1) { return $unique[0] }
    $null
}

function getBuildTargets {
    param([string]$Architecture)
    if (-not $Architecture) { return $buildTargets }
    $target = @($buildTargets | Where-Object Architecture -eq $Architecture)
    if (-not $target) { throw "No build target for architecture: $Architecture" }
    return ,$target[0]
}

# Library profiles (.libraries\<name>\data is what the app reads through MUSICAPP_DATA_DIR; 'mine' is the real
# %APPDATA%\musicApp). Used by .run.ps1, shot.ps1 and library.ps1.
$librariesRoot = "$repoRoot\.libraries"
$realDataDir = "$env:APPDATA\musicApp"

function getLibraryDataDir {
    param([Parameter(Mandatory)][string]$Name)
    if ($Name -eq 'mine') { return $realDataDir }
    $dir = "$librariesRoot\$Name\data"
    if (-not (Test-Path -LiteralPath $dir)) {
        throw "Library '$Name' not found ($dir). List them: .scripts\library.ps1. Make the sample: .scripts\library.ps1 -Sample."
    }
    return $dir
}

function deleteDir {
    param([Parameter(Mandatory)][string]$Path)
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Recurse -Force }
}

function publishCleanup {
    param([Parameter(Mandatory)][string]$BinFolder)
    Get-ChildItem -LiteralPath $BinFolder -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    foreach ($name in 'Avalonia.DesignerSupport.dll', 'Avalonia.Remote.Protocol.dll') {
        $path = "$BinFolder\$name"
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
}

# macOS drops ._* and .DS_Store files when editing over the network share; ._*.cs breaks the build
function removeMacMetadata {
    $junk = @(Get-ChildItem -LiteralPath $repoRoot -Recurse -Force -File -Include '._*', '.DS_Store' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/]\.git[\\/]' })
    if (!$junk) { return }
    $junk | Remove-Item -Force
    Write-Host "Removed $($junk.Count) macOS metadata file(s)."
}

function runNativeCommand {
    param([Parameter(Mandatory)][string]$FilePath, [Parameter(Mandatory)]$ArgumentList, [Parameter(Mandatory)][string]$Name)
    & $FilePath @ArgumentList
    if ($LASTEXITCODE) { throw "$Name failed (exit $LASTEXITCODE)." }
}

function writeClearedLine {
    param([Parameter(Mandatory)][string]$Text, [Parameter(Mandatory)][int]$PadWidth, [switch]$NoNewline)
    Write-Host "`r$Text$(' ' * [Math]::Max(0, $PadWidth - $Text.Length))" -NoNewline:$NoNewline
}

function closeOut {
    param([int]$Seconds = 5)
    if ($env:BASE_BUILD_PIPELINE) { return }
    $caller = $MyInvocation.PSCommandPath
    if ([string]::IsNullOrWhiteSpace($caller)) { return }
    $argv = [Environment]::GetCommandLineArgs()
    $fileArg = $null
    for ($i = 0; $i -lt $argv.Length; $i++) {
        if ("$($argv[$i])" -match '^(?i)-File$|^(?i)-f$') {
            if ($i + 1 -lt $argv.Length) { $fileArg = $argv[$i + 1] }
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($fileArg)) { return }
    try {
        $fileFull = [IO.Path]::GetFullPath($fileArg)
        $callerFull = [IO.Path]::GetFullPath($caller)
    } catch { return }
    if (-not [string]::Equals($fileFull, $callerFull, [StringComparison]::OrdinalIgnoreCase)) { return }
    if ($Seconds -lt 0) { $Seconds = 0 }
    if ($Seconds -gt 0) {
        $pad = "closing after $Seconds seconds..."
        foreach ($n in $Seconds..1) {
            writeClearedLine -Text "closing after $n seconds..." -PadWidth $pad.Length -NoNewline
            Start-Sleep -Seconds 1
        }
        writeClearedLine -Text 'closing...' -PadWidth $pad.Length
    }
    try {
        if ($env:SCRIPT_OWN_PANE -and $env:WEZTERM_PANE -and $weztermExe) { & $weztermExe @('cli', 'kill-pane', '--pane-id', $env:WEZTERM_PANE) }
    } catch { }
    [Environment]::Exit(0)
}

function openUrl {
    param([Parameter(Mandatory)][string]$Url)
    if ([string]::IsNullOrWhiteSpace($Url)) { throw 'openUrl requires a URL.' }
    Start-Process $Url
}

function convertToIco {
    param([Parameter(Mandatory)][string]$InputPath)
    $source = (Resolve-Path -LiteralPath $InputPath).Path
    if ([IO.Path]::GetExtension($source).ToLowerInvariant() -eq '.svg') { throw 'SVG input is not supported.' }
    $output = [IO.Path]::ChangeExtension($source, '.ico')
    $arguments = [Collections.Generic.List[string]]::new()
    $arguments.Add($source)
    foreach ($size in $imageSizes) {
        $arguments.AddRange(@('(', '-clone', '0', '-resize', "${size}x${size}", ')'))
    }
    $arguments.Add('-delete'); $arguments.Add('0'); $arguments.Add($output)
    runNativeCommand -FilePath 'magick' -ArgumentList $arguments.ToArray() -Name 'ImageMagick ICO conversion'
    $output
}

function resizePng {
    param(
        [Parameter(Mandatory)][string]$InputPath,
        [int[]]$Sizes = $imageSizes
    )
    $source = (Resolve-Path -LiteralPath $InputPath).Path
    if ([IO.Path]::GetExtension($source).ToLowerInvariant() -eq '.svg') { throw 'SVG input is not supported.' }
    $directory = [IO.Path]::GetDirectoryName($source)
    $baseName = [IO.Path]::GetFileNameWithoutExtension($source)
    foreach ($size in $Sizes) {
        if ($size -le 0) { throw "Image size must be positive: $size" }
        $output = "$directory\${baseName}${size}.png"
        runNativeCommand -FilePath 'magick' -ArgumentList @($source, '-resize', "${size}x${size}", $output) -Name "ImageMagick PNG resize ($size)"
        $output
    }
}

function writeWizardImages {
    param([string]$InputPath = $iconPng)
    $source = (Resolve-Path -LiteralPath $InputPath).Path
    if ([IO.Path]::GetExtension($source).ToLowerInvariant() -eq '.svg') { throw 'SVG input is not supported.' }
    runNativeCommand -FilePath 'magick' -ArgumentList @($source, '-resize', '256x256', $wizardSmallPng) -Name 'ImageMagick wizard small resize'
    runNativeCommand -FilePath 'magick' -ArgumentList @($source, '-background', 'black', '-gravity', 'center', '-resize', '240x459', '-extent', '240x459', $wizardLargePng) -Name 'ImageMagick wizard large resize'
}

function prepareInstallerImages {
    param([string]$InputPath = $iconPng)
    resizePng -InputPath $InputPath -Sizes $pngInstallerSizes
    writeWizardImages -InputPath $InputPath
}

function ensureInstallerImages {
    if (-not (Test-Path -LiteralPath $iconPng)) { throw "Missing source icon: $iconPng" }
    if (-not (Test-Path -LiteralPath $iconIco)) { convertToIco -InputPath $iconPng | Out-Null }
    if (-not (Test-Path -LiteralPath $wizardSmallPng) -or -not (Test-Path -LiteralPath $wizardLargePng)) {
        writeWizardImages -InputPath $iconPng
    }
}

function buildAssetName {
    param([Parameter(Mandatory)][ValidateSet('Installer', 'Portable')][string]$Kind, [Parameter(Mandatory)][string]$Architecture)
    $segment = getReleaseTagSegment -Tag $versionTagContents
    if ($Kind -eq 'Installer') { return "musicApp-v${versionContents}-${segment}-$Architecture-installer.exe" }
    "musicApp-v${versionContents}-${segment}-portable.zip"
}

function Normalize-MarkdownLineArray {
    param([AllowNull()] $Lines)
    if ($null -eq $Lines) { return @() }
    if ($Lines -is [string]) {
        if ([string]::IsNullOrEmpty($Lines)) { return @() }
        return @($Lines -split '\r?\n')
    }
    [string[]]@($Lines | ForEach-Object { "$_" })
}

function Trim-BlankLinesAtEdge {
    param([AllowNull()] $Lines, [Parameter(Mandatory)][bool]$TrimEnd)
    $Lines = @(Normalize-MarkdownLineArray -Lines $Lines)
    if ($Lines.Count -eq 0) { return @() }
    if ($TrimEnd) {
        $end = $Lines.Count - 1
        while ($end -ge 0 -and ($Lines[$end] -match '^\s*$')) { $end-- }
        if ($end -lt 0) { return @() }
        return @($Lines[0..$end])
    }
    $start = 0
    while ($start -lt $Lines.Count -and ($Lines[$start] -match '^\s*$')) { $start++ }
    if ($start -ge $Lines.Count) { return @() }
    @($Lines[$start..($Lines.Count - 1)])
}

function Trim-TrailingBlankLines { param([AllowNull()] $Lines) Trim-BlankLinesAtEdge -Lines $Lines -TrimEnd $true }
function Trim-LeadingBlankLines { param([AllowNull()] $Lines) Trim-BlankLinesAtEdge -Lines $Lines -TrimEnd $false }

function Build-HeaderTree {
    param([string[]]$Lines, [int]$RootLevel = 0)
    $headerRegex = '^(?<hash>#{2,5})\s+(?<title>.+?)\s*$'
    $rootNode = [pscustomobject]@{ Level = $RootLevel; Title = 'ROOT'; HeaderIndex = -1; Parent = $null; Children = [System.Collections.Generic.List[object]]::new(); DirectContentStartIndex = 0; DirectContentEndIndex = -1; UpdatedDirectContentLines = @() }
    $stack = [System.Collections.Generic.Stack[object]]::new(); [void]$stack.Push($rootNode)
    $nodes = [System.Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $Lines.Length; $i++) {
        $m = [regex]::Match($Lines[$i], $headerRegex); if (-not $m.Success) { continue }
        $level = $m.Groups['hash'].Value.Length; $title = $m.Groups['title'].Value
        while ($stack.Count -gt 1 -and ($stack.Peek()).Level -ge $level) { [void]$stack.Pop() }
        $parent = $stack.Peek()
        $node = [pscustomobject]@{ Level = $level; Title = $title; HeaderIndex = $i; Parent = $parent; Children = [System.Collections.Generic.List[object]]::new(); DirectContentStartIndex = $i + 1; DirectContentEndIndex = -1; UpdatedDirectContentLines = @() }
        [void]$parent.Children.Add($node); [void]$nodes.Add($node); [void]$stack.Push($node)
    }
    $nodesByIndex = $nodes.ToArray()
    $firstHeaderIndex = if ($nodesByIndex.Length -gt 0) { $nodesByIndex[0].HeaderIndex } else { $Lines.Length }
    $rootNode.DirectContentEndIndex = $firstHeaderIndex - 1
    for ($ni = 0; $ni -lt $nodesByIndex.Length; $ni++) {
        $node = $nodesByIndex[$ni]
        if ($node.Children.Count -gt 0) { $node.DirectContentEndIndex = $node.Children[0].HeaderIndex - 1; continue }
        $next = $null
        for ($j = $ni + 1; $j -lt $nodesByIndex.Length; $j++) {
            if ($nodesByIndex[$j].Level -le $node.Level) { $next = $nodesByIndex[$j]; break }
        }
        $node.DirectContentEndIndex = if ($null -ne $next) { $next.HeaderIndex - 1 } else { $Lines.Length - 1 }
    }
    [pscustomobject]@{ Root = $rootNode; Nodes = $nodesByIndex }
}

function Get-NodePathKey {
    param([object]$Node)
    $titles = [System.Collections.Generic.List[string]]::new()
    $cur = $Node
    while ($null -ne $cur -and $cur.Level -gt 0) { [void]$titles.Add($cur.Title); $cur = $cur.Parent }
    $titles.Reverse(); $titles -join '|||'
}

function Get-TasksBullets {
    param([string[]]$RegionLines)
    $re = '^(?<indent>\s*)(?:-\s*)?~~(?<text>.*?)~~\s*$'
    $bullets = [System.Collections.Generic.List[object]]::new()
    foreach ($line in $RegionLines) {
        $m = [regex]::Match($line, $re); if (-not $m.Success) { continue }
        [void]$bullets.Add([pscustomobject]@{ Prefix = $m.Groups['indent'].Value + '- '; Text = $m.Groups['text'].Value })
    }
    $bullets.ToArray()
}

function Update-FeatureDirectContent {
    param([string[]]$FeatureRegionLines, [object[]]$TasksBullets)
    $bulletIndices = [System.Collections.Generic.List[int]]::new()
    for ($i = 0; $i -lt $FeatureRegionLines.Length; $i++) { if ($FeatureRegionLines[$i] -match '^\s*-\s*') { [void]$bulletIndices.Add($i) } }
    $insertLines = @($TasksBullets | ForEach-Object { $_.Prefix + $_.Text })
    if ($bulletIndices.Count -gt 0) {
        $firstBulletIdx = $bulletIndices[0]; $lastBulletIdx = $bulletIndices[$bulletIndices.Count - 1]
        $before = if ($firstBulletIdx -gt 0) { $FeatureRegionLines[0..($firstBulletIdx - 1)] } else { @() }
        $afterStart = $lastBulletIdx + 1
        $after = if ($afterStart -lt $FeatureRegionLines.Length) { $FeatureRegionLines[$afterStart..($FeatureRegionLines.Length - 1)] } else { @() }
        return @($before + $insertLines + $after)
    }
    $lastNonBlankIdx = -1
    for ($i = $FeatureRegionLines.Length - 1; $i -ge 0; $i--) { if ($FeatureRegionLines[$i] -notmatch '^\s*$') { $lastNonBlankIdx = $i; break } }
    $prefixLines = if ($lastNonBlankIdx -ge 0) { $FeatureRegionLines[0..$lastNonBlankIdx] } else { @() }
    $trailingLines = if ($lastNonBlankIdx -lt $FeatureRegionLines.Length - 1) { $FeatureRegionLines[($lastNonBlankIdx + 1)..($FeatureRegionLines.Length - 1)] } else { @() }
    @($prefixLines + $insertLines + $trailingLines)
}

function Get-LineSlice {
    param([string[]]$Lines, [int]$Start, [int]$End)
    if ($Start -le $End) { $Lines[$Start..$End] } else { @() }
}

function Get-FeatureTreeNodeLines {
    param([object]$Node, [string[]]$SourceFeatureLines)
    $out = [System.Collections.Generic.List[string]]::new()
    if ($Node.Level -gt 0) { [void]$out.Add($SourceFeatureLines[$Node.HeaderIndex]) }
    $upd = [string[]]$Node.UpdatedDirectContentLines; if ($upd.Length -gt 0) { [void]$out.AddRange($upd) }
    foreach ($child in $Node.Children) { [void]$out.AddRange([string[]](Get-FeatureTreeNodeLines -Node $child -SourceFeatureLines $SourceFeatureLines)) }
    $out.ToArray()
}

function Get-MarkdownTopLevelSectionLines {
    param([AllowNull()] $Lines, [Parameter(Mandatory)][string]$SectionTitle)
    $Lines = @(Normalize-MarkdownLineArray -Lines $Lines); if ($Lines.Count -eq 0) { return @() }
    $startPattern = '^##\s+' + [regex]::Escape($SectionTitle) + '\s*$'
    $hit = $Lines | Select-String -Pattern $startPattern | Select-Object -First 1; if (-not $hit) { return @() }
    $startIdx = $hit.LineNumber - 1; $endIdx = $Lines.Length - 1
    for ($i = $startIdx + 1; $i -lt $Lines.Length; $i++) { if ($Lines[$i] -match '^##\s+') { $endIdx = $i - 1; break } }
    if ($endIdx -lt $startIdx) { return @() }; Trim-TrailingBlankLines @($Lines[$startIdx..$endIdx])
}

function Merge-FeaturesFromTasks {
    param([AllowNull()] $TaskLines, [AllowNull()] $FeatureLines)
    [string[]]$TaskLines = @(Normalize-MarkdownLineArray -Lines $TaskLines)
    [string[]]$FeatureLines = @(Normalize-MarkdownLineArray -Lines $FeatureLines)
    $taskTree = Build-HeaderTree -Lines $TaskLines; $featureTree = Build-HeaderTree -Lines $FeatureLines
    $taskLookup = @{}; foreach ($tNode in $taskTree.Nodes) { $taskLookup[(Get-NodePathKey -Node $tNode)] = $tNode }
    foreach ($fNode in $featureTree.Nodes) {
        $featureRegion = Get-LineSlice -Lines $FeatureLines -Start $fNode.DirectContentStartIndex -End $fNode.DirectContentEndIndex
        $fNode.UpdatedDirectContentLines = @($featureRegion)
        $nodeKey = Get-NodePathKey -Node $fNode; if (-not $taskLookup.ContainsKey($nodeKey)) { continue }
        $tNode = $taskLookup[$nodeKey]
        $taskRegion = Get-LineSlice -Lines $TaskLines -Start $tNode.DirectContentStartIndex -End $tNode.DirectContentEndIndex
        $tasksBullets = @(Get-TasksBullets -RegionLines $taskRegion)
        if ($tasksBullets.Length -gt 0) { $fNode.UpdatedDirectContentLines = @(Update-FeatureDirectContent -FeatureRegionLines @($featureRegion) -TasksBullets $tasksBullets) }
    }
    $featureTree.Root.UpdatedDirectContentLines = @(Get-LineSlice -Lines $FeatureLines -Start $featureTree.Root.DirectContentStartIndex -End $featureTree.Root.DirectContentEndIndex)
    $rendered = [System.Collections.Generic.List[string]]::new()
    foreach ($top in $featureTree.Root.Children) { [void]$rendered.AddRange([string[]](Get-FeatureTreeNodeLines -Node $top -SourceFeatureLines $FeatureLines)) }
    $rendered.ToArray()
}

function buildAll {
    param([string]$Architecture)
    $stepArgs = @()
    if ($Architecture) { $stepArgs = @($Architecture) }
    $previousPipeline = $env:BASE_BUILD_PIPELINE
    try {
        $env:BASE_BUILD_PIPELINE = '1'
        runNativeCommand -FilePath "$PSScriptRoot\build.ps1" -ArgumentList $stepArgs -Name 'build.ps1'
        runNativeCommand -FilePath "$PSScriptRoot\buildInstaller.ps1" -ArgumentList $stepArgs -Name 'buildInstaller.ps1'
    } finally {
        $env:BASE_BUILD_PIPELINE = $previousPipeline
    }
}

# The tests don't include the app itself, so it is built too. Its own output folder leaves a running debug copy alone.
function runTests {
    runNativeCommand dotnet @('build', $csproj, '-c', 'Debug', "-p:OutDir=$appRoot\obj\check\", '-nologo', '-v:q') 'dotnet build'
    runNativeCommand dotnet @('test', "$repoRoot\musicApp.Tests\musicApp.Tests.csproj", '-nologo') 'dotnet test'
}

# The tracked files a release rewrites, all before its commit.
$generatedFiles = 'README.md', '.md/ToDo.md', '.md/Features.md', '.md/scc.txt', 'musicApp.info/index.html', '.version/version', '.version/versionBuild'

function updateGeneratedFiles {
    $previousPipeline = $env:BASE_BUILD_PIPELINE
    try {
        $env:BASE_BUILD_PIPELINE = '1'
        # A full build ends on portable, so the committed files already have to say so.
        setVerBuildPlatform 'portable'
        foreach ($name in 'taskCounter', 'writeFeatures', 'updateReadme', 'countCode', 'syncWeb') {
            $global:LASTEXITCODE = 0
            runNativeCommand -FilePath "$PSScriptRoot\$name.ps1" -ArgumentList @() -Name "$name.ps1"
        }
    } finally {
        $env:BASE_BUILD_PIPELINE = $previousPipeline
    }
}

# True when the README, website and version files are ready for this version.
function testGeneratedFiles {
    $link = "/releases/download/$releaseTag/$(buildAssetName -Kind Installer -Architecture x64)"
    foreach ($file in $readme, $siteIndex) { if (-not [IO.File]::ReadAllText($file).Contains($link)) { return $false } }
    [IO.File]::ReadAllText($version).Replace("`r", '') -ceq "$versionContents`n$versionTagContents`nportable" -and
        [IO.File]::ReadAllText($versionBuild).Replace("`r", '') -ceq "portable`n"
}

function getInnoSetup {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue)?.Source
    if (-not $iscc) { $iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' }
    if (-not (Test-Path -LiteralPath $iscc)) { throw "Inno Setup compiler not found: $iscc" }
    $iscc
}

$versionLines = readVerFile
$versionContents = $versionLines[0].Trim()
$versionTagContents = $versionLines[1].Trim()
$versionBuildContents = $versionLines[2].Trim()
$releaseTag = "v$versionContents"
$tasksRaw = Get-Content -LiteralPath $tasks -Raw -Encoding UTF8
$featuresRaw = Get-Content -LiteralPath $features -Raw -Encoding UTF8

function invokeGit { runNativeCommand git $args "git $args" }

# The drafts and the release state may never end up in a commit.
function assertIgnored {
    $files = 'commit.md', 'release.md', '.scripts/releaseState.json', '.scripts/releaseState.json.tmp'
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
