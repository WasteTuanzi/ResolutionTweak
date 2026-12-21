param([Parameter(Mandatory=$true)][string]$Unity)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot
$project = Join-Path $root "artifacts/present-unity"
foreach ($dir in "Assets/Editor", "Assets/Shaders", "Packages", "ProjectSettings") {
    New-Item -ItemType Directory -Force -Path "$project/$dir" | Out-Null
}
Copy-Item "$PSScriptRoot/BuildPresent.cs" "$project/Assets/Editor/"
Copy-Item "$root/shaders/ResolutionTweakPresent.shader" "$project/Assets/Shaders/"
'{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}' | Set-Content "$project/Packages/manifest.json" -Encoding ascii
$log = "$project/build.log"
$process = Start-Process -FilePath $Unity -ArgumentList "-batchmode -quit -nographics -projectPath `"$project`" -executeMethod BuildPresent.Run -logFile `"$log`"" -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode -ne 0 -or (Select-String -Path $log -Pattern "Shader error|error CS\d+")) {
    throw "Unity build failed. See $log"
}
foreach ($platform in "windows", "linux") {
    if (!(Select-String -Path $log -SimpleMatch "Built $platform ")) { throw "Missing $platform build. See $log" }
}
foreach ($platform in "windows", "linux") {
    Copy-Item "$project/Bundles/$platform/present" "$root/assets/shaders/$platform"
    Get-FileHash "$root/assets/shaders/$platform"
}
