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

function getInnoSetup {
    $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue)?.Source
    if (-not $iscc) { $iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe' }
    if (-not (Test-Path -LiteralPath $iscc)) { throw "Inno Setup compiler not found: $iscc" }
    $iscc
}


function makeInstaller($Platform, $Stage, $Name) {
    $iscc = getInnoSetup
    ensureInstallerImages
    $folder = "$publishFolder/build/windows-$Platform"
    $base = [IO.Path]::GetFileNameWithoutExtension($Name)
    runNativeCommand $iscc @('/Q', "/O$Stage", "/F$base", "/DAppVersion=$versionContents",
        "/DAppVersionTag=$versionTagContents", "/DBuildDir=$folder", "$installerFolder/musicApp.$Platform.installer.iss") "Installer $Platform"
}
