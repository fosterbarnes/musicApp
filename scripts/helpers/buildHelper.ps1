function buildTarget($Platform) {
    $folder = "$publishFolder/build/windows-$Platform"
    deleteDir $folder
    foreach ($project in $csproj, $updaterCsproj, $updaterSwapCsproj) {
        runNativeCommand dotnet @('build',$project,'-c','Release',"-p:Platform=$Platform",'-o',$folder,'-nologo','-v:q','-p:DebugType=None') "Build $project for $Platform"
    }
    assertPayload $Platform
    Write-Host "Built $folder"
}

function assertPayload($Platform) {
    $folder = "$publishFolder/build/windows-$Platform"
    if ((readVerFile "$folder/Version")[0..2] -join ' ' -cne "$versionContents $versionTagContents $Platform") {
        throw "The $Platform build is from another version."
    }
    foreach ($exe in 'musicApp.exe','musicApp-updater.exe','musicApp-updater-swap.exe') {
        if (!(Test-Path -LiteralPath "$folder/$exe" -PathType Leaf)) { throw "Missing $Platform $exe" }
    }
}
