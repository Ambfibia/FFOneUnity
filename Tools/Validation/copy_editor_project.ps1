param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$folders = @('Packages', 'ProjectSettings', 'Tools', 'Assets')
foreach ($folder in $folders + 'Library') {
    $path = Join-Path $source $folder
    if ($target -eq $path -or $target.StartsWith("$path\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Destination must be outside $path"
    }
}
if (Test-Path -LiteralPath $target) { throw "Destination already exists: $target" }

# ScriptMapper holds the shader name registry used before the first refresh finishes.
$cacheFiles = @('SourceAssetDB', 'ArtifactDB', 'ScriptMapper')
function Get-EditorCacheStamp {
    if (Test-Path -LiteralPath "$source/Temp/UnityLockfile") {
        throw 'Close the source Unity project before copying its import cache.'
    }
    foreach ($file in $cacheFiles + 'DataStore/uds.db') {
        $item = Get-Item -LiteralPath "$source/Library/$file"
        if (!$item.Length) { throw "Empty Unity cache file: $file" }
        $item.LastWriteTimeUtc.Ticks
    }
}

function Copy-EditorFolder([string]$Folder, [string[]]$Options) {
    robocopy "$source/$Folder" "$target/$Folder" @Options /XJ /R:0 /W:0 /MT:8 /NFL /NDL /NP
    if ($LASTEXITCODE -ge 8) { throw "Failed to copy $Folder" }
}

$stamp = Get-EditorCacheStamp
New-Item -ItemType Directory -Path $target | Out-Null
Copy-EditorFolder 'Library' ($cacheFiles + @(
    'EditorUserBuildSettings.asset', 'BuildSettings.asset', 'BuildProfileContext.asset'))
Copy-EditorFolder 'Library/DataStore' @('/E', '/XF', '*.lock', '*-lock')
if (Compare-Object $stamp (Get-EditorCacheStamp) -SyncWindow 0) {
    throw "Unity's import cache changed during the copy. Discard the incomplete copy at $target."
}
foreach ($folder in @('Library/PackageCache') + $folders) {
    Copy-EditorFolder $folder @('/E')
}
