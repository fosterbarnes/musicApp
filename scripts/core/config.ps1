# Everything the scripts need to know about this app.
$projectName = 'musicApp'
$repoName = 'musicApp'
$appPublisher = 'fosterbarnes'
$projectType = 'Published'
$architectures = 'x64', 'x86', 'arm64', 'portable'
# Never change these: updates would install as a second app.
$appId = @{
    x64   = '{114D67E2-45A7-4EC9-9A07-C33BD16FC619}'
    x86   = '{114D67E2-45A7-4EC9-9A07-C33BD16FC619}'
    arm64 = '{E8F9A0B1-C2D3-4E5F-8A9B-0C1D2E3F4A5B}'
}
# Installed copies look for exactly these names, and read the codename from the release title.
$downloads = @{ portable = "musicApp-v$appVersion-$appCodename-portable.zip" }
foreach ($arch in 'x64', 'x86', 'arm64') { $downloads[$arch] = "musicApp-v$appVersion-$appCodename-$arch-installer.exe" }

$appRoot = "$repoRoot/musicApp"
$csproj = "$appRoot/musicApp.csproj"
$projectExeName = "$projectName.exe"
. "$PSScriptRoot/libraryHelper.ps1"

# --- How the app is compiled

# The app and both updater programs go in one folder.
function buildReleaseApp($Architecture, $Folder) {
    foreach ($project in $csproj, "$appRoot/.updater/musicApp.Updater.csproj", "$appRoot/.updater.swap/musicApp.Updater.Swap.csproj") {
        # The commit is left out, because the build is made before it.
        runNativeCommand dotnet @(
            'build', $project, '-c', 'Release', "-p:Platform=$Architecture", '-o', $Folder, '--nologo', '-v', 'quiet'
            '-p:DebugType=None', '-p:IncludeSourceRevisionInInformationalVersion=false'
        ) "$Architecture build of $(Split-Path -Leaf $project)"
    }
    # The updater reads these three lines, and needs all three programs.
    if ([IO.File]::ReadAllLines("$Folder/Version") -join ' ' -cne "$appVersion $appCodename $Architecture") { throw "The $Architecture build has the wrong Version file." }
    foreach ($exe in 'musicApp.exe', 'musicApp-updater.exe', 'musicApp-updater-swap.exe') {
        if (!(Test-Path -LiteralPath "$Folder/$exe")) { throw "The $Architecture build has no $exe." }
    }
}

# What check.ps1 does. The unit tests are the same for every architecture, so they run once.
# They include the playback source directly, so the app itself has to be compiled too.
function checkApp($Architecture) {
    runNativeCommand dotnet @('build', $csproj, '-c', 'Debug', "-p:Platform=$Architecture", "-p:OutDir=$appRoot/obj/check/$Architecture/", '--nologo', '-v', 'quiet') "$Architecture check"
    if ($script:tested) { return }
    runNativeCommand dotnet @('test', "$repoRoot/musicApp.Tests/musicApp.Tests.csproj", '--nologo') 'Tests'
    $script:tested = $true
}

# --- Versions and generated files

# A random codename for bump.ps1, from the word list on this PC.
function newCodename {
    $list = "$repoRoot/res/exe/YapBot.json"
    if (!(Test-Path -LiteralPath $list)) { throw 'The codename word list is only on some PCs. Add a codename, like this: bump.ps1 patch wittyTeapot' }
    $first, $second = Get-Content -LiteralPath $list -Raw | ConvertFrom-Json | Where-Object { $_ -match '^[A-Za-z]{2,10}$' } | Get-SecureRandom -Count 2
    $first.ToLowerInvariant() + $second.Substring(0, 1).ToUpperInvariant() + $second.Substring(1).ToLowerInvariant()
}

# prePush brings these up to date: the task lists, the line count and the website's download links.
function updateFiles {
    foreach ($name in 'taskCounter', 'writeFeatures', 'countCode', 'syncWeb') { & "$repoRoot/scripts/$name.ps1" }
}
