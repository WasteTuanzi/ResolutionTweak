param(
    [string]$AssetsDir,
    [string]$DeployDir,
    [string]$PluginDll
)

# Mirror the mod's assets folder into the deploy directory, then copy the built
# plugin DLL into <deploy>/plugins. Implemented with PowerShell Copy-Item (not the
# MSBuild <Copy> task) to avoid the environment-specific Stack Overflow that the
# managed Copy task hits when overwriting existing files (DeleteFilePrivate -> SO).

if (-not $DeployDir) { Write-Error "DeployDir is empty"; exit 1 }
if (-not (Test-Path $DeployDir)) { New-Item -ItemType Directory -Force -Path $DeployDir | Out-Null }

# mirror assets/** into the deploy folder (preserves sub-directory layout)
Copy-Item -Recurse -Force (Join-Path $AssetsDir '*') $DeployDir

# copy plugin dll (skip if source == destination, e.g. incremental rebuild)
if ($PluginDll -and (Test-Path $PluginDll)) {
    $dest = Join-Path $DeployDir 'plugins'
    if (-not (Test-Path $dest)) { New-Item -ItemType Directory -Force -Path $dest | Out-Null }
    $destFile = Join-Path $dest (Split-Path $PluginDll -Leaf)
    if ($destFile -ne $PluginDll) { Copy-Item -Force $PluginDll $dest }
}
